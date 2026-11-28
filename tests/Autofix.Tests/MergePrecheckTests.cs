using Autofix.Application;
using Autofix.Domain;
using Autofix.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Autofix.Tests;

public sealed class MergePrecheckTests
{
    [Fact]
    public async Task Merge_is_gated_until_precheck_passes_on_the_current_commit()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AutofixDbContext>().UseSqlite(connection).Options;
        await using var db = new AutofixDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var project = new Project { Key = "HO", Name = "HO" };
        var repo = new Repo
        {
            ProjectId = project.Id,
            ConfigId = "ho-backend",
            Path = @"C:\nowhere\ho-backend",
            DefaultBranch = "main",
            ScmProject = "group/ho-backend"
        };
        var runner = new Runner { Name = "runner", Status = RunnerStatus.Online, Kind = RunnerKind.Personal };
        var task = new WorkTask
        {
            ProjectId = project.Id,
            Title = "change",
            Status = TaskLifecycleStatus.Review
        };
        var taskRepo = new TaskRepo
        {
            TaskId = task.Id,
            RepoId = repo.Id,
            Branch = "autofix/task-1",
            Status = TaskRepoStatus.ReadyToMerge
        };
        var workRun = new Run
        {
            TaskId = task.Id,
            TaskRepoId = taskRepo.Id,
            RunnerId = runner.Id,
            Kind = RunKind.Work,
            Status = RunStatus.Succeeded,
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            EndedAt = DateTimeOffset.UtcNow.AddMinutes(-4),
            Verifications = new List<Verification>
            {
                new()
                {
                    TaskRepoId = taskRepo.Id,
                    Kind = VerificationKind.Test,
                    Command = "dotnet test",
                    Status = VerificationStatus.Passed
                }
            }
        };
        var change = new ChangeSet
        {
            RunId = workRun.Id,
            TaskRepoId = taskRepo.Id,
            CommitSha = "sha-before-rebase"
        };
        var pr = new PullRequest
        {
            TaskRepoId = taskRepo.Id,
            Provider = "fake",
            Number = 7,
            State = "opened"
        };

        db.AddRange(project, repo, runner, task, taskRepo, workRun, change, pr);
        await db.SaveChangesAsync();

        var config = new AutofixConfig
        {
            Server = new ServerConfig { ExecutionMode = "local" },
            Scm = new ScmConfig { Default = "fake" },
            Delivery = new DeliveryConfig
            {
                Merge = new MergePolicyConfig { Mode = "auto", Precheck = true }
            }
        };
        var clock = new SystemClock();
        var notifications = new NotificationService(db, clock, new NoopSender(), NullLogger<NotificationService>.Instance);
        var scm = new FakeScm();
        var merge = new MergeService(
            db,
            config,
            new MergePolicyService(db, config, clock, NullLogger<MergePolicyService>.Instance),
            new FakeScmFactory(scm),
            new InMemoryMergeQueue(),
            new MergePrecheckService(new ThrowingGit(), new ThrowingProcessRunner(), NullLogger<MergePrecheckService>.Instance),
            notifications,
            new AuditService(db, clock),
            clock,
            NullLogger<MergeService>.Instance);

        var blocked = await merge.MergeTaskAsync(task.Id, "tester", automatic: false);
        Assert.False(blocked.Allowed);
        Assert.Contains(blocked.Blockers, b => b.Contains("precheck pending"));
        Assert.Equal(0, scm.MergeCalls);
        var pending = await db.Runs.SingleAsync(r => r.Kind == RunKind.MergePrecheck);
        Assert.Equal(RunStatus.Pending, pending.Status);
        Assert.Equal("sha-before-rebase", pending.CommitSha);

        // The runner rebased the branch and now reports a new head commit.
        pending.Status = RunStatus.Succeeded;
        pending.CommitSha = "sha-after-rebase";
        change.CommitSha = "sha-after-rebase";
        await db.SaveChangesAsync();

        var merged = await merge.MergeTaskAsync(task.Id, "tester", automatic: false);
        Assert.True(merged.Allowed);
        Assert.Equal(1, scm.MergeCalls);
        Assert.Equal("sha-after-rebase", scm.LastExpectedSha);
        Assert.Equal(TaskLifecycleStatus.Merged, task.Status);
        Assert.Equal("merged", pr.State);
    }

    private sealed class FakeScm : IScmProvider
    {
        public string Kind => "fake";
        public int MergeCalls { get; private set; }
        public string? LastExpectedSha { get; private set; }

        public Task CommentAsync(string projectPath, int number, string body, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task<ReviewInfo> CreateReviewAsync(CreateReviewRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new ReviewInfo(1, "https://scm/1", "opened"));

        public Task<ReviewInfo?> GetReviewAsync(string projectPath, int number, CancellationToken cancellationToken = default)
            => Task.FromResult<ReviewInfo?>(new ReviewInfo(number, "https://scm/" + number, "opened"));

        public Task<IReadOnlyList<string>> GetChecksAsync(string projectPath, int number, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task MergeAsync(string projectPath, int number, string? expectedSha, CancellationToken cancellationToken = default)
        {
            MergeCalls++;
            LastExpectedSha = expectedSha;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeScmFactory : IScmProviderFactory
    {
        private readonly IScmProvider _provider;

        public FakeScmFactory(IScmProvider provider)
        {
            _provider = provider;
        }

        public IScmProvider? Create(string kind) => _provider;
    }

    private sealed class NoopSender : INotificationSender
    {
        public Task SendAsync(Notification notification, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class ThrowingGit : IGitService
    {
        public Task<bool> IsGitRepositoryAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorktreeInfo> CreateWorktreeAsync(string repoPath, string worktreePath, string branch, string baseRef, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task RemoveWorktreeAsync(string repoPath, string worktreePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> GetChangedFilesAsync(string worktreePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CommitInfo> CommitAsync(string worktreePath, string message, string authorName, string authorEmail, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task PushAsync(string worktreePath, string remote, string branch, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ForcePushAsync(string worktreePath, string remote, string branch, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task FetchAsync(string repoPath, string remote, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> RebaseAsync(string worktreePath, string baseRef, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> GetHeadShaAsync(string worktreePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> HasRemoteAsync(string repoPath, string remote, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> GetDiffStatAsync(string worktreePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> GetDiffTextAsync(string worktreePath, string commitSha, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class ThrowingProcessRunner : IProcessRunner
    {
        public Task<ProcessResult> RunAsync(
            ProcessRequest request,
            Func<string, bool>? onStdout = null,
            Func<string, bool>? onStderr = null,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
}
