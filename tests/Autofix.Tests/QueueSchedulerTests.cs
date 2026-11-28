using Autofix.Application;
using Autofix.Domain;
using Autofix.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Autofix.Tests;

public sealed class QueueSchedulerTests
{
    [Fact]
    public async Task Queued_task_is_offered_to_an_online_runner()
    {
        await using var fixture = await Fixture.CreateAsync();
        var task = fixture.AddTask(TaskLifecycleStatus.Queued);

        var offered = await fixture.Scheduler.RunOnceAsync();

        Assert.Equal(1, offered);
        Assert.Equal(TaskLifecycleStatus.Offered, task.Status);
        var offer = await fixture.Db.JobOffers.SingleAsync(o => o.TaskId == task.Id);
        Assert.Equal(JobOfferStatus.Offered, offer.Status);
        Assert.Equal(fixture.Runner.Id, offer.RunnerId);
    }

    [Fact]
    public async Task Future_backoff_and_active_offers_are_not_duplicated()
    {
        await using var fixture = await Fixture.CreateAsync();
        var blocked = fixture.AddTask(TaskLifecycleStatus.Queued, DateTimeOffset.UtcNow.AddHours(1));
        var already = fixture.AddTask(TaskLifecycleStatus.Offered);
        fixture.Db.JobOffers.Add(new JobOffer
        {
            TaskId = already.Id,
            RunnerId = fixture.Runner.Id,
            Status = JobOfferStatus.Offered,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30)
        });

        var offered = await fixture.Scheduler.RunOnceAsync();

        Assert.Equal(0, offered);
        Assert.Equal(TaskLifecycleStatus.Queued, blocked.Status);
        Assert.Null(await fixture.Db.JobOffers.FirstOrDefaultAsync(o => o.TaskId == blocked.Id));
    }

    [Fact]
    public async Task Due_backoff_and_declined_offer_are_requeued()
    {
        await using var fixture = await Fixture.CreateAsync();
        var due = fixture.AddTask(TaskLifecycleStatus.Queued, DateTimeOffset.UtcNow.AddSeconds(-1));
        var declinedOffer = new JobOffer
        {
            TaskId = due.Id,
            RunnerId = Guid.NewGuid(),
            Status = JobOfferStatus.Declined,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30)
        };
        fixture.Db.JobOffers.Add(declinedOffer);
        await fixture.Db.SaveChangesAsync();

        var offered = await fixture.Scheduler.RunOnceAsync();

        Assert.Equal(1, offered);
        Assert.Equal(TaskLifecycleStatus.Offered, due.Status);
        Assert.Null(due.NextAttemptAt);
    }

    [Fact]
    public async Task No_online_runner_keeps_task_queued()
    {
        await using var fixture = await Fixture.CreateAsync();
        var task = fixture.AddTask(TaskLifecycleStatus.Queued);
        fixture.Runner.Status = RunnerStatus.Offline;
        await fixture.Db.SaveChangesAsync();

        var offered = await fixture.Scheduler.RunOnceAsync();

        Assert.Equal(0, offered);
        Assert.Equal(TaskLifecycleStatus.Queued, task.Status);
        Assert.Equal(0, await fixture.Db.JobOffers.CountAsync());
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private Fixture(SqliteConnection connection, AutofixDbContext db, Runner runner)
        {
            _connection = connection;
            Db = db;
            Runner = runner;
            var clock = new SystemClock();
            var config = new AutofixConfig();
            var notifications = new NotificationService(db, clock, new NoopSender(), NullLogger<NotificationService>.Instance);
            var offers = new OfferService(
                db,
                config,
                notifications,
                new AuditService(db, clock),
                clock,
                new NullQueue(),
                NullLogger<OfferService>.Instance);
            Scheduler = new QueueScheduler(db, offers, clock, NullLogger<QueueScheduler>.Instance);
        }

        public AutofixDbContext Db { get; }
        public Runner Runner { get; }
        public QueueScheduler Scheduler { get; }

        public static async Task<Fixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var options = new DbContextOptionsBuilder<AutofixDbContext>().UseSqlite(connection).Options;
            var db = new AutofixDbContext(options);
            await db.Database.EnsureCreatedAsync();

            var project = new Project { Key = "HO", Name = "HO" };
            var runner = new Runner
            {
                Name = "runner",
                Status = RunnerStatus.Online,
                Kind = RunnerKind.Personal
            };
            db.AddRange(project, runner);
            await db.SaveChangesAsync();
            return new Fixture(connection, db, runner);
        }

        public WorkTask AddTask(TaskLifecycleStatus status, DateTimeOffset? nextAttemptAt = null)
        {
            var task = new WorkTask
            {
                ProjectId = Db.Projects.Select(p => p.Id).First(),
                Title = "queued change",
                Status = status,
                NextAttemptAt = nextAttemptAt
            };
            Db.Tasks.Add(task);
            Db.SaveChanges();
            return task;
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class NoopSender : INotificationSender
    {
        public Task SendAsync(Notification notification, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class NullQueue : IBackgroundTaskQueue
    {
        public ValueTask EnqueueAsync(
            Func<IServiceProvider, CancellationToken, Task> work,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public async IAsyncEnumerable<Func<IServiceProvider, CancellationToken, Task>> ReadAllAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
