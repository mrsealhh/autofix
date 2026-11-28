using Autofix.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Autofix.Application;

public sealed class ScmWebhookService
{
    private readonly IAutofixDbContext _db;
    private readonly NotificationService _notifications;
    private readonly AuditService _audit;
    private readonly IClock _clock;
    private readonly ILogger<ScmWebhookService> _logger;

    public ScmWebhookService(
        IAutofixDbContext db,
        NotificationService notifications,
        AuditService audit,
        IClock clock,
        ILogger<ScmWebhookService> logger)
    {
        _db = db;
        _notifications = notifications;
        _audit = audit;
        _clock = clock;
        _logger = logger;
    }

    public async Task<bool> HandleReviewAsync(
        string provider,
        int number,
        string? state,
        CancellationToken cancellationToken = default)
    {
        var normalizedProvider = provider.Trim().ToLowerInvariant();
        var pullRequest = await _db.PullRequests
            .FirstOrDefaultAsync(p => p.Provider == normalizedProvider && p.Number == number, cancellationToken);
        if (pullRequest is null)
        {
            _logger.LogInformation("Webhook for unknown {Provider} review #{Number}.", normalizedProvider, number);
            return false;
        }

        pullRequest.State = state ?? pullRequest.State;
        if (string.Equals(state, "merged", StringComparison.OrdinalIgnoreCase))
        {
            var taskRepo = await _db.TaskRepos.FirstOrDefaultAsync(tr => tr.Id == pullRequest.TaskRepoId, cancellationToken);
            if (taskRepo is not null)
            {
                taskRepo.Status = TaskRepoStatus.Merged;
                var task = await _db.Tasks
                    .Include(t => t.TaskRepos)
                    .FirstOrDefaultAsync(t => t.Id == taskRepo.TaskId, cancellationToken);
                if (task is not null && task.TaskRepos.All(tr => tr.Status == TaskRepoStatus.Merged))
                {
                    if (TaskLifecycle.CanTransition(task.Status, TaskLifecycleStatus.Merged))
                    {
                        task.Status = TaskLifecycleStatus.Merged;
                        task.UpdatedAt = _clock.UtcNow;
                    }

                    _notifications.Queue("task.merged", null, task.Title, new
                    {
                        taskId = task.Id,
                        source = normalizedProvider + "-webhook",
                        review = number
                    });
                }

                _audit.Add(ActorType.System, normalizedProvider + "-webhook", "review.merged", pullRequest.Id.ToString(), null, new
                {
                    number,
                    taskRepoId = taskRepo.Id,
                    taskId = taskRepo.TaskId
                });
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
