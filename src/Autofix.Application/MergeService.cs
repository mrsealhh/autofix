using Autofix.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Autofix.Application;

public sealed class MergeService
{
    private readonly IAutofixDbContext _db;
    private readonly AutofixConfig _config;
    private readonly MergePolicyService _policy;
    private readonly IScmProviderFactory _scmFactory;
    private readonly IMergeQueue _mergeQueue;
    private readonly MergePrecheckService _precheck;
    private readonly NotificationService _notifications;
    private readonly AuditService _audit;
    private readonly IClock _clock;
    private readonly ILogger<MergeService> _logger;

    public MergeService(
        IAutofixDbContext db,
        AutofixConfig config,
        MergePolicyService policy,
        IScmProviderFactory scmFactory,
        IMergeQueue mergeQueue,
        MergePrecheckService precheck,
        NotificationService notifications,
        AuditService audit,
        IClock clock,
        ILogger<MergeService> logger)
    {
        _db = db;
        _config = config;
        _policy = policy;
        _scmFactory = scmFactory;
        _mergeQueue = mergeQueue;
        _precheck = precheck;
        _notifications = notifications;
        _audit = audit;
        _clock = clock;
        _logger = logger;
    }

    public async Task<MergePolicyView> MergeTaskAsync(
        Guid taskId,
        string actor,
        bool automatic,
        bool skipPrecheck = false,
        CancellationToken cancellationToken = default)
    {
        var decision = await _policy.EvaluateAsync(taskId, cancellationToken);
        if (!decision.Allowed)
        {
            return decision;
        }

        var task = await _db.Tasks
            .Include(t => t.TaskRepos).ThenInclude(r => r.Repo)
            .FirstOrDefaultAsync(t => t.Id == taskId, cancellationToken)
            ?? throw new InvalidOperationException("Task not found.");

        var taskRepoIds = task.TaskRepos.Select(r => r.Id).ToArray();
        var pullRequests = await _db.PullRequests.Where(p => taskRepoIds.Contains(p.TaskRepoId)).ToListAsync(cancellationToken);
        var scm = _scmFactory.Create(_config.Scm.Default);

        if (_config.Delivery.Merge.Precheck && !skipPrecheck)
        {
            foreach (var taskRepo in task.TaskRepos)
            {
                var pr = pullRequests.FirstOrDefault(p => p.TaskRepoId == taskRepo.Id);
                if (pr is null || string.IsNullOrWhiteSpace(taskRepo.Repo?.ScmProject))
                {
                    continue;
                }

                var change = await _db.ChangeSets
                    .FirstOrDefaultAsync(c => c.TaskRepoId == taskRepo.Id, cancellationToken);
                var commitSha = change?.CommitSha;
                if (string.IsNullOrWhiteSpace(commitSha))
                {
                    decision.Allowed = false;
                    decision.Blockers.Add($"no committed change to precheck for {taskRepo.Repo.ConfigId}");
                    break;
                }

                var passed = await _db.Runs.AnyAsync(r =>
                                 r.Kind == RunKind.MergePrecheck &&
                                 r.TaskRepoId == taskRepo.Id &&
                                 r.Status == RunStatus.Succeeded &&
                                 r.CommitSha == commitSha,
                                 cancellationToken);
                if (passed)
                {
                    continue;
                }

                var repoConfig = _config.Repos.FirstOrDefault(r =>
                    string.Equals(r.Id, taskRepo.Repo!.ConfigId, StringComparison.OrdinalIgnoreCase));
                var module = taskRepo.ModuleId.HasValue
                    ? await _db.Modules.FirstOrDefaultAsync(m => m.Id == taskRepo.ModuleId.Value, cancellationToken)
                    : null;

                if (!string.IsNullOrWhiteSpace(taskRepo.WorktreePath) &&
                    Directory.Exists(taskRepo.WorktreePath) &&
                    repoConfig is not null)
                {
                    var result = await _precheck.RunLocalAsync(taskRepo, taskRepo.Repo!, repoConfig, module, cancellationToken);
                    if (!result.Passed)
                    {
                        decision.Allowed = false;
                        decision.Blockers.Add($"merge precheck failed for {taskRepo.Repo.ConfigId}: {result.Error}");
                        _notifications.Queue("merge.precheck_failed", null, task.Title, new
                        {
                            taskId = task.Id,
                            taskRepoId = taskRepo.Id,
                            error = result.Error
                        });
                        break;
                    }

                    // The rebase may have rewritten the branch head; keep the
                    // ChangeSet and the precheck evidence on the new commit.
                    if (!string.IsNullOrWhiteSpace(result.CommitSha) && change is not null)
                    {
                        change.CommitSha = result.CommitSha;
                    }

                    var runnerId = await _db.Runs
                        .Where(r => r.TaskId == task.Id && r.Kind == RunKind.Work)
                        .OrderByDescending(r => r.StartedAt ?? r.EndedAt)
                        .Select(r => r.RunnerId)
                        .FirstOrDefaultAsync(cancellationToken);
                    _db.Runs.Add(new Run
                    {
                        TaskId = task.Id,
                        TaskRepoId = taskRepo.Id,
                        RunnerId = runnerId,
                        Kind = RunKind.MergePrecheck,
                        CommitSha = result.CommitSha ?? commitSha,
                        Status = RunStatus.Succeeded,
                        StartedAt = _clock.UtcNow,
                        EndedAt = _clock.UtcNow,
                        Summary = "Local merge precheck passed."
                    });
                    continue;
                }

                var pending = await _db.Runs.AnyAsync(r =>
                    r.Kind == RunKind.MergePrecheck &&
                    r.TaskRepoId == taskRepo.Id &&
                    (r.Status == RunStatus.Pending || r.Status == RunStatus.Running),
                    cancellationToken);
                if (!pending)
                {
                    var runnerId = await _db.Runs
                        .Where(r => r.TaskId == task.Id && r.Kind == RunKind.Work)
                        .OrderByDescending(r => r.StartedAt ?? r.EndedAt)
                        .Select(r => r.RunnerId)
                        .FirstOrDefaultAsync(cancellationToken);

                    // Prefer the runner that produced the change, but fall back to
                    // any online runner when that machine went away.
                    var affinityOnline = runnerId != Guid.Empty &&
                                         await _db.Runners.AnyAsync(r =>
                                             r.Id == runnerId &&
                                             r.Status == RunnerStatus.Online &&
                                             !r.Paused,
                                             cancellationToken);
                    if (!affinityOnline)
                    {
                        runnerId = await _db.Runners
                            .Where(r => r.Status == RunnerStatus.Online && !r.Paused)
                            .OrderByDescending(r => r.AutoAccept)
                            .Select(r => r.Id)
                            .FirstOrDefaultAsync(cancellationToken);
                    }

                    if (runnerId == Guid.Empty)
                    {
                        decision.Allowed = false;
                        decision.Blockers.Add($"no runner available for merge precheck ({taskRepo.Repo.ConfigId})");
                        break;
                    }

                    _db.Runs.Add(new Run
                    {
                        TaskId = task.Id,
                        TaskRepoId = taskRepo.Id,
                        RunnerId = runnerId,
                        Kind = RunKind.MergePrecheck,
                        CommitSha = commitSha,
                        Status = RunStatus.Pending
                    });
                }

                decision.Allowed = false;
                decision.Blockers.Add($"merge precheck pending for {taskRepo.Repo.ConfigId}");
            }

            if (!decision.Allowed)
            {
                await _db.SaveChangesAsync(cancellationToken);
                return decision;
            }
        }

        if (scm is null && pullRequests.Count > 0)
        {
            decision.Allowed = false;
            decision.Blockers.Add("no SCM provider configured");
            return decision;
        }

        var merged = 0;
        foreach (var taskRepo in task.TaskRepos)
        {
            var pr = pullRequests.FirstOrDefault(p => p.TaskRepoId == taskRepo.Id);
            if (pr is null || string.IsNullOrWhiteSpace(taskRepo.Repo?.ScmProject) || scm is null)
            {
                continue;
            }

            // Merge queue: serialize merges per repository. This prevents two
            // tasks from racing the same target branch in one control plane.
            await using var lease = await _mergeQueue.AcquireAsync(taskRepo.RepoId, cancellationToken);

            var alreadyMerged = await _db.PullRequests
                .AsNoTracking()
                .AnyAsync(p => p.Id == pr.Id && p.State == "merged", cancellationToken);
            if (alreadyMerged)
            {
                taskRepo.Status = TaskRepoStatus.Merged;
                pr.State = "merged";
                continue;
            }

            try
            {
                var checks = await scm.GetChecksAsync(taskRepo.Repo!.ScmProject!, pr.Number, cancellationToken);
                var failedChecks = checks
                    .Where(c => c.Equals("failed", StringComparison.OrdinalIgnoreCase) ||
                                c.Equals("failure", StringComparison.OrdinalIgnoreCase) ||
                                c.Equals("canceled", StringComparison.OrdinalIgnoreCase) ||
                                c.Equals("cancelled", StringComparison.OrdinalIgnoreCase) ||
                                c.Equals("error", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (failedChecks.Length > 0)
                {
                    decision.Allowed = false;
                    decision.Blockers.Add($"SCM checks failed for {taskRepo.Repo.ConfigId}: {string.Join(',', failedChecks)}");
                    break;
                }
            }
            catch (Exception ex)
            {
                decision.Allowed = false;
                decision.Blockers.Add($"cannot read SCM checks for {taskRepo.Repo!.ConfigId}: {ex.Message}");
                break;
            }

            var change = await _db.ChangeSets.FirstOrDefaultAsync(c => c.TaskRepoId == taskRepo.Id, cancellationToken);
            await scm.MergeAsync(taskRepo.Repo!.ScmProject!, pr.Number, change?.CommitSha, cancellationToken);
            taskRepo.Status = TaskRepoStatus.Merged;
            pr.State = "merged";
            merged++;
        }

        if (!decision.Allowed)
        {
            if (merged > 0)
            {
                task.Status = TaskLifecycleStatus.PartiallyMerged;
                task.UpdatedAt = _clock.UtcNow;
                _notifications.Queue("task.partially_merged", null, task.Title, new
                {
                    taskId = task.Id,
                    merged,
                    blockers = decision.Blockers
                });
                await _db.SaveChangesAsync(cancellationToken);
            }

            return decision;
        }

        task.Status = TaskLifecycleStatus.Merged;
        task.UpdatedAt = _clock.UtcNow;

        // Local-only repos (no remote/PR) still represent a merged task in the
        // assisted-publish flow; keep the UI consistent with the task status.
        if (pullRequests.Count == 0)
        {
            foreach (var taskRepo in task.TaskRepos)
            {
                if (taskRepo.Status == TaskRepoStatus.ReadyToMerge)
                {
                    taskRepo.Status = TaskRepoStatus.Merged;
                }
            }
        }

        _notifications.Queue("task.merged", null, task.Title, new
        {
            taskId = task.Id,
            actor,
            automatic,
            mergedPullRequests = merged
        });
        _audit.Add(automatic ? ActorType.System : ActorType.User, actor, "task.merged", task.Id.ToString(), null, new
        {
            automatic,
            score = decision.Score,
            reasons = decision.Reasons,
            merged
        });

        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Task {TaskId} merged by {Actor} (automatic={Automatic}, PRs={Merged}).", task.Id, actor, automatic, merged);
        return decision;
    }
}
