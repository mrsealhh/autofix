using Autofix.Application;
using Autofix.Domain;
using Autofix.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Autofix.Tests;

public sealed class ScmWebhookTests
{
    [Fact]
    public async Task Merged_review_marks_task_merged_when_all_repos_are_merged()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AutofixDbContext>().UseSqlite(connection).Options;
        await using var db = new AutofixDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var project = new Project { Key = "HO", Name = "HO" };
        var repo = new Repo { ProjectId = project.Id, ConfigId = "backend", Path = "C:/tmp/ho", DefaultBranch = "main" };
        var task = new WorkTask { ProjectId = project.Id, Title = "change", Status = TaskLifecycleStatus.Review };
        var taskRepo = new TaskRepo { TaskId = task.Id, RepoId = repo.Id, Branch = "autofix/1", Status = TaskRepoStatus.ReadyToMerge };
        var pr = new Autofix.Domain.PullRequest { TaskRepoId = taskRepo.Id, Provider = "github", Number = 7, State = "open" };
        db.AddRange(project, repo, task, taskRepo, pr);
        await db.SaveChangesAsync();

        var notifications = new NotificationService(db, new SystemClock(), new NoopSender(), NullLogger<NotificationService>.Instance);
        var service = new ScmWebhookService(db, notifications, new AuditService(db, new SystemClock()), new SystemClock(), NullLogger<ScmWebhookService>.Instance);

        var handled = await service.HandleReviewAsync("github", 7, "merged");

        Assert.True(handled);
        Assert.Equal("merged", pr.State);
        Assert.Equal(TaskRepoStatus.Merged, taskRepo.Status);
        Assert.Equal(TaskLifecycleStatus.Merged, task.Status);
    }

    [Fact]
    public async Task Unknown_review_is_ignored()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AutofixDbContext>().UseSqlite(connection).Options;
        await using var db = new AutofixDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var notifications = new NotificationService(db, new SystemClock(), new NoopSender(), NullLogger<NotificationService>.Instance);
        var service = new ScmWebhookService(db, notifications, new AuditService(db, new SystemClock()), new SystemClock(), NullLogger<ScmWebhookService>.Instance);

        Assert.False(await service.HandleReviewAsync("gitee", 99, "merged"));
    }

    private sealed class NoopSender : INotificationSender
    {
        public Task SendAsync(Notification notification, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
