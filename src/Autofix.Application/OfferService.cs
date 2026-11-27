using Autofix.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Autofix.Application;

public sealed class OfferService
{
    private readonly IAutofixDbContext _db;
    private readonly AutofixConfig _config;
    private readonly NotificationService _notifications;
    private readonly AuditService _audit;
    private readonly IClock _clock;
    private readonly IBackgroundTaskQueue _queue;
    private readonly Microsoft.Extensions.Logging.ILogger<OfferService> _logger;

    public OfferService(
        IAutofixDbContext db,
        AutofixConfig config,
        NotificationService notifications,
        AuditService audit,
        IClock clock,
        IBackgroundTaskQueue queue,
        Microsoft.Extensions.Logging.ILogger<OfferService> logger)
    {
        _db = db;
        _config = config;
        _notifications = notifications;
        _audit = audit;
        _clock = clock;
        _queue = queue;
        _logger = logger;
    }

    public async Task<OfferView> CreateOfferAsync(
        Guid taskId,
        CreateOfferRequest request,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var task = await _db.Tasks.FirstOrDefaultAsync(t => t.Id == taskId, cancellationToken)
            ?? throw new InvalidOperationException("Task not found.");
        if (task.Status != TaskLifecycleStatus.Queued)
        {
            throw new InvalidOperationException($"Task must be Queued to offer; current status is {task.Status}.");
        }

        var runner = await _db.Runners.FirstOrDefaultAsync(r => r.Id == request.RunnerId, cancellationToken)
            ?? throw new InvalidOperationException("Runner not found.");
        if (runner.Paused)
        {
            throw new InvalidOperationException($"Runner '{runner.Name}' is paused.");
        }

        if (runner.Kind == RunnerKind.Personal &&
            runner.OwnerUserId.HasValue &&
            request.UserId.HasValue &&
            runner.OwnerUserId.Value != request.UserId.Value)
        {
            throw new InvalidOperationException("Personal runners can only accept offers for their owner.");
        }

        var activeOffer = await _db.JobOffers.AnyAsync(
            o => o.TaskId == taskId && o.Status == JobOfferStatus.Offered,
            cancellationToken);
        if (activeOffer)
        {
            throw new InvalidOperationException("Task already has an active offer.");
        }

        var ttl = request.TtlMinutes ?? _config.Execution.OfferTtlMinutes;
        var offer = new JobOffer
        {
            TaskId = task.Id,
            RunnerId = runner.Id,
            UserId = request.UserId ?? runner.OwnerUserId,
            Status = JobOfferStatus.Offered,
            ExpiresAt = _clock.UtcNow.AddMinutes(Math.Max(1, ttl)),
            CreatedAt = _clock.UtcNow
        };
        _db.JobOffers.Add(offer);

        var from = task.Status;
        TaskLifecycle.EnsureTransition(from, TaskLifecycleStatus.Offered);
        task.Status = TaskLifecycleStatus.Offered;
        task.UpdatedAt = _clock.UtcNow;

        _notifications.Queue("job.offered", offer.UserId, string.IsNullOrWhiteSpace(runner.OwnerName) ? runner.Name : runner.OwnerName, new
        {
            taskId = task.Id,
            offerId = offer.Id,
            title = task.Title,
            runner = runner.Name,
            expiresAt = offer.ExpiresAt
        });

        _audit.Add(ActorType.User, actor, "offer.created", offer.Id.ToString(), new { status = from }, new
        {
            taskId = task.Id,
            runnerId = runner.Id,
            runner = runner.Name,
            expiresAt = offer.ExpiresAt
        });

        await _db.SaveChangesAsync(cancellationToken);
        return new OfferView
        {
            Id = offer.Id,
            TaskId = task.Id,
            TaskTitle = task.Title,
            RunnerId = runner.Id,
            RunnerName = runner.Name,
            UserId = offer.UserId,
            Status = offer.Status,
            ExpiresAt = offer.ExpiresAt,
            CreatedAt = offer.CreatedAt
        };
    }

