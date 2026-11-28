using Autofix.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Autofix.Application;

public sealed class TaskService
{
    private readonly IAutofixDbContext _db;
    private readonly AutofixConfig _config;
    private readonly RoutingService _routing;
    private readonly NotificationService _notifications;
    private readonly AuditService _audit;
    private readonly IClock _clock;
    private readonly ILogger<TaskService> _logger;

    public TaskService(
        IAutofixDbContext db,
        AutofixConfig config,
        RoutingService routing,
        NotificationService notifications,
        AuditService audit,
        IClock clock,
        ILogger<TaskService> logger)
    {
        _db = db;
        _config = config;
        _routing = routing;
        _notifications = notifications;
        _audit = audit;
        _clock = clock;
        _logger = logger;
    }

    public async Task<TaskView> CreateFromRequirementAsync(
        CreateRequirementRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            throw new ArgumentException("Title is required.", nameof(request));
        }

        var routing = await _routing.RouteAsync(request, cancellationToken);
        var project = await _db.Projects.FirstOrDefaultAsync(p => p.Id == routing.ProjectId, cancellationToken)
            ?? throw new InvalidOperationException("Routed project was not found.");

        var requirement = new Requirement
        {
            ProjectId = project.Id,
            Source = request.Source,
            ExternalId = request.ExternalId,
            Title = request.Title.Trim(),
            Body = request.Body ?? string.Empty,
            Priority = request.Priority,
            Reporter = request.Reporter,
            Status = RequirementStatus.Converted,
            DedupeHash = ComputeDedupeHash(request.Title, request.Body ?? string.Empty),
            RoutingConfidence = routing.Confidence,
            RoutingReason = routing.Reason,
            RoutedProjectId = project.Id,
            RoutedModuleId = routing.ModuleId,
            CreatedAt = _clock.UtcNow
        };
        _db.Requirements.Add(requirement);

        var task = new WorkTask
        {
            RequirementId = requirement.Id,
            ProjectId = project.Id,
            ModuleId = routing.ModuleId,
            Title = requirement.Title,
            Spec = requirement.Body,
            Acceptance = request.Acceptance ?? string.Empty,
            Status = TaskLifecycleStatus.Queued,
            Priority = request.Priority,
            PolicyJson = JsonUtil.Serialize(_config.Delivery),
            CreatedAt = _clock.UtcNow,
            UpdatedAt = _clock.UtcNow
        };
        _db.Tasks.Add(task);

        var repoQuery = _db.Repos.Where(r => r.ProjectId == project.Id && r.Enabled);
        if (routing.ModuleId.HasValue)
        {
            var module = await _db.Modules.FirstOrDefaultAsync(m => m.Id == routing.ModuleId.Value, cancellationToken)
                ?? throw new InvalidOperationException("Routed module was not found.");
            repoQuery = repoQuery.Where(r => r.Id == module.RepoId);
        }

        var repos = await repoQuery.ToListAsync(cancellationToken);
        if (repos.Count == 0)
        {
            throw new InvalidOperationException($"Project '{project.Key}' has no enabled repositories.");
        }

        var branch = $"autofix/{task.Id:N}-{Slug.From(task.Title)}";
        foreach (var repo in repos)
        {
            _db.TaskRepos.Add(new TaskRepo
            {
                TaskId = task.Id,
                RepoId = repo.Id,
                ModuleId = routing.ModuleId,
                Branch = branch,
                Status = TaskRepoStatus.Pending,
                CreatedAt = _clock.UtcNow
            });
        }

        _notifications.Queue("task.created", null, requirement.Reporter, new
        {
            taskId = task.Id,
            title = task.Title,
            project = project.Key,
            requirementId = requirement.Id
        });

        _notifications.Queue("task.routed", null, requirement.Reporter, new
        {
            taskId = task.Id,
            project = project.Key,
            moduleId = routing.ModuleId,
            confidence = routing.Confidence,
            reason = routing.Reason
        });

        _audit.Add(ActorType.User, requirement.Reporter, "requirement.created", requirement.Id.ToString(), null, new
        {
            requirement.Title,
            requirement.Source,
            project = project.Key,
            routing.Confidence,
            routing.Reason
        });

        _audit.Add(ActorType.System, "router", "task.queued", task.Id.ToString(), null, new
        {
            task.Title,
            repos = repos.Select(r => r.ConfigId).ToArray(),
            branch
        });

        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Created task {TaskId} in project {Project} with {RepoCount} repo(s).", task.Id, project.Key, repos.Count);

