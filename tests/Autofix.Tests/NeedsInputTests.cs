using Autofix.Application;
using Autofix.Domain;
using Autofix.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Autofix.Tests;

public sealed class NeedsInputTests
{
    [Fact]
    public void Inspector_reads_status_and_questions()
    {
        var inspection = AgentResultInspector.Inspect("""
        {"status":"needs_input","summary":"Need a decision","questions":[{"id":"q1","question":"Which module?"}]}
        """);

        Assert.Equal("needs_input", inspection.Status);
        Assert.Equal("Need a decision", inspection.Summary);
        Assert.Contains("Which module?", inspection.QuestionsJson);
    }

    [Fact]
    public void NeedsInput_can_return_to_queue()
    {
        Assert.True(TaskLifecycle.CanTransition(TaskLifecycleStatus.NeedsInput, TaskLifecycleStatus.Queued));
    }

    [Fact]
    public async Task Answer_requeues_and_offers_to_the_same_runner()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AutofixDbContext>().UseSqlite(connection).Options;
        await using var db = new AutofixDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var project = new Project { Key = "HO", Name = "HO" };
        var repo = new Repo { ProjectId = project.Id, ConfigId = "backend", Path = "C:/tmp/ho", DefaultBranch = "main" };
        var runner = new Runner { Name = "alice-runner", Kind = RunnerKind.Personal, Status = RunnerStatus.Online, OwnerName = "alice" };
        var task = new WorkTask
        {
            ProjectId = project.Id,
            Title = "change",
            Spec = "do it",
            Status = TaskLifecycleStatus.NeedsInput
        };
        var run = new Run { TaskId = task.Id, RunnerId = runner.Id, Status = RunStatus.Succeeded, StartedAt = DateTimeOffset.UtcNow };
        db.AddRange(project, repo, runner, task, run);
        await db.SaveChangesAsync();

        var config = new AutofixConfig();
        var notifications = new NotificationService(db, new SystemClock(), new NullNotificationSender(), NullLogger<NotificationService>.Instance);
        var audit = new AuditService(db, new SystemClock());
        var queue = new NullQueue();
        var offers = new OfferService(db, config, notifications, audit, new SystemClock(), queue, NullLogger<OfferService>.Instance);
        var answers = new AnswerService(db, offers, audit, new SystemClock());

        var offer = await answers.AnswerAsync(task.Id, new AnswerRequest { Answer = "use backend" }, "alice");

        Assert.Equal(JobOfferStatus.Offered, offer.Status);
        Assert.Equal(runner.Id, offer.RunnerId);
        Assert.Contains("use backend", task.Spec);
        Assert.Equal(TaskLifecycleStatus.Offered, task.Status);
    }

    private sealed class NullNotificationSender : INotificationSender
    {
        public Task SendAsync(Notification notification, CancellationToken cancellationToken = default) => Task.CompletedTask;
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
