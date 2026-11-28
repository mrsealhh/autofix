using System.Text.RegularExpressions;
using Autofix.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Autofix.Application;

public sealed class ReleaseService
{
    private readonly IAutofixDbContext _db;
    private readonly AutofixConfig _config;
    private readonly ISkillCatalog _skills;
    private readonly IReleaseSigner _signer;
    private readonly IHealthChecker _health;
    private readonly NotificationService _notifications;
    private readonly AuditService _audit;
    private readonly IClock _clock;
    private readonly Microsoft.Extensions.Logging.ILogger<ReleaseService> _logger;

    public ReleaseService(
        IAutofixDbContext db,
        AutofixConfig config,
        ISkillCatalog skills,
        IReleaseSigner signer,
        IHealthChecker health,
        NotificationService notifications,
        AuditService audit,
        IClock clock,
        Microsoft.Extensions.Logging.ILogger<ReleaseService> logger)
    {
        _db = db;
        _config = config;
        _skills = skills;
        _signer = signer;
        _health = health;
        _notifications = notifications;
        _audit = audit;
        _clock = clock;
        _logger = logger;
    }

    public Task<PublishOrderView> PrepareAsync(
        Guid taskId,
        PrepareReleaseRequest request,
        string actor,
        CancellationToken cancellationToken = default)
    {
        return PrepareBatchAsync(new[] { taskId }, request, actor, cancellationToken);
    }

