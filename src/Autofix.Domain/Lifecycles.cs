namespace Autofix.Domain;

public static class TaskLifecycle
{
    private static readonly IReadOnlyDictionary<TaskLifecycleStatus, TaskLifecycleStatus[]> Allowed =
        new Dictionary<TaskLifecycleStatus, TaskLifecycleStatus[]>
        {
            [TaskLifecycleStatus.New] = new[] { TaskLifecycleStatus.Triaged, TaskLifecycleStatus.Cancelled },
            [TaskLifecycleStatus.Triaged] = new[] { TaskLifecycleStatus.Planned, TaskLifecycleStatus.Queued, TaskLifecycleStatus.Blocked, TaskLifecycleStatus.Cancelled },
            [TaskLifecycleStatus.Planned] = new[] { TaskLifecycleStatus.Queued, TaskLifecycleStatus.Blocked, TaskLifecycleStatus.Cancelled },
            [TaskLifecycleStatus.Queued] = new[] { TaskLifecycleStatus.Offered, TaskLifecycleStatus.Blocked, TaskLifecycleStatus.Cancelled },
            [TaskLifecycleStatus.Offered] = new[] { TaskLifecycleStatus.Accepted, TaskLifecycleStatus.Queued, TaskLifecycleStatus.Blocked, TaskLifecycleStatus.Cancelled },
            [TaskLifecycleStatus.Accepted] = new[] { TaskLifecycleStatus.Running, TaskLifecycleStatus.Failed, TaskLifecycleStatus.Cancelled },
            [TaskLifecycleStatus.Running] = new[] { TaskLifecycleStatus.Verifying, TaskLifecycleStatus.NeedsInput, TaskLifecycleStatus.Queued, TaskLifecycleStatus.Failed, TaskLifecycleStatus.Cancelled },
            [TaskLifecycleStatus.NeedsInput] = new[] { TaskLifecycleStatus.Queued, TaskLifecycleStatus.Running, TaskLifecycleStatus.Failed, TaskLifecycleStatus.Cancelled },
            [TaskLifecycleStatus.Verifying] = new[] { TaskLifecycleStatus.Review, TaskLifecycleStatus.Running, TaskLifecycleStatus.Queued, TaskLifecycleStatus.Failed },
            [TaskLifecycleStatus.Review] = new[] { TaskLifecycleStatus.Merged, TaskLifecycleStatus.PartiallyMerged, TaskLifecycleStatus.NeedsInput, TaskLifecycleStatus.Blocked, TaskLifecycleStatus.Failed },
            [TaskLifecycleStatus.PartiallyMerged] = new[] { TaskLifecycleStatus.Merged, TaskLifecycleStatus.Failed, TaskLifecycleStatus.Cancelled },
            [TaskLifecycleStatus.Merged] = new[] { TaskLifecycleStatus.Deploying, TaskLifecycleStatus.Done, TaskLifecycleStatus.Failed },
            [TaskLifecycleStatus.Deploying] = new[] { TaskLifecycleStatus.Deployed, TaskLifecycleStatus.Failed },
            [TaskLifecycleStatus.Deployed] = new[] { TaskLifecycleStatus.Verified, TaskLifecycleStatus.Failed },
            [TaskLifecycleStatus.Verified] = new[] { TaskLifecycleStatus.Done },
            [TaskLifecycleStatus.Blocked] = new[] { TaskLifecycleStatus.Queued, TaskLifecycleStatus.Cancelled },
            [TaskLifecycleStatus.Failed] = new[] { TaskLifecycleStatus.Queued, TaskLifecycleStatus.Cancelled },
            [TaskLifecycleStatus.Done] = Array.Empty<TaskLifecycleStatus>(),
            [TaskLifecycleStatus.Cancelled] = Array.Empty<TaskLifecycleStatus>()
        };

    public static bool CanTransition(TaskLifecycleStatus from, TaskLifecycleStatus to)
    {
        return Allowed.TryGetValue(from, out var targets) && targets.Contains(to);
    }

    public static void EnsureTransition(TaskLifecycleStatus from, TaskLifecycleStatus to)
    {
        if (!CanTransition(from, to))
        {
            throw new InvalidOperationException($"Task cannot transition from {from} to {to}.");
        }
    }

    public static bool IsTerminal(TaskLifecycleStatus status)
    {
        return status is TaskLifecycleStatus.Done or TaskLifecycleStatus.Cancelled;
    }
}

public static class JobOfferLifecycle
{
    public static bool CanTransition(JobOfferStatus from, JobOfferStatus to)
    {
        return from switch
        {
            JobOfferStatus.Offered => to is JobOfferStatus.Accepted or JobOfferStatus.Declined or JobOfferStatus.Expired or JobOfferStatus.Cancelled,
            _ => false
        };
    }

    public static void EnsureTransition(JobOfferStatus from, JobOfferStatus to)
    {
        if (!CanTransition(from, to))
        {
            throw new InvalidOperationException($"Job offer cannot transition from {from} to {to}.");
        }
    }
}

public static class RunLifecycle
{
    public static bool CanTransition(RunStatus from, RunStatus to)
    {
        return from switch
        {
            RunStatus.Pending => to is RunStatus.Running or RunStatus.Cancelled or RunStatus.Failed,
            RunStatus.Running => to is RunStatus.Succeeded or RunStatus.Failed or RunStatus.Cancelled or RunStatus.Unknown,
            RunStatus.Unknown => to is RunStatus.Succeeded or RunStatus.Failed or RunStatus.Cancelled,
            _ => false
        };
    }

    public static void EnsureTransition(RunStatus from, RunStatus to)
    {
        if (!CanTransition(from, to))
        {
            throw new InvalidOperationException($"Run cannot transition from {from} to {to}.");
        }
    }
}
