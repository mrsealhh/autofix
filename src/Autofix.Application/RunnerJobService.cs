using Autofix.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Autofix.Application;

public sealed class RunnerJobService
{
    private readonly IAutofixDbContext _db;
    private readonly AutofixConfig _config;
    private readonly IScmProviderFactory _scmFactory;
    private readonly NotificationService _notifications;
    private readonly AuditService _audit;
    private readonly TaskCompletionService _completion;
    private readonly TaskRetryService _retry;
    private readonly MergeService _merge;
    private readonly IClock _clock;
    private readonly ILogger<RunnerJobService> _logger;

    public RunnerJobService(
        IAutofixDbContext db,
        AutofixConfig config,
        IScmProviderFactory scmFactory,
        NotificationService notifications,
        AuditService audit,
        TaskCompletionService completion,
        TaskRetryService retry,
        MergeService merge,
        IClock clock,
        ILogger<RunnerJobService> logger)
    {
        _db = db;
        _config = config;
        _scmFactory = scmFactory;
        _notifications = notifications;
        _audit = audit;
        _completion = completion;
        _retry = retry;
        _merge = merge;
        _clock = clock;
        _logger = logger;
    }

    public async Task<RunnerJobView?> ClaimAsync(Guid runnerId, CancellationToken cancellationToken = default)
    {
        var runner = await _db.Runners.FirstOrDefaultAsync(r => r.Id == runnerId, cancellationToken);
        if (runner is null || runner.Paused)
        {
            return null;
        }

        var run = await _db.Runs
            .Include(r => r.Task).ThenInclude(t => t!.Project)
            .Include(r => r.Task).ThenInclude(t => t!.TaskRepos).ThenInclude(tr => tr.Repo)
            .Where(r => r.RunnerId == runnerId && r.Status == RunStatus.Pending)
            .OrderBy(r => r.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (run?.Task is null)
        {
            return null;
        }

        var task = run.Task;
        var taskRepos = task.TaskRepos.OrderBy(tr => tr.CreatedAt).ToList();
        if (taskRepos.Count == 0)
        {
            run.Status = RunStatus.Failed;
            run.Summary = "Task has no repositories.";
            task.Status = TaskLifecycleStatus.Failed;
            await _db.SaveChangesAsync(cancellationToken);
            return null;
        }

        var platform = string.IsNullOrWhiteSpace(runner.Platform)
            ? (OperatingSystem.IsWindows() ? "windows" : "linux")
            : runner.Platform;

        if (run.Kind == RunKind.MergePrecheck)
        {
            var taskRepo = taskRepos.FirstOrDefault(tr => tr.Id == run.TaskRepoId)
                ?? throw new InvalidOperationException("Merge precheck has no task repository.");
            var repo = taskRepo.Repo ?? throw new InvalidOperationException("Task repository has no repo.");
            var repoConfig = _config.Repos.FirstOrDefault(r =>
                string.Equals(r.Id, repo.ConfigId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Repo configuration '{repo.ConfigId}' was not found.");
            var module = taskRepo.ModuleId.HasValue
                ? await _db.Modules.FirstOrDefaultAsync(m => m.Id == taskRepo.ModuleId.Value, cancellationToken)
                : null;

            run.Status = RunStatus.Running;
            run.StartedAt = _clock.UtcNow;
            run.AffinityRunnerId = runner.Id;
            await _db.SaveChangesAsync(cancellationToken);

            _audit.Add(ActorType.Runner, runner.Name, "merge.precheck_started", run.Id.ToString(), null, new
            {
                taskId = task.Id,
                taskRepoId = taskRepo.Id
            });

            return new RunnerJobView
            {
                RunId = run.Id,
                TaskId = task.Id,
                Title = task.Title,
                Mode = "merge-precheck",
                Agent = _config.Agents.DefaultAgent,
                Model = string.IsNullOrWhiteSpace(_config.Agents.DefaultModel) ? null : _config.Agents.DefaultModel,
                UseFake = _config.Agents.UseFake,
                Platform = platform,
                TimeoutMinutes = Math.Max(1, _config.Agents.TimeoutMinutes),
                ResultSchema = AgentPromptBuilder.ResultSchema,
                Repos = new List<RunnerJobRepo>
                {
                    new()
                    {
                        TaskRepoId = taskRepo.Id,
                        ConfigId = repo.ConfigId,
                        Path = repo.Path,
                        Remote = repo.Remote,
                        BaseRef = $"origin/{repo.DefaultBranch}",
                        Branch = taskRepo.Branch,
                        WorktreePath = taskRepo.WorktreePath,
                        ScmProject = repo.ScmProject,
                        Prompt = string.Empty,
                        Bootstrap = new List<string>(),
                        Verify = VerificationPlanBuilder.Resolve(repoConfig, module, platform)
                    }
                }
            };
        }

        var repos = new List<RunnerJobRepo>();

        foreach (var taskRepo in taskRepos)
        {
            var repo = taskRepo.Repo ?? throw new InvalidOperationException("Task repository has no repo.");
            var repoConfig = _config.Repos.FirstOrDefault(r =>
                string.Equals(r.Id, repo.ConfigId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Repo configuration '{repo.ConfigId}' was not found.");

            var module = taskRepo.ModuleId.HasValue
                ? await _db.Modules.FirstOrDefaultAsync(m => m.Id == taskRepo.ModuleId.Value, cancellationToken)
                : null;

            repos.Add(new RunnerJobRepo
            {
                TaskRepoId = taskRepo.Id,
                ConfigId = repo.ConfigId,
                Path = repo.Path,
                Remote = repo.Remote,
                BaseRef = repo.DefaultBranch,
                Branch = taskRepo.Branch,
                ScmProject = repo.ScmProject,
                Prompt = AgentPromptBuilder.Build(task, repo, taskRepo, repoConfig, module),
                Bootstrap = repoConfig.Bootstrap.TryGetValue(platform, out var bootstrap)
                    ? bootstrap
                    : new List<string>(),
                Verify = VerificationPlanBuilder.Resolve(repoConfig, module, platform)
            });
        }

        var previousSession = await _db.Runs
            .Where(r => r.TaskId == task.Id && r.Id != run.Id && r.SessionId != null)
            .OrderByDescending(r => r.StartedAt ?? r.EndedAt)
            .Select(r => r.SessionId)
            .FirstOrDefaultAsync(cancellationToken);

        run.Status = RunStatus.Running;
        run.StartedAt = _clock.UtcNow;
        run.AffinityRunnerId = runner.Id;
        run.SessionId = previousSession;
        task.Status = TaskLifecycleStatus.Running;
        task.UpdatedAt = _clock.UtcNow;

        _notifications.Queue("run.started", runner.OwnerUserId, task.Title, new
        {
            taskId = task.Id,
            runId = run.Id,
            runner = runner.Name
        });
        _audit.Add(ActorType.Runner, runner.Name, "job.claimed", run.Id.ToString(), null, new
        {
            taskId = task.Id,
            repos = repos.Select(r => r.ConfigId).ToArray()
        });

        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Runner {Runner} claimed run {RunId} for task {TaskId}.", runner.Name, run.Id, task.Id);

        return new RunnerJobView
        {
            RunId = run.Id,
            TaskId = task.Id,
            Title = task.Title,
            Spec = task.Spec,
            Acceptance = task.Acceptance,
            Agent = _config.Agents.DefaultAgent,
            Model = string.IsNullOrWhiteSpace(_config.Agents.DefaultModel) ? null : _config.Agents.DefaultModel,
            UseFake = _config.Agents.UseFake,
            Platform = platform,
            SessionId = previousSession,
            Resume = !string.IsNullOrWhiteSpace(previousSession),
            TimeoutMinutes = Math.Max(1, _config.Agents.TimeoutMinutes),
            ResultSchema = AgentPromptBuilder.ResultSchema,
            Repos = repos
        };
    }

    public async Task<TaskViewSummary> CompleteAsync(
        Guid runId,
        RunnerJobResultRequest request,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var run = await _db.Runs
            .Include(r => r.Task).ThenInclude(t => t!.TaskRepos).ThenInclude(tr => tr.Repo)
            .FirstOrDefaultAsync(r => r.Id == runId, cancellationToken)
            ?? throw new InvalidOperationException("Run not found.");

        if (run.Status is not (RunStatus.Running or RunStatus.Pending))
        {
            throw new InvalidOperationException($"Run is not open; current status is {run.Status}.");
        }

        var task = run.Task ?? throw new InvalidOperationException("Run has no task.");
        var taskRepos = task.TaskRepos.ToList();
        if (run.Kind == RunKind.MergePrecheck)
        {
            return await CompleteMergePrecheckAsync(run, task, request, actor, cancellationToken);
        }

        var allSuccess = request.Success;

        run.Status = request.Success ? RunStatus.Succeeded : RunStatus.Failed;
        run.EndedAt = _clock.UtcNow;
        run.ExitCode = request.Success ? 0 : 1;
        run.Summary = request.Summary;
        run.ResultJson = JsonUtil.Serialize(request);
        run.SessionId = request.SessionId ?? run.SessionId;
        run.InputTokens = request.InputTokens;
        run.OutputTokens = request.OutputTokens;

        if (request.NeedsInput)
        {
            run.Status = RunStatus.Succeeded;
            task.Status = TaskLifecycleStatus.NeedsInput;
            task.UpdatedAt = _clock.UtcNow;
            _notifications.Queue("run.needs_input", null, task.Title, new
            {
                taskId = task.Id,
                runId = run.Id,
                questions = JsonUtil.Deserialize<object>(request.QuestionsJson ?? "[]")
            });
            _audit.Add(ActorType.Runner, actor, "run.needs_input", run.Id.ToString(), null, new { taskId = task.Id });
            await _db.SaveChangesAsync(cancellationToken);
            return new TaskViewSummary(task.Id, task.Status);
        }

        foreach (var repoResult in request.Repos)
        {
            var taskRepo = taskRepos.FirstOrDefault(tr => tr.Id == repoResult.TaskRepoId);
            if (taskRepo is null)
            {
                continue;
            }

            foreach (var verification in repoResult.Verifications)
            {
                _db.Verifications.Add(new Verification
                {
                    RunId = run.Id,
                    TaskRepoId = taskRepo.Id,
                    Kind = verification.Kind,
                    Command = verification.Command,
                    Status = verification.Passed ? VerificationStatus.Passed : VerificationStatus.Failed,
                    ExitCode = verification.ExitCode,
                    LogRef = verification.Log,
                    CreatedAt = _clock.UtcNow
                });
            }

            if (!string.IsNullOrWhiteSpace(repoResult.WorktreePath))
            {
                taskRepo.WorktreePath = repoResult.WorktreePath;
            }

            if (!repoResult.Success)
            {
                taskRepo.Status = TaskRepoStatus.Failed;
                allSuccess = false;
                continue;
            }

            if (!string.IsNullOrWhiteSpace(repoResult.CommitSha))
            {
                _db.ChangeSets.Add(new ChangeSet
                {
                    RunId = run.Id,
                    TaskRepoId = taskRepo.Id,
                    CommitSha = repoResult.CommitSha!,
                    FilesJson = JsonUtil.Serialize(repoResult.Files),
                    DiffStat = repoResult.DiffStat ?? string.Empty,
                    DiffText = repoResult.DiffText ?? string.Empty,
                    CreatedAt = _clock.UtcNow
                });
            }

            if (repoResult.Pushed &&
                !string.IsNullOrWhiteSpace(taskRepo.Repo?.ScmProject) &&
                !string.IsNullOrWhiteSpace(repoResult.CommitSha))
            {
                var scm = _scmFactory.Create(_config.Scm.Default);
                if (scm is null)
                {
                    _logger.LogWarning("No SCM provider configured; skipping MR for {Repo}.", taskRepo.Repo?.ConfigId);
                }
                else
                {
                    try
                    {
                        var review = await scm.CreateReviewAsync(new CreateReviewRequest(
                            taskRepo.Repo!.ScmProject!,
                            repoResult.Branch,
                            taskRepo.Repo.DefaultBranch,
                            $"[Autofix] {task.Title}",
                            BuildReviewDescription(task, run, repoResult),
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
                            repo = taskRepo.Repo.ConfigId,
                            url = review.Url,
                            number = review.Number
                        });
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to create MR for {Repo}; keeping the branch for manual review.", taskRepo.Repo?.ConfigId);
                    }
                }
            }

            taskRepo.Status = TaskRepoStatus.ReadyToMerge;
        }

        if (allSuccess)
        {
            task.Status = TaskLifecycleStatus.Review;
            task.UpdatedAt = _clock.UtcNow;
            _notifications.Queue("review.ready", null, task.Title, new
            {
                taskId = task.Id,
                runId = run.Id,
                repos = taskRepos.Select(tr => tr.Repo?.ConfigId).ToArray()
            });
            _audit.Add(ActorType.Runner, actor, "run.succeeded", run.Id.ToString(), null, new { taskId = task.Id });
        }
        else
        {
            var retried = await _retry.TryRetryAsync(task, run.RunnerId, request.Error ?? request.Summary, cancellationToken);
            if (!retried)
            {
                task.Status = TaskLifecycleStatus.Failed;
                task.UpdatedAt = _clock.UtcNow;
                _notifications.Queue("run.failed", null, task.Title, new
                {
                    taskId = task.Id,
                    runId = run.Id,
                    error = request.Error ?? request.Summary
                });
            }

            _audit.Add(ActorType.Runner, actor, "run.failed", run.Id.ToString(), null, new { error = request.Error, retried });
        }

        await _db.SaveChangesAsync(cancellationToken);

        if (allSuccess)
        {
            await _completion.CompleteAfterReviewAsync(task, taskRepos, cancellationToken);
        }

        return new TaskViewSummary(task.Id, task.Status);
    }

    private async Task<TaskViewSummary> CompleteMergePrecheckAsync(
        Run run,
        WorkTask task,
        RunnerJobResultRequest request,
        string actor,
        CancellationToken cancellationToken)
    {
        run.Status = request.Success ? RunStatus.Succeeded : RunStatus.Failed;
        run.EndedAt = _clock.UtcNow;
        run.Summary = request.Summary;

        if (!request.Success)
        {
            if (TaskLifecycle.CanTransition(task.Status, TaskLifecycleStatus.Blocked))
            {
                task.Status = TaskLifecycleStatus.Blocked;
                task.UpdatedAt = _clock.UtcNow;
            }
            _notifications.Queue("merge.precheck_failed", null, task.Title, new
            {
                taskId = task.Id,
                runId = run.Id,
                error = request.Error ?? request.Summary
            });
            _audit.Add(ActorType.Runner, actor, "merge.precheck_failed", run.Id.ToString(), null, new { request.Error });
            await _db.SaveChangesAsync(cancellationToken);
            return new TaskViewSummary(task.Id, task.Status);
        }

        await _db.SaveChangesAsync(cancellationToken);

        var taskRepos = task.TaskRepos.ToList();
        var taskRepoIds = taskRepos.Select(tr => tr.Id).ToArray();
        var pullRequests = await _db.PullRequests
            .AsNoTracking()
            .Where(p => taskRepoIds.Contains(p.TaskRepoId))
            .ToListAsync(cancellationToken);
        var changes = await _db.ChangeSets
            .AsNoTracking()
            .Where(c => taskRepoIds.Contains(c.TaskRepoId))
            .ToListAsync(cancellationToken);

        foreach (var taskRepo in taskRepos)
        {
            if (!pullRequests.Any(p => p.TaskRepoId == taskRepo.Id))
            {
                continue;
            }

            var commitSha = changes.FirstOrDefault(c => c.TaskRepoId == taskRepo.Id)?.CommitSha;
            var passed = !string.IsNullOrWhiteSpace(commitSha) &&
                         await _db.Runs.AnyAsync(r =>
                             r.Kind == RunKind.MergePrecheck &&
                             r.TaskRepoId == taskRepo.Id &&
                             r.Status == RunStatus.Succeeded &&
                             r.CommitSha == commitSha,
                             cancellationToken);
            if (!passed)
            {
                _notifications.Queue("merge.precheck_passed", null, task.Title, new
                {
                    taskId = task.Id,
                    taskRepoId = taskRepo.Id
                });
                return new TaskViewSummary(task.Id, task.Status);
            }
        }

        _audit.Add(ActorType.Runner, actor, "merge.precheck_passed", run.Id.ToString(), null, new { taskId = task.Id });
        await _merge.MergeTaskAsync(
            task.Id,
            actor,
            automatic: true,
            skipPrecheck: true,
            cancellationToken: cancellationToken);
        return new TaskViewSummary(task.Id, task.Status);
    }

    private static string BuildReviewDescription(WorkTask task, Run run, RunnerRepoResult repoResult)
    {
        return $"""
        Autofix automated change from a member runner.

        - Task-Id: `{task.Id}`
        - Run-Id: `{run.Id}`
        - Branch: `{repoResult.Branch}`
        - Commit: `{repoResult.CommitSha}`
        - Files: {repoResult.Files.Count}
        - Diff: {repoResult.DiffStat}

        Please review the diff and verification evidence before merging.
        """;
    }
}

public sealed record TaskViewSummary(Guid TaskId, TaskLifecycleStatus Status);
