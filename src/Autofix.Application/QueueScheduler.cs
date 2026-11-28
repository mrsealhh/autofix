using Autofix.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Autofix.Application;

/// <summary>
/// Keeps the queue moving without a human: declined/expired offers and finished
/// failure backoff are re-offered to an available runner. Backoff tasks are only
/// picked once <see cref="WorkTask.NextAttemptAt"/> is due.
/// </summary>
public sealed class QueueScheduler
{
    private readonly IAutofixDbContext _db;
    private readonly OfferService _offers;
    private readonly IClock _clock;
    private readonly ILogger<QueueScheduler> _logger;

    public QueueScheduler(
        IAutofixDbContext db,
        OfferService offers,
        IClock clock,
        ILogger<QueueScheduler> logger)
    {
        _db = db;
        _offers = offers;
        _clock = clock;
        _logger = logger;
    }

    public async Task<int> RunOnceAsync(int limit = 20, CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;

        // Queued covers both fresh declines/expiries (NextAttemptAt null) and
        // failure backoff that has reached its due time.
        var queued = await _db.Tasks
            .Where(t => t.Status == TaskLifecycleStatus.Queued &&
                        (t.NextAttemptAt == null || t.NextAttemptAt <= now))
            .OrderByDescending(t => t.Priority)
            .ThenBy(t => t.NextAttemptAt ?? t.UpdatedAt)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(cancellationToken);

        var offered = 0;
        foreach (var task in queued)
        {
            var hasOffer = await _db.JobOffers.AnyAsync(
                o => o.TaskId == task.Id && o.Status == JobOfferStatus.Offered,
                cancellationToken);
            if (hasOffer)
            {
                continue;
            }

            var hasActiveRun = await _db.Runs.AnyAsync(
                r => r.TaskId == task.Id &&
                     (r.Status == RunStatus.Pending || r.Status == RunStatus.Running),
                cancellationToken);
            if (hasActiveRun)
            {
                continue;
            }

            var runnerId = await PickRunnerAsync(task.Id, cancellationToken);
            if (runnerId == Guid.Empty)
            {
                _logger.LogDebug("Queued task {TaskId} waits for an online runner.", task.Id);
                continue;
            }

            try
            {
                await _offers.CreateOfferAsync(task.Id, new CreateOfferRequest
                {
                    RunnerId = runnerId
                }, "queue-scheduler", cancellationToken);
                task.NextAttemptAt = null;
                await _db.SaveChangesAsync(cancellationToken);
                offered++;
                _logger.LogInformation(
                    "Queue scheduler offered task {TaskId} to runner {RunnerId}.",
                    task.Id,
                    runnerId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (InvalidOperationException ex)
            {
                // Another writer won the race (offer created or task moved on).
                _logger.LogDebug(ex, "Queue scheduler skipped task {TaskId}.", task.Id);
            }
            catch (Exception ex)
            {
                task.NextAttemptAt = now.AddMinutes(1);
                await _db.SaveChangesAsync(cancellationToken);
                _logger.LogWarning(ex, "Queue scheduler failed for task {TaskId}; retrying in 1 minute.", task.Id);
            }
        }

        return offered;
    }

    private async Task<Guid> PickRunnerAsync(Guid taskId, CancellationToken cancellationToken)
    {
        // Prefer the runner that last worked on the task, then any online runner.
        var affinity = await _db.Runs
            .Where(r => r.TaskId == taskId && r.Kind == RunKind.Work)
            .OrderByDescending(r => r.StartedAt ?? r.EndedAt)
            .Select(r => r.RunnerId)
            .FirstOrDefaultAsync(cancellationToken);
        if (affinity != Guid.Empty)
        {
            var online = await _db.Runners.AnyAsync(
                r => r.Id == affinity && r.Status == RunnerStatus.Online && !r.Paused,
                cancellationToken);
            if (online)
            {
                return affinity;
            }
        }

        return await _db.Runners
            .Where(r => r.Status == RunnerStatus.Online && !r.Paused)
            .OrderByDescending(r => r.AutoAccept)
            .ThenBy(r => r.LastHeartbeatAt ?? r.RegisteredAt)
            .Select(r => r.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