    public async Task<PublishOrderView> PrepareBatchAsync(
        IReadOnlyCollection<Guid> taskIds,
        PrepareReleaseRequest request,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var distinctTaskIds = taskIds.Distinct().ToArray();
        var tasks = await _db.Tasks
            .Include(t => t.Project)
            .Include(t => t.TaskRepos).ThenInclude(r => r.Repo)
            .Where(t => distinctTaskIds.Contains(t.Id))
            .ToListAsync(cancellationToken);

        if (tasks.Count != distinctTaskIds.Length)
        {
            throw new InvalidOperationException("One or more tasks were not found.");
        }

        var primary = tasks[0];
        if (tasks.Any(t => t.ProjectId != primary.ProjectId))
        {
            throw new InvalidOperationException("A batch release must contain tasks from the same project.");
        }

        if (tasks.Any(t => t.Status is not (TaskLifecycleStatus.Review or TaskLifecycleStatus.Merged)))
        {
            throw new InvalidOperationException("All tasks must be in Review or Merged to prepare a release.");
        }

        var allTaskRepos = tasks.SelectMany(t => t.TaskRepos).ToList();

        var skill = _skills.Get(request.SkillId)
            ?? throw new InvalidOperationException($"Publish skill '{request.SkillId}' was not found in {_config.Server.SkillsDirectory}.");

        if (!string.Equals(skill.Kind, "pipeline", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Skill '{skill.Id}' is '{skill.Kind}'. Only pipeline skills are supported for assisted publish.");
        }

        var platform = request.Platform;
        if (!skill.Platforms.Contains(platform, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Skill '{skill.Id}' does not support platform '{platform}'.");
        }

        var taskRepoIds = allTaskRepos.Select(r => r.Id).ToArray();
        var changeSets = await _db.ChangeSets.Where(c => taskRepoIds.Contains(c.TaskRepoId)).ToListAsync(cancellationToken);
        var pullRequests = await _db.PullRequests.Where(p => taskRepoIds.Contains(p.TaskRepoId)).ToListAsync(cancellationToken);

        var releaseIdsInFlight = await _db.Releases
            .Where(r => r.ProjectId == primary.ProjectId &&
                        r.Env == request.Env &&
                        (r.Status == ReleaseStatus.OrderReady || r.Status == ReleaseStatus.Executing))
            .Select(r => r.Id)
            .ToListAsync(cancellationToken);
        var environmentBusy = await _db.PublishOrders.AnyAsync(
            o => releaseIdsInFlight.Contains(o.ReleaseId) &&
                 (o.Status == PublishOrderStatus.Ready || o.Status == PublishOrderStatus.Executing) &&
                 o.ExpiresAt > _clock.UtcNow,
            cancellationToken);
        if (environmentBusy)
        {
            throw new InvalidOperationException($"Environment '{request.Env}' already has a pending publish order.");
        }

        var approvalMode = _config.Publish.Approval.Overrides.TryGetValue(request.Env, out var overrideMode)
            ? overrideMode
            : _config.Publish.Approval.Default;
        var requiresApproval = !string.Equals(approvalMode, "none", StringComparison.OrdinalIgnoreCase);

        var releaseId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var expiresAt = _clock.UtcNow.AddHours(Math.Max(1, _config.Publish.OrderTtlHours));

        var components = allTaskRepos.Select(tr =>
        {
            var change = changeSets.FirstOrDefault(c => c.TaskRepoId == tr.Id);
            var pr = pullRequests.FirstOrDefault(p => p.TaskRepoId == tr.Id);
            return new
            {
                taskId = tr.TaskId,
                repo = tr.Repo?.ConfigId ?? tr.RepoId.ToString(),
                role = tr.Repo?.Role.ToString(),
                branch = tr.Branch,
                commit = change?.CommitSha,
                pullRequest = pr?.Url
            };
        }).ToArray();

        var manifest = new
        {
            releaseId,
            project = primary.Project?.Key,
            env = request.Env,
            platform,
            components,
            createdAt = _clock.UtcNow
        };

        var payload = new
        {
            orderId,
            releaseId,
            project = primary.Project?.Key,
            env = request.Env,
            platform,
            tasks = distinctTaskIds,
            skill = new
            {
                skill.Id,
                skill.Version,
                skill.Hash,
                steps = skill.Steps.Select(s => new { s.Id, s.Run, s.Args, s.TimeoutMinutes }),
                rollback = skill.Rollback.Select(s => new { s.Id, s.Run, s.Args, s.TimeoutMinutes })
            },
            manifest,
            expiresAt
        };

        var payloadJson = JsonUtil.Serialize(payload);
        var signature = _signer.Sign(payloadJson);

        var release = new Release
        {
            Id = releaseId,
            ProjectId = primary.ProjectId,
            Env = request.Env,
            Platform = platform,
            ManifestJson = JsonUtil.Serialize(manifest),
            TaskIdsJson = JsonUtil.Serialize(distinctTaskIds),
            Status = ReleaseStatus.OrderReady,
            CreatedAt = _clock.UtcNow
        };
        var order = new PublishOrder
        {
            Id = orderId,
            ReleaseId = releaseId,
            SkillId = skill.Id,
            SkillVersion = skill.Version,
            SkillHash = skill.Hash,
            Env = request.Env,
            Platform = platform,
            PayloadJson = payloadJson,
            Signature = signature,
            ExpiresAt = expiresAt,
            Status = PublishOrderStatus.Ready,
            RequiresApproval = requiresApproval
        };
        _db.Releases.Add(release);
        _db.PublishOrders.Add(order);

        _notifications.Queue("publish.order_ready", null, primary.Title, new
        {
            taskIds = distinctTaskIds,
            orderId,
            releaseId,
            env = request.Env,
            platform,
            skill = skill.Id,
            expiresAt
        });

        _audit.Add(ActorType.User, actor, "publish.order_ready", orderId.ToString(), null, new
        {
            taskIds = distinctTaskIds,
            releaseId,
            env = request.Env,
            platform,
            skill = skill.Id,
            skillHash = skill.Hash
        });

        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Prepared publish order {OrderId} for {TaskCount} task(s) using {Skill}.", orderId, tasks.Count, skill.Id);

        return ToView(order, release, primary.Project?.Key ?? string.Empty);
    }

    public async Task<List<PublishOrderView>> ListAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        var orders = await _db.PublishOrders
            .OrderByDescending(o => o.ExpiresAt)
            .Take(limit)
            .ToListAsync(cancellationToken);
        var releases = await _db.Releases.ToListAsync(cancellationToken);
        var projects = await _db.Projects.ToListAsync(cancellationToken);

        return orders.Select(order =>
        {
            var release = releases.FirstOrDefault(r => r.Id == order.ReleaseId);
            var project = release is null ? null : projects.FirstOrDefault(p => p.Id == release.ProjectId);
            return ToView(order, release, project?.Key ?? string.Empty);
        }).ToList();
    }

    public async Task<PublishOrderView?> GetAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var order = await _db.PublishOrders.FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);
        if (order is null)
        {
            return null;
        }

