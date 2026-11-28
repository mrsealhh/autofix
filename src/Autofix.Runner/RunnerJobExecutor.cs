using System.Net.Http.Json;
using Autofix.Agents;
using Autofix.Application;
using Autofix.Domain;

namespace Autofix.Runner;

public sealed class RunnerJobExecutor
{
    private readonly IGitService _git;
    private readonly IProcessRunner _processRunner;
    private readonly IAgentAdapterFactory _adapterFactory;

    public RunnerJobExecutor(IGitService git, IProcessRunner processRunner, IAgentAdapterFactory adapterFactory)
    {
        _git = git;
        _processRunner = processRunner;
        _adapterFactory = adapterFactory;
    }

    public async Task ExecuteAsync(
        RunnerJobView job,
        HttpClient http,
        string workspaceRoot,
        CancellationToken cancellationToken)
    {
        var result = new RunnerJobResultRequest
        {
            Success = true,
            Summary = "Runner job completed."
        };

        try
        {
            if (string.Equals(job.Mode, "merge-precheck", StringComparison.OrdinalIgnoreCase))
            {
                var precheck = await ExecuteMergePrecheckAsync(job, workspaceRoot, cancellationToken);
                result.Success = precheck.Success;
                result.Error = precheck.Error;
                result.Summary = precheck.Summary;
                var precheckRepo = job.Repos.FirstOrDefault();
                if (precheckRepo is not null)
                {
                    result.Repos.Add(new RunnerRepoResult
                    {
                        TaskRepoId = precheckRepo.TaskRepoId,
                        Branch = precheckRepo.Branch,
                        CommitSha = precheck.CommitSha,
                        Pushed = precheck.Success,
                        Success = precheck.Success,
                        Summary = precheck.Summary,
                        Error = precheck.Error
                    });
                }
            }
            else
            {
                foreach (var repo in job.Repos)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var repoResult = await ExecuteRepoAsync(job, repo, http, workspaceRoot, cancellationToken);
                    result.Repos.Add(repoResult);
                    result.InputTokens += repoResult.InputTokens;
                    result.OutputTokens += repoResult.OutputTokens;
                    if (!string.IsNullOrWhiteSpace(repoResult.SessionId))
                    {
                        result.SessionId = repoResult.SessionId;
                    }

                    if (repoResult.NeedsInput)
                    {
                        result.NeedsInput = true;
                        result.QuestionsJson = repoResult.QuestionsJson;
                        result.Summary = repoResult.Summary ?? "Agent needs input.";
                        break;
                    }

                    if (!repoResult.Success)
                    {
                        result.Success = false;
                        result.Error ??= repoResult.Error;
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Error = ex.Message;
            result.Summary = "Runner job failed: " + ex.Message;
        }

        using var response = await http.PostAsJsonAsync($"/api/runs/{job.RunId}/complete", result, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            Console.WriteLine($"Report complete failed: {(int)response.StatusCode} {body}");
        }
        else
        {
            Console.WriteLine($"Reported complete: {body}");
        }
    }

    private async Task<(bool Success, string? Error, string Summary, string? CommitSha)> ExecuteMergePrecheckAsync(
        RunnerJobView job,
        string workspaceRoot,
        CancellationToken cancellationToken)
    {
        var repo = job.Repos.FirstOrDefault();
        if (repo is null)
        {
            return (false, "merge precheck has no repository", "Merge precheck failed.", null);
        }

        var worktreePath = string.IsNullOrWhiteSpace(repo.WorktreePath)
            ? Path.Combine(workspaceRoot, job.RunId.ToString("N"), repo.TaskRepoId.ToString("N"))
            : repo.WorktreePath;

        try
        {
            if (!File.Exists(Path.Combine(worktreePath, ".git")))
            {
                await _git.CreateWorktreeAsync(repo.Path, worktreePath, repo.Branch, repo.BaseRef, cancellationToken);
            }

            await _git.FetchAsync(repo.Path, repo.Remote, cancellationToken);
            if (!await _git.RebaseAsync(worktreePath, repo.BaseRef, cancellationToken))
            {
                return (false, "rebase conflict", "Merge precheck failed: rebase conflict.", null);
            }

            foreach (var verify in repo.Verify)
            {
                var result = await RunShellAsync(verify.Command, worktreePath, TimeSpan.FromMinutes(20), cancellationToken);
                if (result.ExitCode != 0 || result.TimedOut)
                {
                    return (false, $"verification failed: {verify.Command}", "Merge precheck failed: verification.", null);
                }
            }

            // Only rewrite the remote branch once the rebased tree verified.
            await _git.ForcePushAsync(worktreePath, repo.Remote, repo.Branch, cancellationToken);
            var sha = await _git.GetHeadShaAsync(worktreePath, cancellationToken);
            return (true, null, "Merge precheck passed.", sha);
        }
        catch (Exception ex)
        {
            return (false, ex.Message, "Merge precheck failed: " + ex.Message, null);
        }
    }

    private async Task<RunnerRepoResult> ExecuteRepoAsync(
        RunnerJobView job,
        RunnerJobRepo repo,
        HttpClient http,
        string workspaceRoot,
        CancellationToken cancellationToken)
    {
        var result = new RunnerRepoResult
        {
            TaskRepoId = repo.TaskRepoId,
            Branch = repo.Branch,
            WorktreePath = Path.Combine(workspaceRoot, job.RunId.ToString("N"), repo.TaskRepoId.ToString("N")),
            Success = true
        };

        var worktreePath = result.WorktreePath!;
        Console.WriteLine($"[job] preparing {repo.ConfigId} -> {worktreePath}");

        try
        {
            await _git.CreateWorktreeAsync(repo.Path, worktreePath, repo.Branch, repo.BaseRef, cancellationToken);

            foreach (var command in repo.Bootstrap)
            {
                var bootstrap = await RunShellAsync(command, worktreePath, TimeSpan.FromMinutes(20), cancellationToken);
                if (bootstrap.ExitCode != 0)
                {
                    result.Success = false;
                    result.Error = $"bootstrap failed: {command}";
                    return result;
                }
            }

            var autofixDir = Path.Combine(worktreePath, ".autofix");
            Directory.CreateDirectory(autofixDir);
            await File.WriteAllTextAsync(Path.Combine(autofixDir, "task.md"), repo.Prompt, cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(autofixDir, "result.schema.json"), job.ResultSchema, cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(autofixDir, ".gitignore"), "*\n", cancellationToken);

            var kind = job.UseFake
                ? AgentKind.Fake
                : (Enum.TryParse<AgentKind>(job.Agent, true, out var parsed) ? parsed : AgentKind.OpenCode);
            IAgentExecutor executor = job.UseFake
                ? new FakeAgentExecutor()
                : new ProcessAgentExecutor(_adapterFactory, _processRunner);

            var seq = 0L;
            var pendingEvents = new List<ReportEventRequest>(32);
            var lastFlush = DateTimeOffset.UtcNow;

            async Task FlushEventsAsync()
            {
                if (pendingEvents.Count == 0)
                {
                    return;
                }

                var batch = pendingEvents.ToList();
                pendingEvents.Clear();
                try
                {
                    using var response = await http.PostAsJsonAsync(
                        $"/api/runs/{job.RunId}/events/batch",
                        batch,
                        cancellationToken);
                    if (!response.IsSuccessStatusCode)
                    {
                        Console.WriteLine($"Event batch failed: {(int)response.StatusCode}");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Event batch failed: {ex.Message}");
                }

                lastFlush = DateTimeOffset.UtcNow;
            }

            AgentExecutionResult execution;
            try
            {
                execution = await executor.ExecuteAsync(new AgentExecutionRequest
                {
                    Kind = kind,
                    WorkingDirectory = worktreePath,
                    Prompt = repo.Prompt,
                    Model = job.Model,
                    PermissionProfile = "work",
                    Timeout = TimeSpan.FromMinutes(Math.Max(1, job.TimeoutMinutes)),
                    SessionId = job.SessionId,
                    Resume = job.Resume,
                    OutputSchemaPath = Path.Combine(autofixDir, "result.schema.json"),
                    ResultPath = Path.Combine(autofixDir, "result.json")
                }, async evt =>
                {
                    seq++;
                    var payload = string.IsNullOrWhiteSpace(evt.Text)
                        ? evt.PayloadJson
                        : JsonUtil.Serialize(new { text = evt.Text });
                    pendingEvents.Add(new ReportEventRequest
                    {
                        Seq = seq,
                        Type = evt.Type,
                        PayloadJson = payload
                    });

                    if (pendingEvents.Count >= 25 ||
                        (DateTimeOffset.UtcNow - lastFlush).TotalMilliseconds >= 250)
                    {
                        await FlushEventsAsync();
                    }
                }, cancellationToken);
            }
            finally
            {
                await FlushEventsAsync();
            }

            result.InputTokens = execution.InputTokens;
            result.OutputTokens = execution.OutputTokens;
            result.SessionId = execution.SessionId ?? job.SessionId;

            var inspection = AgentResultInspector.Inspect(execution.StructuredResultJson);
            if (string.Equals(inspection.Status, "needs_input", StringComparison.OrdinalIgnoreCase))
            {
                result.NeedsInput = true;
                result.QuestionsJson = inspection.QuestionsJson;
                result.Summary = inspection.Summary ?? "Agent needs input.";
                result.Success = true;
                return result;
            }

            if (!execution.Success)
            {
                result.Success = false;
                result.Error = execution.Error ?? "agent failed";
                return result;
            }

            foreach (var verify in repo.Verify)
            {
                var verification = await RunShellAsync(
                    verify.Command,
                    worktreePath,
                    TimeSpan.FromMinutes(20),
                    cancellationToken);
                result.Verifications.Add(new RunnerVerificationResult
                {
                    Kind = verify.Kind,
                    Command = verify.Command,
                    Passed = verification.ExitCode == 0 && !verification.TimedOut,
                    ExitCode = verification.ExitCode,
                    Log = verification.StdOut + verification.StdErr
                });

                if (verification.ExitCode != 0 || verification.TimedOut)
                {
                    result.Success = false;
                    result.Error = $"verification failed: {verify.Command}";
                    return result;
                }
            }

            var files = await _git.GetChangedFilesAsync(worktreePath, cancellationToken);
            if (files.Count == 0)
            {
                result.Files = new List<string>();
                return result;
            }

            var commit = await _git.CommitAsync(
                worktreePath,
                $"feat(autofix): {job.Title}\n\nTask-Id: {job.TaskId}\nRun-Id: {job.RunId}\nAgent: {kind}",
                "autofix-bot",
                "autofix@local",
                cancellationToken);

            result.CommitSha = commit.Sha;
            result.Files = commit.Files.ToList();
            result.DiffStat = commit.DiffStat;
            var diffText = await _git.GetDiffTextAsync(worktreePath, commit.Sha, cancellationToken);
            result.DiffText = diffText.Length <= 512 * 1024 ? diffText : diffText[..(512 * 1024)] + "\n… diff truncated …";

            var hasRemote = await _git.HasRemoteAsync(repo.Path, repo.Remote, cancellationToken);
            if (hasRemote)
            {
                await _git.PushAsync(worktreePath, repo.Remote, repo.Branch, cancellationToken);
                result.Pushed = true;
            }

            return result;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Error = ex.Message;
            return result;
        }
    }

    private Task<ProcessResult> RunShellAsync(
        string command,
        string workingDirectory,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var request = OperatingSystem.IsWindows()
            ? new ProcessRequest("cmd.exe", new[] { "/d", "/s", "/c", command }, workingDirectory, Timeout: timeout)
            : new ProcessRequest("/bin/bash", new[] { "-lc", command }, workingDirectory, Timeout: timeout);
        return _processRunner.RunAsync(request, cancellationToken: cancellationToken);
    }
}
