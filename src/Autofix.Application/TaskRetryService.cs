using Autofix.Domain;
using Microsoft.Extensions.Logging;

namespace Autofix.Application;

public sealed class TaskRetryService
{
    private readonly IAutofixDbContext _db;
    private readonly AutofixConfig _config;
    private readonly NotificationService _notifications;
    private readonly AuditService _audit;
    private readonly IClock _clock;
    private readonly ILogger<TaskRetryService> _logger;

    public TaskRetryService(
        IAutofixDbContext db,
        AutofixConfig config,
        NotificationService notifications,
        AuditService audit,
        IClock clock,
        ILogger<TaskRetryService> logger)
    {
        _db = db;
        _config = config;
        _notifications = notifications;
        _audit = audit;
        _clock = clock;
        _logger = logger;
    }

    public async Task<bool> TryRetryAsync(
        WorkTask task,
        Guid runnerId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var maxAttempts = Math.Max(1, _config.Agents.MaxAttempts);
        if (task.Attempts >= maxAttempts - 1)
        {
            return false;
        }

        task.Attempts++;
        TaskLifecycle.EnsureTransition(task.Status, TaskLifecycleStatus.Queued);
        task.Status = TaskLifecycleStatus.Queued;
        task.UpdatedAt = _clock.UtcNow;

        // Exponential backoff: 30s, 60s, 120s ... capped by config.
        var exponent = Math.Min(task.Attempts - 1, 6);
        var seconds = _config.Agents.RetryBaseDelaySeconds * Math.Pow(2, exponent);
        seconds = Math.Min(seconds, Math.Max(1, _config.Agents.RetryMaxDelaySeconds));
        task.NextAttemptAt = _clock.UtcNow.AddSeconds(seconds);

        _notifications.Queue("task.retry_scheduled", null, task.Title, new
        {
            taskId = task.Id,
            attempt = task.Attempts,
            maxAttempts,
            nextAttemptAt = task.NextAttemptAt,
            reason
        });
        _audit.Add(ActorType.System, "retry", "task.retry_scheduled", task.Id.ToString(), null, new
        {
            attempt = task.Attempts,
            maxAttempts,
            nextAttemptAt = task.NextAttemptAt,
            reason
        });

        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation(
            "Task {TaskId} scheduled retry {Attempt}/{Max} at {NextAttemptAt}.",
            task.Id,
            task.Attempts,
            maxAttempts,
            task.NextAttemptAt);

        // The retry scheduler creates the actual JobOffer when the backoff
        // expires, so the offer does not race ahead of the runner.
        _ = runnerId;
        return true;
    }
}