        var release = await _db.Releases.FirstOrDefaultAsync(r => r.Id == order.ReleaseId, cancellationToken);
        var project = release is null ? null : await _db.Projects.FirstOrDefaultAsync(p => p.Id == release.ProjectId, cancellationToken);
        return ToView(order, release, project?.Key ?? string.Empty);
    }

    public async Task<PublishOrderView> MarkExecutedAsync(
        Guid orderId,
        ExecutePublishOrderRequest request,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var order = await _db.PublishOrders.FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken)
            ?? throw new InvalidOperationException("Publish order not found.");
        var release = await _db.Releases.FirstOrDefaultAsync(r => r.Id == order.ReleaseId, cancellationToken)
            ?? throw new InvalidOperationException("Release not found.");
        var project = await _db.Projects.FirstOrDefaultAsync(p => p.Id == release.ProjectId, cancellationToken);
        var projectKey = project?.Key ?? string.Empty;

        if (order.Status is not (PublishOrderStatus.Ready or PublishOrderStatus.Executing))
        {
            throw new InvalidOperationException($"Publish order is not open; current status is {order.Status}.");
        }

        if (order.RequiresApproval && order.ApprovedAt is null)
        {
            throw new InvalidOperationException("Publish order requires approval before execution.");
        }

        if (order.ExpiresAt <= _clock.UtcNow)
        {
            order.Status = PublishOrderStatus.Expired;
            release.Status = ReleaseStatus.Failed;
            await _db.SaveChangesAsync(cancellationToken);
            throw new InvalidOperationException("Publish order expired.");
        }

        order.ExecutedBy = request.ExecutedBy;
        order.ExecutedAt = _clock.UtcNow;
        order.LogRef = request.LogRef;

        if (!request.Success)
        {
            order.Status = PublishOrderStatus.Failed;
            release.Status = ReleaseStatus.Failed;
            _notifications.Queue("publish.failed", null, order.SkillId, new
            {
                orderId = order.Id,
                releaseId = order.ReleaseId,
                executedBy = request.ExecutedBy,
                log = request.LogRef
            });
            _audit.Add(ActorType.User, actor, "publish.failed", order.Id.ToString(), null, new { request.LogRef });
            await _db.SaveChangesAsync(cancellationToken);
            return ToView(order, release, projectKey);
        }

        order.Status = PublishOrderStatus.Executed;
        release.Status = ReleaseStatus.Executed;
        await _db.SaveChangesAsync(cancellationToken);

        var skill = _skills.Get(order.SkillId);
        var health = skill is null
            ? new HealthCheckResult(true, new[] { "no local skill manifest; skipped health check" })
            : await _health.CheckAsync(skill.PostConditions, cancellationToken);

        if (health.Ok)
        {
            order.Status = PublishOrderStatus.Executed;
            release.Status = ReleaseStatus.Verified;
            _notifications.Queue("publish.verified", null, order.SkillId, new
            {
                orderId = order.Id,
                releaseId = order.ReleaseId,
                health = health.Details
            });
            _audit.Add(ActorType.User, actor, "publish.verified", order.Id.ToString(), null, new { health = health.Details });
        }
        else
        {
            order.Status = PublishOrderStatus.Failed;
            release.Status = ReleaseStatus.Failed;
            _notifications.Queue("publish.failed", null, order.SkillId, new
            {
                orderId = order.Id,
                releaseId = order.ReleaseId,
                health = health.Details
            });
            _audit.Add(ActorType.User, actor, "publish.verification_failed", order.Id.ToString(), null, new { health = health.Details });
        }

        await _db.SaveChangesAsync(cancellationToken);
        return ToView(order, release, projectKey);
    }

    private PublishOrderView ToView(PublishOrder order, Release? release, string projectKey)
    {
        return new PublishOrderView
        {
            OrderId = order.Id,
            ReleaseId = order.ReleaseId,
            Project = projectKey,
            Env = order.Env,
            Platform = order.Platform,
            SkillId = order.SkillId,
            SkillVersion = order.SkillVersion,
            SkillHash = order.SkillHash,
            PayloadJson = order.PayloadJson,
            Signature = order.Signature,
            PublicKeyBase64 = _signer.PublicKeyBase64,
            KeyId = _signer.KeyId,
            ExpiresAt = order.ExpiresAt,
            Status = order.Status,
            RequiresApproval = order.RequiresApproval,
            ApprovedBy = order.ApprovedBy,
            ApprovedAt = order.ApprovedAt
        };
    }

    public async Task<PublishOrderView> ApproveAsync(
        Guid orderId,
        string approver,
        CancellationToken cancellationToken = default)
    {
        var order = await _db.PublishOrders.FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken)
            ?? throw new InvalidOperationException("Publish order not found.");

        if (order.Status is not (PublishOrderStatus.Ready or PublishOrderStatus.Executing))
        {
            throw new InvalidOperationException($"Publish order is not open; current status is {order.Status}.");
        }

        order.ApprovedBy = approver;
        order.ApprovedAt = _clock.UtcNow;

        var release = await _db.Releases.FirstOrDefaultAsync(r => r.Id == order.ReleaseId, cancellationToken);
        var project = release is null ? null : await _db.Projects.FirstOrDefaultAsync(p => p.Id == release.ProjectId, cancellationToken);

        _notifications.Queue("publish.approved", null, order.SkillId, new
        {
            orderId = order.Id,
            releaseId = order.ReleaseId,
            approver
        });
        _audit.Add(ActorType.User, approver, "publish.approved", order.Id.ToString(), null, new { order.RequiresApproval });
        await _db.SaveChangesAsync(cancellationToken);
        return ToView(order, release, project?.Key ?? string.Empty);
    }

    public async Task<PublishOrderView> MarkRolledBackAsync(
        Guid orderId,
        ExecutePublishOrderRequest request,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var order = await _db.PublishOrders.FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken)
            ?? throw new InvalidOperationException("Publish order not found.");
        var release = await _db.Releases.FirstOrDefaultAsync(r => r.Id == order.ReleaseId, cancellationToken)
            ?? throw new InvalidOperationException("Release not found.");
        var project = await _db.Projects.FirstOrDefaultAsync(p => p.Id == release.ProjectId, cancellationToken);

        if (order.Status is not (PublishOrderStatus.Executed or PublishOrderStatus.Failed))
        {
            throw new InvalidOperationException($"Publish order cannot be rolled back from status {order.Status}.");
        }

        order.Status = PublishOrderStatus.RolledBack;
        order.LogRef = request.LogRef;
        release.Status = ReleaseStatus.RolledBack;

        _notifications.Queue("publish.rolled_back", null, order.SkillId, new
        {
            orderId = order.Id,
            releaseId = order.ReleaseId,
            executedBy = request.ExecutedBy,
            log = request.LogRef
        });
        _audit.Add(ActorType.User, actor, "publish.rolled_back", order.Id.ToString(), null, new { request.LogRef });
        await _db.SaveChangesAsync(cancellationToken);
        return ToView(order, release, project?.Key ?? string.Empty);
    }
}