    public async Task<RunView> AcceptAsync(
        Guid offerId,
        Guid? userId,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var offer = await _db.JobOffers
            .Include(o => o.Task)
            .FirstOrDefaultAsync(o => o.Id == offerId, cancellationToken)
            ?? throw new InvalidOperationException("Offer not found.");

        if (offer.Status != JobOfferStatus.Offered)
        {
            throw new InvalidOperationException($"Offer is not open; current status is {offer.Status}.");
        }

        if (offer.ExpiresAt <= _clock.UtcNow)
        {
            offer.Status = JobOfferStatus.Expired;
            if (offer.Task is not null && offer.Task.Status == TaskLifecycleStatus.Offered)
            {
                offer.Task.Status = TaskLifecycleStatus.Queued;
                offer.Task.UpdatedAt = _clock.UtcNow;
            }

            await _db.SaveChangesAsync(cancellationToken);
            throw new InvalidOperationException("Offer expired.");
        }

        if (offer.UserId.HasValue && userId.HasValue && offer.UserId.Value != userId.Value)
        {
            throw new InvalidOperationException("This offer belongs to another user.");
        }

        JobOfferLifecycle.EnsureTransition(offer.Status, JobOfferStatus.Accepted);
        offer.Status = JobOfferStatus.Accepted;
        offer.AcceptedAt = _clock.UtcNow;

        var task = offer.Task ?? throw new InvalidOperationException("Offer has no task.");
        TaskLifecycle.EnsureTransition(task.Status, TaskLifecycleStatus.Accepted);
        task.Status = TaskLifecycleStatus.Accepted;
        task.UpdatedAt = _clock.UtcNow;

        var runner = await _db.Runners.FirstOrDefaultAsync(r => r.Id == offer.RunnerId, cancellationToken)
            ?? throw new InvalidOperationException("Runner not found.");

        var run = new Run
        {
            TaskId = task.Id,
            RunnerId = runner.Id,
            OfferId = offer.Id,
            Status = RunStatus.Pending,
            AffinityRunnerId = runner.Id
        };
        _db.Runs.Add(run);

        _notifications.Queue("job.accepted", userId ?? offer.UserId, string.IsNullOrWhiteSpace(runner.OwnerName) ? runner.Name : runner.OwnerName, new
        {
            taskId = task.Id,
            offerId = offer.Id,
            runId = run.Id,
            title = task.Title
        });

        _audit.Add(ActorType.User, actor, "offer.accepted", offer.Id.ToString(), new { status = JobOfferStatus.Offered }, new
        {
            taskId = task.Id,
            runnerId = runner.Id,
            runId = run.Id
        });

        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Offer {OfferId} accepted by {Actor}; run {RunId} created.", offer.Id, actor, run.Id);

        if (string.Equals(_config.Server.ExecutionMode, "local", StringComparison.OrdinalIgnoreCase))
        {
            await _queue.EnqueueAsync(async (services, token) =>
            {
                var execution = services.GetRequiredService<TaskExecutionService>();
                await execution.ExecuteRunAsync(run.Id, token);
            }, cancellationToken);
        }

        return new RunView
        {
            Id = run.Id,
            TaskId = task.Id,
            RunnerId = runner.Id,
            Status = run.Status
        };
    }

