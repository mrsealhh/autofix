using Autofix.Domain;
using Xunit;

namespace Autofix.Tests;

public sealed class LifecycleTests
{
    [Fact]
    public void Queued_can_be_offered()
    {
        Assert.True(TaskLifecycle.CanTransition(TaskLifecycleStatus.Queued, TaskLifecycleStatus.Offered));
    }

    [Fact]
    public void Queued_cannot_jump_to_running()
    {
        Assert.False(TaskLifecycle.CanTransition(TaskLifecycleStatus.Queued, TaskLifecycleStatus.Running));
        Assert.Throws<InvalidOperationException>(() =>
            TaskLifecycle.EnsureTransition(TaskLifecycleStatus.Queued, TaskLifecycleStatus.Running));
    }

    [Fact]
    public void Review_can_merge_or_fail()
    {
        Assert.True(TaskLifecycle.CanTransition(TaskLifecycleStatus.Review, TaskLifecycleStatus.Merged));
        Assert.True(TaskLifecycle.CanTransition(TaskLifecycleStatus.Review, TaskLifecycleStatus.Failed));
    }

    [Fact]
    public void Terminal_states_have_no_transitions()
    {
        Assert.True(TaskLifecycle.IsTerminal(TaskLifecycleStatus.Done));
        Assert.True(TaskLifecycle.IsTerminal(TaskLifecycleStatus.Cancelled));
        Assert.False(TaskLifecycle.CanTransition(TaskLifecycleStatus.Done, TaskLifecycleStatus.Queued));
    }

    [Fact]
    public void Offer_lifecycle_is_open_only_once()
    {
        Assert.True(JobOfferLifecycle.CanTransition(JobOfferStatus.Offered, JobOfferStatus.Accepted));
        Assert.False(JobOfferLifecycle.CanTransition(JobOfferStatus.Accepted, JobOfferStatus.Accepted));
        Assert.Throws<InvalidOperationException>(() =>
            JobOfferLifecycle.EnsureTransition(JobOfferStatus.Expired, JobOfferStatus.Accepted));
    }
}
