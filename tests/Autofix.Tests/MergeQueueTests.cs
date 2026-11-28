using Autofix.Infrastructure;
using Xunit;

namespace Autofix.Tests;

public sealed class MergeQueueTests
{
    [Fact]
    public async Task Same_repo_is_serialized()
    {
        var queue = new InMemoryMergeQueue();
        var repoId = Guid.NewGuid();

        var first = await queue.AcquireAsync(repoId);
        var secondTask = queue.AcquireAsync(repoId);
        await Task.Delay(100);
        Assert.False(secondTask.IsCompleted);

        await first.DisposeAsync();
        var second = await secondTask.WaitAsync(TimeSpan.FromSeconds(2));
        await second.DisposeAsync();
    }

    [Fact]
    public async Task Different_repos_do_not_block()
    {
        var queue = new InMemoryMergeQueue();
        var first = await queue.AcquireAsync(Guid.NewGuid());
        var second = await queue.AcquireAsync(Guid.NewGuid()).WaitAsync(TimeSpan.FromSeconds(2));

        await first.DisposeAsync();
        await second.DisposeAsync();
    }
}
