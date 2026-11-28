using System.Text;
using Autofix.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Autofix.Application;

public sealed class TaskExecutionService
{
    private readonly IAutofixDbContext _db;
    private readonly AutofixConfig _config;
    private readonly IAgentExecutor _agentExecutor;
    private readonly IWorkspaceService _workspace;
    private readonly IGitService _git;
    private readonly IProcessRunner _processRunner;
    private readonly IScmProviderFactory _scmFactory;
    private readonly TaskCompletionService _completion;
    private readonly TaskRetryService _retry;
    private readonly NotificationService _notifications;
    private readonly AuditService _audit;
    private readonly IClock _clock;
    private readonly ILogger<TaskExecutionService> _logger;

    public TaskExecutionService(
        IAutofixDbContext db,
        AutofixConfig config,
        IAgentExecutor agentExecutor,
        IWorkspaceService workspace,
        IGitService git,
        IProcessRunner processRunner,
        IScmProviderFactory scmFactory,
        TaskCompletionService completion,
        TaskRetryService retry,
        NotificationService notifications,
        AuditService audit,
        IClock clock,
        ILogger<TaskExecutionService> logger)
    {
        _db = db;
        _config = config;
        _agentExecutor = agentExecutor;
        _workspace = workspace;
        _git = git;
        _processRunner = processRunner;
        _scmFactory = scmFactory;
        _completion = completion;
        _retry = retry;
        _notifications = notifications;
        _audit = audit;
        _clock = clock;
        _logger = logger;
    }

    public async Task ExecuteRunAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        var run = await _db.Runs
            .Include(r => r.Task)
            .FirstOrDefaultAsync(r => r.Id == runId, cancellationToken)
            ?? throw new InvalidOperationException("Run not found.");

        var task = run.Task ?? throw new InvalidOperationException("Run has no task.");
        var runner = await _db.Runners.FirstOrDefaultAsync(r => r.Id == run.RunnerId, cancellationToken)
            ?? throw new InvalidOperationException("Runner not found.");

        var taskRepos = await _db.TaskRepos
            .Include(tr => tr.Repo)
            .Where(tr => tr.TaskId == task.Id)
            .OrderBy(tr => tr.CreatedAt)
            .ToListAsync(cancellationToken);

        if (taskRepos.Count == 0)
        {
            throw new InvalidOperationException("Task has no repositories.");
        }

        run.Status = RunStatus.Running;
        run.StartedAt = _clock.UtcNow;
        run.AffinityRunnerId = runner.Id;
        task.Status = TaskLifecycleStatus.Running;
        task.UpdatedAt = _clock.UtcNow;

        _notifications.Queue("run.started", run.OfferId.HasValue ? null : run.RunnerId, task.Title, new
        {
            taskId = task.Id,
            runId = run.Id,
            runner = runner.Name
        });

        _audit.Add(ActorType.System, "executor", "run.started", run.Id.ToString(), null, new { taskId = task.Id, runner = runner.Name });
        await _db.SaveChangesAsync(cancellationToken);

        try
        {
            foreach (var taskRepo in taskRepos)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await ExecuteTaskRepoAsync(run, task, taskRepo, runner, cancellationToken);
            }

            run.Status = RunStatus.Succeeded;
            run.EndedAt = _clock.UtcNow;
            run.Summary = "All repositories processed.";

            task.Status = TaskLifecycleStatus.Review;
            task.UpdatedAt = _clock.UtcNow;

            _notifications.Queue("review.ready", null, task.Title, new
            {
                taskId = task.Id,
                runId = run.Id,
                repos = taskRepos.Select(tr => tr.Repo?.ConfigId).ToArray()
            });

            _audit.Add(ActorType.System, "executor", "run.succeeded", run.Id.ToString(), null, new { taskId = task.Id });
            await _db.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Run {RunId} succeeded for task {TaskId}.", run.Id, task.Id);

