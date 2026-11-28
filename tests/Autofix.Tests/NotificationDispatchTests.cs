using Autofix.Application;
using Autofix.Domain;
using Autofix.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Autofix.Tests;

public sealed class NotificationDispatchTests
{
    [Fact]
    public async Task Same_task_events_are_aggregated_into_one_send()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AutofixDbContext>().UseSqlite(connection).Options;
        await using var db = new AutofixDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var sender = new CountingSender();
        var service = new NotificationService(db, new SystemClock(), sender, NullLogger<NotificationService>.Instance);

        for (var i = 0; i < 3; i++)
        {
            service.Queue("verify.failed", null, "alice", new { taskId = "task-1", attempt = i });
        }

        await db.SaveChangesAsync();
        var sent = await service.DispatchPendingAsync();

        Assert.Equal(3, sent);
        Assert.Equal(1, sender.Count);
        Assert.Contains("\"count\":3", sender.LastPayload);
        Assert.Equal(3, await db.Notifications.CountAsync(n => n.Status == NotificationStatus.Sent));
    }

    private sealed class CountingSender : INotificationSender
    {
        public int Count { get; private set; }
        public string LastPayload { get; private set; } = string.Empty;

        public Task SendAsync(Notification notification, CancellationToken cancellationToken = default)
        {
            Count++;
            LastPayload = notification.PayloadJson;
            return Task.CompletedTask;
        }
    }
}