public sealed class MergePolicyService
{
    private readonly IAutofixDbContext _db;
    private readonly AutofixConfig _config;
    private readonly IClock _clock;
    private readonly Microsoft.Extensions.Logging.ILogger<MergePolicyService> _logger;

    public MergePolicyService(
        IAutofixDbContext db,
        AutofixConfig config,
        IClock clock,
        Microsoft.Extensions.Logging.ILogger<MergePolicyService> logger)
    {
        _db = db;
        _config = config;
        _clock = clock;
        _logger = logger;
    }

    public async Task<MergePolicyView> EvaluateAsync(Guid taskId, CancellationToken cancellationToken = default)
    {
        var task = await _db.Tasks
            .Include(t => t.TaskRepos)
            .Include(t => t.Runs).ThenInclude(r => r.Verifications)
            .FirstOrDefaultAsync(t => t.Id == taskId, cancellationToken)
            ?? throw new InvalidOperationException("Task not found.");

        var taskRepoIds = task.TaskRepos.Select(r => r.Id).ToArray();
        var changeSets = await _db.ChangeSets.Where(c => taskRepoIds.Contains(c.TaskRepoId)).ToListAsync(cancellationToken);
        var files = changeSets
            .SelectMany(c => JsonUtil.ToList(c.FilesJson))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var diffLines = changeSets.Sum(c => CountDiffLines(c.DiffStat));

        var view = new MergePolicyView
        {
            ChangedFiles = files.Count,
            DiffLines = diffLines
        };

        var policy = _config.Delivery.Merge;
        if (string.Equals(policy.Mode, "disabled", StringComparison.OrdinalIgnoreCase))
        {
            view.Blockers.Add("merge policy is disabled");
            return view;
        }

        if (string.Equals(policy.Mode, "human", StringComparison.OrdinalIgnoreCase))
        {
            view.RequiresApproval = true;
            view.Reasons.Add("merge mode is human");
        }

        if (files.Count > policy.Limits.MaxFiles)
        {
            view.Score += 2;
            view.Reasons.Add($"changed files {files.Count} > {policy.Limits.MaxFiles}");
        }

        if (diffLines > policy.Limits.MaxDiffLines)
        {
            view.Score += 2;
            view.Reasons.Add($"diff lines {diffLines} > {policy.Limits.MaxDiffLines}");
        }

        foreach (var file in files)
        {
            if (policy.ProtectedPaths.Any(glob => GlobMatch(glob, file)))
            {
                view.Score += 4;
                view.Blockers.Add($"protected path: {file}");
            }

            if (file.Contains("/Migrations/", StringComparison.OrdinalIgnoreCase) ||
                file.Contains("\\Migrations\\", StringComparison.OrdinalIgnoreCase))
            {
                view.Score += 4;
                view.Blockers.Add($"migration: {file}");
            }

            if (IsDependencyFile(file))
            {
                view.Score += 2;
                view.Reasons.Add($"dependency change: {file}");
            }
        }

        var pullRequests = await _db.PullRequests
            .Where(p => taskRepoIds.Contains(p.TaskRepoId))
            .ToListAsync(cancellationToken);
        if (pullRequests.Count == 0 &&
            !string.Equals(_config.Server.ExecutionMode, "local", StringComparison.OrdinalIgnoreCase))
        {
            view.Blockers.Add("no pull request for remote execution");
        }

        var verifications = task.Runs.SelectMany(r => r.Verifications).ToList();
        if (verifications.Count == 0)
        {
            view.Blockers.Add("no verification evidence");
        }
        else if (verifications.Any(v => v.Status == VerificationStatus.Failed))
        {
            view.Blockers.Add("a verification is failed");
        }

        view.Allowed = view.Blockers.Count == 0 && view.Score < 5;
        view.RequiresApproval = view.RequiresApproval || view.Score >= 3;
        if (!view.Allowed && view.Blockers.Count == 0)
        {
            view.Reasons.Add("risk score >= 5");
        }

        _logger.LogInformation("Merge policy for task {TaskId}: allowed={Allowed}, score={Score}, files={Files}, lines={Lines}.",
            taskId, view.Allowed, view.Score, view.ChangedFiles, view.DiffLines);
        return view;
    }