    public async Task<OfferView> DeclineAsync(
        Guid offerId,
        string reason,
        Guid? userId,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var offer = await _db.JobOffers
            .Include(o => o.Task)
            .FirstOrDefaultAsync(o => o.Id == offerId, cancellationToken)
            ?? throw new InvalidOperationException("Offer not found.");

        if (offer.Status != JobOfferStatus.Offered)
        {
            throw new InvalidOperationException($"Offer is not open; current status is {offer.Status}.");
        }

        if (offer.UserId.HasValue && userId.HasValue && offer.UserId.Value != userId.Value)
        {
            throw new InvalidOperationException("This offer belongs to another user.");
        }

        JobOfferLifecycle.EnsureTransition(offer.Status, JobOfferStatus.Declined);
        offer.Status = JobOfferStatus.Declined;
        offer.DeclineReason = reason;

        if (offer.Task is not null && offer.Task.Status == TaskLifecycleStatus.Offered)
        {
            offer.Task.Status = TaskLifecycleStatus.Queued;
            offer.Task.UpdatedAt = _clock.UtcNow;
        }

        _notifications.Queue("job.declined", offer.UserId, offer.Task?.Title ?? string.Empty, new
        {
            taskId = offer.TaskId,
            offerId = offer.Id,
            reason
        });

        _audit.Add(ActorType.User, actor, "offer.declined", offer.Id.ToString(), new { status = JobOfferStatus.Offered }, new
        {
            reason
        });

        await _db.SaveChangesAsync(cancellationToken);
        return new OfferView
        {
            Id = offer.Id,
            TaskId = offer.TaskId,
            TaskTitle = offer.Task?.Title ?? string.Empty,
            RunnerId = offer.RunnerId,
            UserId = offer.UserId,
            Status = offer.Status,
            ExpiresAt = offer.ExpiresAt,
            CreatedAt = offer.CreatedAt,
            AcceptedAt = offer.AcceptedAt,
            DeclineReason = offer.DeclineReason
        };
    }

    public async Task<List<OfferView>> ListAsync(
        Guid? userId = null,
        JobOfferStatus? status = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        var query = _db.JobOffers
            .Include(o => o.Task)
            .AsQueryable();

        if (userId.HasValue)
        {
            query = query.Where(o => o.UserId == null || o.UserId == userId);
        }

        if (status.HasValue)
        {
            query = query.Where(o => o.Status == status);
        }

        var offers = await query
            .OrderByDescending(o => o.CreatedAt)
            .Take(limit)
            .ToListAsync(cancellationToken);

        var runnerIds = offers.Select(o => o.RunnerId).Distinct().ToArray();
        var runners = await _db.Runners.Where(r => runnerIds.Contains(r.Id)).ToListAsync(cancellationToken);

        return offers.Select(o => new OfferView
        {
            Id = o.Id,
            TaskId = o.TaskId,
            TaskTitle = o.Task?.Title ?? string.Empty,
            RunnerId = o.RunnerId,
            RunnerName = runners.FirstOrDefault(r => r.Id == o.RunnerId)?.Name ?? string.Empty,
            UserId = o.UserId,
            Status = o.Status,
            ExpiresAt = o.ExpiresAt,
            CreatedAt = o.CreatedAt,
            AcceptedAt = o.AcceptedAt,
            DeclineReason = o.DeclineReason
        }).ToList();
    }

    public async Task<int> ExpireDueAsync(CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var offers = await _db.JobOffers
            .Include(o => o.Task)
            .Where(o => o.Status == JobOfferStatus.Offered && o.ExpiresAt <= now)
            .ToListAsync(cancellationToken);

        foreach (var offer in offers)
        {
            offer.Status = JobOfferStatus.Expired;
            if (offer.Task is not null && offer.Task.Status == TaskLifecycleStatus.Offered)
            {
                offer.Task.Status = TaskLifecycleStatus.Queued;
                offer.Task.UpdatedAt = now;
            }

            _notifications.Queue("job.expired", offer.UserId, offer.Task?.Title ?? string.Empty, new
            {
                taskId = offer.TaskId,
                offerId = offer.Id
            });

            _audit.Add(ActorType.System, "offer-expiry", "offer.expired", offer.Id.ToString(), new { status = JobOfferStatus.Offered }, new { status = JobOfferStatus.Expired });
        }

        if (offers.Count > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }

        return offers.Count;
    }
}
