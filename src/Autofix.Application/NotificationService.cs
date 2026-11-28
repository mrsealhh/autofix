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

    public async Task<int> DispatchPendingAsync(int limit = 200, CancellationToken cancellationToken = default)
    {
        var pending = await _db.Notifications
            .Where(n => n.Status == NotificationStatus.Pending)
            .OrderBy(n => n.CreatedAt)
            .Take(limit)
            .ToListAsync(cancellationToken);

        var sent = 0;
        foreach (var group in pending.GroupBy(n => new
                 {
                     n.Event,
                     n.TargetUserId,
                     n.Channel,
                     TaskKey = ExtractTaskKey(n.PayloadJson)
                 }))
        {
            try
            {
                if (group.Count() == 1)
                {
                    var notification = group.First();
                    await _sender.SendAsync(notification, cancellationToken);
                }
                else
                {
                    var latest = group.OrderByDescending(n => n.CreatedAt).First();
                    var aggregate = new Notification
                    {
                        Event = latest.Event,
                        TargetUserId = latest.TargetUserId,
                        TargetName = latest.TargetName,
                        Channel = latest.Channel,
                        PayloadJson = JsonUtil.Serialize(new
                        {
                            aggregate = true,
                            count = group.Count(),
                            items = group.Select(n => n.PayloadJson).ToArray()
                        }),
                        CreatedAt = _clock.UtcNow
                    };
                    await _sender.SendAsync(aggregate, cancellationToken);
                }

                foreach (var notification in group)
                {
                    notification.Status = NotificationStatus.Sent;
                    notification.SentAt = _clock.UtcNow;
                }

                sent += group.Count();
            }
            catch (Exception ex)
            {
                foreach (var notification in group)
                {
                    notification.Status = NotificationStatus.Failed;
                }

                _logger.LogWarning(ex, "Failed to dispatch notification group {Event}.", group.Key.Event);
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        return sent;
    }

    private static string ExtractTaskKey(string payloadJson)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(payloadJson);
            var root = document.RootElement;
            if (root.TryGetProperty("taskId", out var taskId) &&
                taskId.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                return taskId.GetString() ?? string.Empty;
            }

            if (root.TryGetProperty("taskIds", out var taskIds) &&
                taskIds.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                return taskIds.GetRawText();
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // Fall back to grouping without a task key.
        }

        return string.Empty;
    }
}
