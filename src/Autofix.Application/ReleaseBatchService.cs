using Autofix.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Autofix.Application;

public sealed class ReleaseBatchService
{
    private readonly IAutofixDbContext _db;
    private readonly ReleaseService _releases;
    private readonly NotificationService _notifications;
    private readonly AuditService _audit;
    private readonly IClock _clock;
    private readonly ILogger<ReleaseBatchService> _logger;

    public ReleaseBatchService(
        IAutofixDbContext db,
        ReleaseService releases,
        NotificationService notifications,
        AuditService audit,
        IClock clock,
        ILogger<ReleaseBatchService> logger)
    {
        _db = db;
        _releases = releases;
        _notifications = notifications;
        _audit = audit;
        _clock = clock;
        _logger = logger;
    }

    public async Task<ScheduledReleaseView> EnqueueAsync(
        Guid taskId,
        string env,
        string platform,
        string skillId,
        TimeSpan window,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var task = await _db.Tasks.FirstOrDefaultAsync(t => t.Id == taskId, cancellationToken)
            ?? throw new InvalidOperationException("Task not found.");

        var scheduled = await _db.ScheduledReleases
            .Where(s => s.ProjectId == task.ProjectId &&
                        s.Env == env &&
                        s.Status == ScheduledReleaseStatus.Pending)
            .OrderBy(s => s.DueAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (scheduled is null)
        {
            scheduled = new ScheduledRelease
            {
                ProjectId = task.ProjectId,
                Env = env,
                Platform = platform,
                SkillId = skillId,
                TaskIdsJson = JsonUtil.Serialize(new[] { taskId }),
                DueAt = _clock.UtcNow.Add(window),
                Status = ScheduledReleaseStatus.Pending,
                CreatedAt = _clock.UtcNow
            };
            _db.ScheduledReleases.Add(scheduled);
        }
        else
        {
            var ids = JsonUtil.Deserialize<List<Guid>>(scheduled.TaskIdsJson) ?? new List<Guid>();
            if (!ids.Contains(taskId))
            {
                ids.Add(taskId);
                scheduled.TaskIdsJson = JsonUtil.Serialize(ids);
            }
        }

        _notifications.Queue("publish.batch_queued", null, task.Title, new
        {
            taskId,
            batchId = scheduled.Id,
            env,
            platform,
            dueAt = scheduled.DueAt
        });
        _audit.Add(ActorType.User, actor, "publish.batch_queued", scheduled.Id.ToString(), null, new
        {
            taskId,
            env,
            dueAt = scheduled.DueAt
        });

        await _db.SaveChangesAsync(cancellationToken);
        return ToView(scheduled);
    }

    public async Task<int> ProcessDueAsync(CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var due = await _db.ScheduledReleases
            .Where(s => s.Status == ScheduledReleaseStatus.Pending && s.DueAt <= now)
            .OrderBy(s => s.DueAt)
            .Take(10)
            .ToListAsync(cancellationToken);

        var processed = 0;
        foreach (var scheduled in due)
        {
            var ids = JsonUtil.Deserialize<List<Guid>>(scheduled.TaskIdsJson) ?? new List<Guid>();
            if (ids.Count == 0)
            {
                scheduled.Status = ScheduledReleaseStatus.Cancelled;
                await _db.SaveChangesAsync(cancellationToken);
                continue;
            }

            scheduled.Status = ScheduledReleaseStatus.Preparing;
            await _db.SaveChangesAsync(cancellationToken);

            try
            {
                var order = await _releases.PrepareBatchAsync(ids, new PrepareReleaseRequest
                {
                    Env = scheduled.Env,
                    Platform = scheduled.Platform,
                    SkillId = scheduled.SkillId
                }, "batch-scheduler", cancellationToken);

                scheduled.Status = ScheduledReleaseStatus.Prepared;
                scheduled.LastError = null;
                _notifications.Queue("publish.batch_ready", null, order.SkillId, new
                {
                    batchId = scheduled.Id,
                    orderId = order.OrderId,
                    taskIds = ids
                });
                _audit.Add(ActorType.System, "batch-scheduler", "publish.batch_ready", scheduled.Id.ToString(), null, new
                {
                    orderId = order.OrderId,
                    taskIds = ids
                });
                processed++;
            }
            catch (Exception ex)
            {
                scheduled.Status = ScheduledReleaseStatus.Failed;
                scheduled.LastError = ex.Message;
                _notifications.Queue("publish.batch_failed", null, scheduled.SkillId, new
                {
                    batchId = scheduled.Id,
                    error = ex.Message
                });
                _logger.LogWarning(ex, "Scheduled release {BatchId} failed.", scheduled.Id);
            }

            await _db.SaveChangesAsync(cancellationToken);
        }

        return processed;
    }

    public async Task<List<ScheduledReleaseView>> ListAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        var items = await _db.ScheduledReleases
            .OrderByDescending(s => s.DueAt)
            .Take(limit)
            .ToListAsync(cancellationToken);
        return items.Select(ToView).ToList();
    }

    private static ScheduledReleaseView ToView(ScheduledRelease scheduled)
    {
        return new ScheduledReleaseView
        {
            Id = scheduled.Id,
            ProjectId = scheduled.ProjectId,
            Env = scheduled.Env,
            Platform = scheduled.Platform,
            SkillId = scheduled.SkillId,
            TaskIds = JsonUtil.Deserialize<List<Guid>>(scheduled.TaskIdsJson) ?? new List<Guid>(),
            DueAt = scheduled.DueAt,
            Status = scheduled.Status,
            LastError = scheduled.LastError,
            CreatedAt = scheduled.CreatedAt
        };
    }
}

public sealed class ScheduledReleaseView
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public string Env { get; set; } = "test";
    public string Platform { get; set; } = "windows";
    public string SkillId { get; set; } = string.Empty;
    public List<Guid> TaskIds { get; set; } = new();
    public DateTimeOffset DueAt { get; set; }
    public ScheduledReleaseStatus Status { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