        return await GetAsync(task.Id, cancellationToken)
            ?? throw new InvalidOperationException("Task was created but could not be loaded.");
    }

    public async Task<TaskView?> GetAsync(Guid taskId, CancellationToken cancellationToken = default)
    {
        var task = await _db.Tasks
            .AsNoTracking()
            .Include(t => t.Project)
            .Include(t => t.Requirement)
            .Include(t => t.TaskRepos).ThenInclude(r => r.Repo)
            .Include(t => t.Offers)
            .FirstOrDefaultAsync(t => t.Id == taskId, cancellationToken);

        if (task is null)
        {
            return null;
        }

        var module = task.ModuleId.HasValue
            ? await _db.Modules.AsNoTracking().FirstOrDefaultAsync(m => m.Id == task.ModuleId.Value, cancellationToken)
            : null;

        // Keep the detail payload bounded: 20 latest runs and at most 500
        // latest events across those runs. Large histories stay in the DB.
        var runs = await _db.Runs
            .AsNoTracking()
            .Where(r => r.TaskId == taskId)
            .OrderByDescending(r => r.StartedAt ?? r.EndedAt)
            .Take(20)
            .ToListAsync(cancellationToken);

        var runIds = runs.Select(r => r.Id).ToArray();
        var events = runIds.Length == 0
            ? new List<AgentEvent>()
            : await _db.AgentEvents
                .AsNoTracking()
                .Where(e => runIds.Contains(e.RunId))
                .OrderByDescending(e => e.Seq)
                .Take(500)
                .ToListAsync(cancellationToken);
        var verifications = runIds.Length == 0
            ? new List<Verification>()
            : await _db.Verifications
                .AsNoTracking()
                .Where(v => runIds.Contains(v.RunId))
                .ToListAsync(cancellationToken);

        foreach (var run in runs)
        {
            run.Events = events.Where(e => e.RunId == run.Id).OrderBy(e => e.Seq).ToList();
            run.Verifications = verifications.Where(v => v.RunId == run.Id).ToList();
        }

        task.Runs = runs;

        var taskRepoIds = task.TaskRepos.Select(r => r.Id).ToArray();
        // Do not pull the full patch into the task detail payload. Only fetch
        // whether a patch exists; the diff endpoint loads the patch on demand.
        var changeSets = await _db.ChangeSets
            .AsNoTracking()
            .Where(c => taskRepoIds.Contains(c.TaskRepoId))
            .Select(c => new ChangeSet
            {
                Id = c.Id,
                RunId = c.RunId,
                TaskRepoId = c.TaskRepoId,
                CommitSha = c.CommitSha,
                FilesJson = c.FilesJson,
                DiffStat = c.DiffStat,
                DiffText = c.DiffText.Length > 0 ? "1" : string.Empty
            })
            .ToListAsync(cancellationToken);
        var pullRequests = await _db.PullRequests
            .AsNoTracking()
            .Where(p => taskRepoIds.Contains(p.TaskRepoId))
            .ToListAsync(cancellationToken);
        var runnerIds = task.Offers.Select(o => o.RunnerId).Distinct().ToArray();
        var offerRunners = await _db.Runners
            .AsNoTracking()
            .Where(r => runnerIds.Contains(r.Id))
            .ToListAsync(cancellationToken);

        return MapTask(task, module, changeSets, pullRequests, offerRunners);
    }

    public async Task<List<AgentEventView>> GetEventsAsync(
        Guid taskId,
        Guid? runId = null,
        int limit = 100,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 500);
        offset = Math.Max(0, offset);

        var runIds = await _db.Runs
            .AsNoTracking()
            .Where(r => r.TaskId == taskId)
            .Select(r => r.Id)
            .ToListAsync(cancellationToken);
        if (runIds.Count == 0)
        {
            return new List<AgentEventView>();
        }

        var query = _db.AgentEvents
            .AsNoTracking()
            .Where(e => runIds.Contains(e.RunId));
        if (runId.HasValue)
        {
            query = query.Where(e => e.RunId == runId.Value);
        }

        var events = await query
            .OrderByDescending(e => e.CreatedAt)
            .ThenByDescending(e => e.Seq)
            .Skip(offset)
            .Take(limit)
            .ToListAsync(cancellationToken);

        return events
            .OrderBy(e => e.CreatedAt)
            .ThenBy(e => e.Seq)
            .Select(e => new AgentEventView
            {
                RunId = e.RunId,
                Seq = e.Seq,
                Type = e.Type,
                Text = e.PayloadJson,
                CreatedAt = e.CreatedAt
            })
            .ToList();
    }

    public async Task<List<TaskView>> ListAsync(
        string? status = null,
        string? projectKey = null,
        int limit = 100,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 1000);
        offset = Math.Max(0, offset);
        var query = _db.Tasks
            .Include(t => t.Project)
            .Include(t => t.TaskRepos).ThenInclude(r => r.Repo)
            .Include(t => t.Offers)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<TaskLifecycleStatus>(status, true, out var parsed))
        {
            query = query.Where(t => t.Status == parsed);
        }

        if (!string.IsNullOrWhiteSpace(projectKey))
        {
            query = query.Where(t => t.Project != null && t.Project.Key == projectKey);
        }

        var tasks = await query
            .AsSplitQuery()
            .OrderByDescending(t => t.Priority)
            .ThenByDescending(t => t.CreatedAt)
            .Skip(offset)
            .Take(limit)
            .ToListAsync(cancellationToken);

        return tasks.Select(t => MapTask(t, null, Array.Empty<ChangeSet>(), Array.Empty<PullRequest>(), Array.Empty<Runner>())).ToList();
    }

    public async Task TransitionAsync(
        Guid taskId,
        TaskLifecycleStatus to,
        string actor,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var task = await _db.Tasks.FirstOrDefaultAsync(t => t.Id == taskId, cancellationToken)
            ?? throw new InvalidOperationException("Task not found.");

        var from = task.Status;
        TaskLifecycle.EnsureTransition(from, to);
        task.Status = to;
        task.UpdatedAt = _clock.UtcNow;

        _audit.Add(ActorType.System, actor, "task.transition", task.Id.ToString(), new { status = from }, new { status = to, reason });
        _notifications.Queue("task.status", null, task.Title, new { taskId = task.Id, from = from.ToString(), to = to.ToString(), reason });

        await _db.SaveChangesAsync(cancellationToken);
    }

    private static TaskView MapTask(
        WorkTask task,
        Module? module,
        IReadOnlyCollection<ChangeSet> changeSets,
        IReadOnlyCollection<PullRequest> pullRequests,
        IReadOnlyCollection<Runner> offerRunners)
    {
        var view = new TaskView
        {
            Id = task.Id,
            Title = task.Title,
            Spec = task.Spec,
            Acceptance = task.Acceptance,
            Status = task.Status,
            Priority = task.Priority,
            Attempts = task.Attempts,
            NextAttemptAt = task.NextAttemptAt,
            ProjectId = task.ProjectId,
            ProjectKey = task.Project?.Key ?? string.Empty,
            ModuleId = task.ModuleId,
            ModuleName = module?.Name,
            CreatedAt = task.CreatedAt,
            UpdatedAt = task.UpdatedAt,
            Repos = task.TaskRepos.Select(tr =>
            {
                var changeSet = changeSets.FirstOrDefault(c => c.TaskRepoId == tr.Id);
                var pr = pullRequests.FirstOrDefault(p => p.TaskRepoId == tr.Id);
                return new TaskRepoView
                {
                    Id = tr.Id,
                    RepoId = tr.RepoId,
                    RepoName = tr.Repo?.ConfigId ?? tr.Repo?.Role.ToString() ?? string.Empty,
                    RepoRole = tr.Repo?.Role.ToString() ?? string.Empty,
                    Branch = tr.Branch,
                    WorktreePath = tr.WorktreePath,
                    Status = tr.Status,
                    CommitSha = changeSet?.CommitSha,
                    PullRequestUrl = pr?.Url,
                    HasDiff = !string.IsNullOrWhiteSpace(changeSet?.DiffText)
                };
            }).ToList(),
            Offers = task.Offers.Select(o => new OfferView
            {
                Id = o.Id,
                TaskId = o.TaskId,
                TaskTitle = task.Title,
                RunnerId = o.RunnerId,
                RunnerName = offerRunners.FirstOrDefault(r => r.Id == o.RunnerId)?.Name ?? string.Empty,
                UserId = o.UserId,
                Status = o.Status,
                ExpiresAt = o.ExpiresAt,
                CreatedAt = o.CreatedAt,
                AcceptedAt = o.AcceptedAt,
                DeclineReason = o.DeclineReason
            }).ToList(),
            Runs = task.Runs.Select(r => new RunView
            {
                Id = r.Id,
                TaskId = r.TaskId,
                RunnerId = r.RunnerId,
                Status = r.Status,
                StartedAt = r.StartedAt,
                EndedAt = r.EndedAt,
                ExitCode = r.ExitCode,
                Summary = r.Summary,
                SessionId = r.SessionId,
                InputTokens = r.InputTokens,
                OutputTokens = r.OutputTokens,
                Events = r.Events.OrderBy(e => e.Seq).Select(e => new AgentEventView
                {
                    RunId = e.RunId,
                    Seq = e.Seq,
                    Type = e.Type,
                    Text = e.PayloadJson,
                    CreatedAt = e.CreatedAt
                }).ToList(),
                Verifications = r.Verifications.Select(v => new VerificationView
                {
                    Id = v.Id,
                    Kind = v.Kind,
                    Command = v.Command,
                    Status = v.Status,
                    ExitCode = v.ExitCode,
                    LogRef = v.LogRef
                }).ToList()
            }).ToList()
        };

        return view;
    }

    private static string ComputeDedupeHash(string title, string body)
    {
        var normalized = (title.Trim().ToLowerInvariant() + "\n" + (body ?? string.Empty).Trim().ToLowerInvariant());
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(bytes);
    }
}
