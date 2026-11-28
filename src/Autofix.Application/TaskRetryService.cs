using Autofix.Domain;
using Microsoft.Extensions.Logging;

namespace Autofix.Application;

public sealed class TaskRetryService
{
    private readonly IAutofixDbContext _db;
    private readonly AutofixConfig _config;
    private readonly OfferService _offers;
    private readonly NotificationService _notifications;
    private readonly AuditService _audit;
    private readonly IClock _clock;
    private readonly ILogger<TaskRetryService> _logger;

    public TaskRetryService(
        IAutofixDbContext db,
        AutofixConfig config,
        OfferService offers,
        NotificationService notifications,
        AuditService audit,
        IClock clock,
        ILogger<TaskRetryService> logger)
    {
        _db = db;
        _config = config;
        _offers = offers;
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

        _notifications.Queue("task.retry", null, task.Title, new
        {
            taskId = task.Id,
            attempt = task.Attempts,
            maxAttempts,
            reason
        });
        _audit.Add(ActorType.System, "retry", "task.retry", task.Id.ToString(), null, new
        {
            attempt = task.Attempts,
            maxAttempts,
            reason
        });

        await _db.SaveChangesAsync(cancellationToken);

        try
        {
            await _offers.CreateOfferAsync(task.Id, new CreateOfferRequest
            {
                RunnerId = runnerId,
                TtlMinutes = _config.Execution.OfferTtlMinutes
            }, "retry", cancellationToken);
            _logger.LogInformation("Task {TaskId} scheduled retry attempt {Attempt}/{Max}.", task.Id, task.Attempts, maxAttempts);
            return true;
        }
        catch (Exception ex)
        {
            task.Status = TaskLifecycleStatus.Failed;
            task.UpdatedAt = _clock.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);
            _logger.LogWarning(ex, "Task {TaskId} retry offer failed.", task.Id);
            return false;
        }
    }
}