            await _completion.CompleteAfterReviewAsync(task, taskRepos, cancellationToken);
        }
        catch (NeedsInputException ex)
        {
            run.Status = RunStatus.Succeeded;
            run.EndedAt = _clock.UtcNow;
            run.Summary = ex.Message;
            task.Status = TaskLifecycleStatus.NeedsInput;
            task.UpdatedAt = _clock.UtcNow;

            _notifications.Queue("run.needs_input", null, task.Title, new
            {
                taskId = task.Id,
                runId = run.Id,
                questions = JsonUtil.Deserialize<object>(ex.QuestionsJson)
            });
            _audit.Add(ActorType.Agent, "agent", "run.needs_input", run.Id.ToString(), null, new { taskId = task.Id });
            await _db.SaveChangesAsync(CancellationToken.None);
            _logger.LogInformation("Run {RunId} is waiting for human input.", run.Id);
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            run.Status = RunStatus.Failed;
            run.EndedAt = _clock.UtcNow;
            run.Summary = ex.Message;
            _audit.Add(ActorType.System, "executor", "run.failed", run.Id.ToString(), null, new { error = ex.Message });

            var retried = await _retry.TryRetryAsync(task, runner.Id, ex.Message, CancellationToken.None);
            if (!retried)
            {
                task.Status = TaskLifecycleStatus.Failed;
                task.UpdatedAt = _clock.UtcNow;
                _notifications.Queue("run.failed", null, task.Title, new
                {
                    taskId = task.Id,
                    runId = run.Id,
                    error = ex.Message
                });
            }

            await _db.SaveChangesAsync(CancellationToken.None);
            _logger.LogError(ex, "Run {RunId} failed for task {TaskId} (retried={Retried}).", run.Id, task.Id, retried);
            throw;
        }
    }

    private async Task ExecuteTaskRepoAsync(
        Run run,
        WorkTask task,
        TaskRepo taskRepo,
        Runner runner,
        CancellationToken cancellationToken)
    {
        var repo = taskRepo.Repo ?? throw new InvalidOperationException("Task repository has no repo.");
        var repoConfig = _config.Repos.FirstOrDefault(r => string.Equals(r.Id, repo.ConfigId, StringComparison.OrdinalIgnoreCase));
        if (repoConfig is null)
        {
            throw new InvalidOperationException($"Repo configuration '{repo.ConfigId}' was not found.");
        }

        taskRepo.Status = TaskRepoStatus.Running;
        var worktree = await _workspace.PrepareAsync(task, taskRepo, repo, runner, cancellationToken);
        taskRepo.WorktreePath = worktree.Path;
        await _db.SaveChangesAsync(cancellationToken);

        var module = taskRepo.ModuleId.HasValue
            ? await _db.Modules.FirstOrDefaultAsync(m => m.Id == taskRepo.ModuleId.Value, cancellationToken)
            : null;

        await PrepareAutofixFilesAsync(worktree.Path, task, repo, taskRepo, repoConfig, module, cancellationToken);

        var agentKind = ResolveAgentKind();
        var previousSession = await _db.Runs
            .Where(r => r.TaskId == task.Id && r.Id != run.Id && r.SessionId != null)
            .OrderByDescending(r => r.StartedAt ?? r.EndedAt)
            .Select(r => r.SessionId)
            .FirstOrDefaultAsync(cancellationToken);

        var agentRequest = new AgentExecutionRequest
        {
            Kind = agentKind,
            WorkingDirectory = worktree.Path,
            Prompt = AgentPromptBuilder.Build(task, repo, taskRepo, repoConfig, module),
            Model = ResolveModel(agentKind),
            PermissionProfile = "work",
            Timeout = TimeSpan.FromMinutes(Math.Max(1, _config.Agents.TimeoutMinutes)),
            SessionId = previousSession,
            Resume = !string.IsNullOrWhiteSpace(previousSession),
            OutputSchemaPath = Path.Combine(worktree.Path, ".autofix", "result.schema.json"),
            ResultPath = Path.Combine(worktree.Path, ".autofix", "result.json")
        };

        var seq = 0L;
        var pendingEvents = new List<AgentEvent>(32);
        var lastFlush = _clock.UtcNow;

        async Task FlushEventsAsync()
        {
            if (pendingEvents.Count == 0)
            {
                return;
            }

            _db.AgentEvents.AddRange(pendingEvents);
            pendingEvents.Clear();
            await _db.SaveChangesAsync(cancellationToken);
            lastFlush = _clock.UtcNow;
        }

        AgentExecutionResult execution;
        try
        {
            execution = await _agentExecutor.ExecuteAsync(agentRequest, async evt =>
            {
                seq++;
                pendingEvents.Add(new AgentEvent
                {
                    RunId = run.Id,
                    Seq = seq,
                    Type = evt.Type,
                    PayloadJson = string.IsNullOrWhiteSpace(evt.Text)
                        ? evt.PayloadJson
                        : JsonUtil.Serialize(new { text = evt.Text }),
                    CreatedAt = _clock.UtcNow
                });

                // Batch event writes: one DB round-trip / SSE broadcast per 25
                // events or 250ms instead of one per token/tool event.
                if (pendingEvents.Count >= 25 ||
                    (_clock.UtcNow - lastFlush).TotalMilliseconds >= 250)
                {
                    await FlushEventsAsync();
                }
            }, cancellationToken);
        }
        finally
        {
            await FlushEventsAsync();
        }

        run.InputTokens += execution.InputTokens;
        run.OutputTokens += execution.OutputTokens;
        run.ResultJson = execution.StructuredResultJson;
        run.SessionId = execution.SessionId ?? previousSession;
        if (!string.IsNullOrWhiteSpace(execution.Summary))
        {
            run.Summary = execution.Summary;
        }

        var inspection = AgentResultInspector.Inspect(execution.StructuredResultJson);
        if (string.Equals(inspection.Status, "needs_input", StringComparison.OrdinalIgnoreCase))
        {
            throw new NeedsInputException(
                inspection.Summary ?? "Agent needs input.",
                inspection.QuestionsJson);
        }

        if (!execution.Success)
        {
            taskRepo.Status = TaskRepoStatus.Failed;
            await _db.SaveChangesAsync(cancellationToken);
            throw new InvalidOperationException(execution.Error ?? "Agent execution failed.");
        }

        var verificationFailed = await RunVerificationsAsync(run, taskRepo, repo, repoConfig, module, worktree.Path, cancellationToken);
        if (verificationFailed)
        {
            taskRepo.Status = TaskRepoStatus.Failed;
            await _db.SaveChangesAsync(cancellationToken);
            throw new InvalidOperationException("Verification failed. See verification logs.");
        }

        var changedFiles = await _git.GetChangedFilesAsync(worktree.Path, cancellationToken);
        if (changedFiles.Count == 0)
        {
            _logger.LogWarning("Run {RunId} produced no file changes in {Repo}.", run.Id, repo.ConfigId);
            taskRepo.Status = TaskRepoStatus.ReadyToMerge;
            _notifications.Queue("run.no_changes", null, task.Title, new { taskId = task.Id, runId = run.Id, repo = repo.ConfigId });
            await _db.SaveChangesAsync(cancellationToken);
            return;
        }

        var commit = await _git.CommitAsync(
            worktree.Path,
            $"feat(autofix): {task.Title}\n\nTask-Id: {task.Id}\nRun-Id: {run.Id}\nAgent: {agentKind}",
            "autofix-bot",
            "autofix@local",
            cancellationToken);

        var diffText = await _git.GetDiffTextAsync(worktree.Path, commit.Sha, cancellationToken);
        _db.ChangeSets.Add(new ChangeSet
        {
            RunId = run.Id,
            TaskRepoId = taskRepo.Id,
            CommitSha = commit.Sha,
            FilesJson = JsonUtil.Serialize(commit.Files),
            DiffStat = commit.DiffStat,
            DiffText = TruncateDiff(diffText),
            CreatedAt = _clock.UtcNow
        });

        var hasRemote = await _git.HasRemoteAsync(repo.Path, repo.Remote, cancellationToken);
        if (hasRemote)
        {
            await _git.PushAsync(worktree.Path, repo.Remote, taskRepo.Branch, cancellationToken);
        }
        else
        {
            _logger.LogInformation("Repo {Repo} has no remote '{Remote}'; commit stays local.", repo.ConfigId, repo.Remote);
            _notifications.Queue("run.local_commit", null, task.Title, new
            {
                taskId = task.Id,
                runId = run.Id,
                repo = repo.ConfigId,
                commit = commit.Sha
            });
        }

        var scm = hasRemote ? _scmFactory.Create(_config.Scm.Default) : null;
        if (scm is not null && !string.IsNullOrWhiteSpace(repoConfig.ScmProject))
        {
            var review = await scm.CreateReviewAsync(new CreateReviewRequest(
                repoConfig.ScmProject!,
                taskRepo.Branch,
                repo.DefaultBranch,
                $"[Autofix] {task.Title}",
                BuildReviewDescription(task, run, commit),
                RemoveSourceBranch: false), cancellationToken);

            _db.PullRequests.Add(new PullRequest
            {
                TaskRepoId = taskRepo.Id,
                Provider = scm.Kind,
                Number = review.Number,
                Url = review.Url,
                State = review.State,
                CreatedAt = _clock.UtcNow
            });

            _notifications.Queue("mr.created", null, task.Title, new
            {
                taskId = task.Id,
                runId = run.Id,
                repo = repo.ConfigId,
                url = review.Url,
                number = review.Number
            });
        }

        taskRepo.Status = TaskRepoStatus.ReadyToMerge;
        _audit.Add(ActorType.Agent, agentKind.ToString(), "change.committed", taskRepo.Id.ToString(), null, new
        {
            commit = commit.Sha,
            files = commit.Files,
            diff = commit.DiffStat
        });

        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task PrepareAutofixFilesAsync(
        string worktree,
        WorkTask task,
        Repo repo,
        TaskRepo taskRepo,
        RepoConfig repoConfig,
        Module? module,
        CancellationToken cancellationToken)
    {
        var dir = Path.Combine(worktree, ".autofix");
        Directory.CreateDirectory(dir);

        var prompt = AgentPromptBuilder.Build(task, repo, taskRepo, repoConfig, module);
        await File.WriteAllTextAsync(Path.Combine(dir, "task.md"), prompt, Encoding.UTF8, cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(dir, "result.schema.json"), AgentPromptBuilder.ResultSchema, Encoding.UTF8, cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(dir, ".gitignore"), "*\n", Encoding.UTF8, cancellationToken);
    }

    private async Task<bool> RunVerificationsAsync(
        Run run,
        TaskRepo taskRepo,
        Repo repo,
        RepoConfig repoConfig,
        Module? module,
        string worktree,
        CancellationToken cancellationToken)
    {
        var commands = VerificationPlanBuilder.Resolve(
            repoConfig,
            module,
            OperatingSystem.IsWindows() ? "windows" : "linux");
        var failed = false;

        foreach (var verify in commands)
        {
            var kind = verify.Kind;
            var command = verify.Command;
            if (string.IsNullOrWhiteSpace(command))
            {
                continue;
            }

            var verification = new Verification
            {
                RunId = run.Id,
                TaskRepoId = taskRepo.Id,
                Kind = kind,
                Command = command,
                Status = VerificationStatus.Running,
                CreatedAt = _clock.UtcNow
            };
            _db.Verifications.Add(verification);
            await _db.SaveChangesAsync(cancellationToken);

            var request = BuildShellRequest(command, worktree, TimeSpan.FromMinutes(20));
            var result = await _processRunner.RunAsync(request, cancellationToken: cancellationToken);

            var logDir = Path.Combine(worktree, ".autofix");
            Directory.CreateDirectory(logDir);
            var logPath = Path.Combine(logDir, $"verify-{kind.ToString().ToLowerInvariant()}.log");
            await File.WriteAllTextAsync(logPath, $"$ {command}\n\n{result.StdOut}\n{result.StdErr}", Encoding.UTF8, cancellationToken);

            verification.Status = result.ExitCode == 0 && !result.TimedOut ? VerificationStatus.Passed : VerificationStatus.Failed;
            verification.ExitCode = result.ExitCode;
            verification.LogRef = logPath;

            if (verification.Status == VerificationStatus.Failed)
            {
                failed = true;
                _notifications.Queue("verify.failed", null, taskRepo.Branch, new
                {
                    taskId = taskRepo.TaskId,
                    runId = run.Id,
                    kind = kind.ToString(),
                    command,
                    exitCode = result.ExitCode,
                    log = logPath
                });
            }

            await _db.SaveChangesAsync(cancellationToken);
        }

        return failed;
    }

    private AgentKind ResolveAgentKind()
    {
        if (_config.Agents.UseFake)
        {
            return AgentKind.Fake;
        }

        return Enum.TryParse<AgentKind>(_config.Agents.DefaultAgent, true, out var kind) ? kind : AgentKind.OpenCode;
    }

    private string? ResolveModel(AgentKind kind)
    {
        return string.IsNullOrWhiteSpace(_config.Agents.DefaultModel) ? null : _config.Agents.DefaultModel;
    }

    private static ProcessRequest BuildShellRequest(string command, string workingDirectory, TimeSpan timeout)
    {
        if (OperatingSystem.IsWindows())
        {
            return new ProcessRequest("cmd.exe", new[] { "/d", "/s", "/c", command }, workingDirectory, Timeout: timeout);
        }

        return new ProcessRequest("/bin/bash", new[] { "-lc", command }, workingDirectory, Timeout: timeout);
    }

    private const int MaxDiffChars = 512 * 1024;

    private static string TruncateDiff(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= MaxDiffChars)
        {
            return value ?? string.Empty;
        }

        return value[..MaxDiffChars] + "\n… diff truncated …";
    }

    private static string BuildReviewDescription(WorkTask task, Run run, CommitInfo commit)
    {
        return $"""
        Autofix automated change.

        - Task-Id: `{task.Id}`
        - Run-Id: `{run.Id}`
        - Agent: `{run.AgentProfileId?.ToString() ?? "default"}`
        - Commit: `{commit.Sha}`
        - Files: {commit.Files.Count}
        - Diff: {commit.DiffStat}

        Please review the diff and verification evidence before merging.
        """;
    }

}
