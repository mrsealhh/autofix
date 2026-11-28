using Autofix.Application;
using Autofix.Domain;
using Autofix.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Autofix.Tests;

public sealed class RetryTests
{
    [Fact]
    public async Task Failure_requeues_task_and_creates_offer_until_max_attempts()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AutofixDbContext>().UseSqlite(connection).Options;
        await using var db = new AutofixDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var project = new Project { Key = "HO", Name = "HO" };
        var runner = new Runner { Name = "runner", Status = RunnerStatus.Online, Kind = RunnerKind.Personal };
        var task = new WorkTask
        {
            ProjectId = project.Id,
            Title = "change",
            Status = TaskLifecycleStatus.Running,
            Attempts = 0
        };
        db.AddRange(project, runner, task);
        await db.SaveChangesAsync();

        var config = new AutofixConfig { Agents = new AgentConfig { MaxAttempts = 2 } };
        var notifications = new NotificationService(db, new SystemClock(), new NoopSender(), NullLogger<NotificationService>.Instance);
        var audit = new AuditService(db, new SystemClock());
        var offers = new OfferService(db, config, notifications, audit, new SystemClock(), new NullQueue(), NullLogger<OfferService>.Instance);
        var retry = new TaskRetryService(db, config, offers, notifications, audit, new SystemClock(), NullLogger<TaskRetryService>.Instance);

        Assert.True(await retry.TryRetryAsync(task, runner.Id, "verify failed"));
        Assert.Equal(1, task.Attempts);
        Assert.Equal(TaskLifecycleStatus.Offered, task.Status);
        Assert.Equal(1, await db.JobOffers.CountAsync());

        // Simulate the second failed attempt: max attempts reached, no new offer.
        task.Status = TaskLifecycleStatus.Running;
        await db.SaveChangesAsync();
        Assert.False(await retry.TryRetryAsync(task, runner.Id, "verify failed again"));
        Assert.Equal(1, task.Attempts);
    }

    private sealed class NoopSender : INotificationSender
    {
        public Task SendAsync(Notification notification, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class NullQueue : IBackgroundTaskQueue
    {
        public ValueTask EnqueueAsync(Func<IServiceProvider, CancellationToken, Task> work, CancellationToken cancellationToken = default)
            => ValueTask.CompletedTask;

        public async IAsyncEnumerable<Func<IServiceProvider, CancellationToken, Task>> ReadAllAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
