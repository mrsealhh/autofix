using Autofix.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Autofix.Application;

public sealed class AuditService
{
    private readonly IAutofixDbContext _db;
    private readonly IClock _clock;

    public AuditService(IAutofixDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public void Add(
        ActorType actorType,
        string actor,
        string action,
        string subject,
        object? before = null,
        object? after = null)
    {
        _db.AuditEvents.Add(new AuditEvent
        {
            ActorType = actorType,
            Actor = actor,
            Action = action,
            Subject = subject,
            BeforeJson = before is null ? "{}" : JsonUtil.Serialize(before),
            AfterJson = after is null ? "{}" : JsonUtil.Serialize(after),
            CreatedAt = _clock.UtcNow
        });
    }
}

public sealed class NotificationService
{
    private readonly IAutofixDbContext _db;
    private readonly IClock _clock;
    private readonly INotificationSender _sender;
    private readonly ILogger<NotificationService> _logger;

    public NotificationService(
        IAutofixDbContext db,
        IClock clock,
        INotificationSender sender,
        ILogger<NotificationService> logger)
    {
        _db = db;
        _clock = clock;
        _sender = sender;
        _logger = logger;
    }

    public Notification Queue(
        string eventName,
        Guid? targetUserId,
        string targetName,
        object payload,
        NotificationChannel channel = NotificationChannel.InApp)
    {
        var notification = new Notification
        {
            Event = eventName,
            TargetUserId = targetUserId,
            TargetName = targetName,
            Channel = channel,
            PayloadJson = JsonUtil.Serialize(payload),
            Status = NotificationStatus.Pending,
            CreatedAt = _clock.UtcNow
        };
        _db.Notifications.Add(notification);
        return notification;
    }

    public async Task<List<NotificationView>> ListAsync(Guid? userId, int limit = 100, CancellationToken cancellationToken = default)
    {
        var query = _db.Notifications.AsQueryable();
        if (userId.HasValue)
        {
            query = query.Where(n => n.TargetUserId == null || n.TargetUserId == userId);
        }

        var items = await query
            .OrderByDescending(n => n.CreatedAt)
            .Take(limit)
            .ToListAsync(cancellationToken);

        return items.Select(n => new NotificationView
        {
            Id = n.Id,
            Event = n.Event,
            TargetUserId = n.TargetUserId,
            TargetName = n.TargetName,
            Channel = n.Channel,
            Status = n.Status,
            PayloadJson = n.PayloadJson,
            CreatedAt = n.CreatedAt
        }).ToList();
    }

    public async Task<int> DispatchPendingAsync(int limit = 50, CancellationToken cancellationToken = default)
    {
        var pending = await _db.Notifications
            .Where(n => n.Status == NotificationStatus.Pending)
            .OrderBy(n => n.CreatedAt)
            .Take(limit)
            .ToListAsync(cancellationToken);

        var sent = 0;
        foreach (var notification in pending)
        {
            try
            {
                await _sender.SendAsync(notification, cancellationToken);
                notification.Status = NotificationStatus.Sent;
                notification.SentAt = _clock.UtcNow;
                sent++;
            }
            catch (Exception ex)
            {
                notification.Status = NotificationStatus.Failed;
                _logger.LogWarning(ex, "Failed to dispatch notification {NotificationId} ({Event}).", notification.Id, notification.Event);
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        return sent;
    }
}