    private static int CountDiffLines(string diffStat)
    {
        if (string.IsNullOrWhiteSpace(diffStat))
        {
            return 0;
        }

        var total = 0;
        foreach (Match match in Regex.Matches(diffStat, @"\|\s+(\d+)"))
        {
            if (int.TryParse(match.Groups[1].Value, out var value))
            {
                total += value;
            }
        }

        return total;
    }

    private static bool IsDependencyFile(string file)
    {
        var name = Path.GetFileName(file).ToLowerInvariant();
        return name is "package.json" or "package-lock.json" or "pnpm-lock.yaml" or "yarn.lock"
            or "packages.lock.json" or "directory.packages.props"
            || name.EndsWith(".csproj", StringComparison.Ordinal)
            || name.EndsWith(".sln", StringComparison.Ordinal);
    }

    private static bool GlobMatch(string glob, string path)
    {
        var normalizedPath = path.Replace('\\', '/');
        var normalizedGlob = glob.Replace('\\', '/');
        var patterns = new List<string> { normalizedGlob };
        if (normalizedGlob.StartsWith("**/", StringComparison.Ordinal))
        {
            patterns.Add(normalizedGlob[3..]);
        }

        return patterns.Any(pattern =>
        {
            var regex = "^" + Regex.Escape(pattern)
                .Replace(@"\*\*", ".*")
                .Replace(@"\*", "[^/]*")
                .Replace(@"\?", ".") + "$";
            return Regex.IsMatch(normalizedPath, regex, RegexOptions.IgnoreCase);
        });
    }
}
