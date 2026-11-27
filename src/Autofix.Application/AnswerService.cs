using Autofix.Domain;
using Microsoft.EntityFrameworkCore;

namespace Autofix.Application;

public sealed class AnswerService
{
    private readonly IAutofixDbContext _db;
    private readonly OfferService _offers;
    private readonly AuditService _audit;
    private readonly IClock _clock;

    public AnswerService(
        IAutofixDbContext db,
        OfferService offers,
        AuditService audit,
        IClock clock)
    {
        _db = db;
        _offers = offers;
        _audit = audit;
        _clock = clock;
    }

    public async Task<OfferView> AnswerAsync(
        Guid taskId,
        AnswerRequest request,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Answer))
        {
            throw new ArgumentException("Answer is required.", nameof(request));
        }

        var task = await _db.Tasks.FirstOrDefaultAsync(t => t.Id == taskId, cancellationToken)
            ?? throw new InvalidOperationException("Task not found.");

        if (task.Status != TaskLifecycleStatus.NeedsInput)
        {
            throw new InvalidOperationException($"Task is not waiting for input; current status is {task.Status}.");
        }

        task.Spec = task.Spec + "\n\n## Human answer\n\n" + request.Answer.Trim();
        TaskLifecycle.EnsureTransition(task.Status, TaskLifecycleStatus.Queued);
        task.Status = TaskLifecycleStatus.Queued;
        task.UpdatedAt = _clock.UtcNow;

        var lastRun = await _db.Runs
            .Where(r => r.TaskId == task.Id)
            .OrderByDescending(r => r.StartedAt ?? r.EndedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var runnerId = lastRun?.RunnerId;
        if (!runnerId.HasValue)
        {
            var online = await _db.Runners
                .Where(r => !r.Paused && r.Status == RunnerStatus.Online)
                .OrderByDescending(r => r.AutoAccept)
                .FirstOrDefaultAsync(cancellationToken);
            runnerId = online?.Id;
        }

        if (!runnerId.HasValue)
        {
            throw new InvalidOperationException("No runner is available to continue this task.");
        }

        _audit.Add(ActorType.User, actor, "task.answered", task.Id.ToString(), null, new
        {
            answer = request.Answer,
            runnerId
        });

        await _db.SaveChangesAsync(cancellationToken);
        return await _offers.CreateOfferAsync(task.Id, new CreateOfferRequest
        {
            RunnerId = runnerId.Value,
            UserId = request.UserId
        }, actor, cancellationToken);
    }
}
