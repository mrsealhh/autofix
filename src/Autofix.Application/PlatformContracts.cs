using Autofix.Domain;

namespace Autofix.Application;

public sealed record ProcessRequest(
    string FileName,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string>? Environment = null,
    TimeSpan? Timeout = null,
    bool KillTree = true);

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut);

public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(
        ProcessRequest request,
        Func<string, bool>? onStdout = null,
        Func<string, bool>? onStderr = null,
        CancellationToken cancellationToken = default);
}

public sealed record WorktreeInfo(string Path, string Branch, string BaseRef);

public sealed record CommitInfo(string Sha, IReadOnlyList<string> Files, string DiffStat);

public interface IGitService
{
    Task<bool> IsGitRepositoryAsync(string path, CancellationToken cancellationToken = default);
    Task<WorktreeInfo> CreateWorktreeAsync(
        string repoPath,
        string worktreePath,
        string branch,
        string baseRef,
        CancellationToken cancellationToken = default);
    Task RemoveWorktreeAsync(string repoPath, string worktreePath, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetChangedFilesAsync(string worktreePath, CancellationToken cancellationToken = default);
    Task<CommitInfo> CommitAsync(
        string worktreePath,
        string message,
        string authorName,
        string authorEmail,
        CancellationToken cancellationToken = default);
    Task PushAsync(string worktreePath, string remote, string branch, CancellationToken cancellationToken = default);
    Task ForcePushAsync(string worktreePath, string remote, string branch, CancellationToken cancellationToken = default);
    Task FetchAsync(string repoPath, string remote, CancellationToken cancellationToken = default);
    Task<bool> RebaseAsync(string worktreePath, string baseRef, CancellationToken cancellationToken = default);
    Task<string> GetHeadShaAsync(string worktreePath, CancellationToken cancellationToken = default);
    Task<bool> HasRemoteAsync(string repoPath, string remote, CancellationToken cancellationToken = default);
    Task<string> GetDiffStatAsync(string worktreePath, CancellationToken cancellationToken = default);
    Task<string> GetDiffTextAsync(string worktreePath, string commitSha, CancellationToken cancellationToken = default);
}

public interface IWorkspaceService
{
    Task<WorktreeInfo> PrepareAsync(
        WorkTask task,
        TaskRepo taskRepo,
        Repo repo,
        Runner runner,
        CancellationToken cancellationToken = default);

    Task CleanupAsync(Repo repo, TaskRepo taskRepo, CancellationToken cancellationToken = default);
}

public sealed record CreateReviewRequest(
    string ProjectPath,
    string SourceBranch,
    string TargetBranch,
    string Title,
    string Description,
    bool RemoveSourceBranch = true);

public sealed record ReviewInfo(int Number, string Url, string State);

public interface IScmProvider
{
    string Kind { get; }
    Task<ReviewInfo> CreateReviewAsync(CreateReviewRequest request, CancellationToken cancellationToken = default);
    Task CommentAsync(string projectPath, int number, string body, CancellationToken cancellationToken = default);
    Task<ReviewInfo?> GetReviewAsync(string projectPath, int number, CancellationToken cancellationToken = default);
    Task MergeAsync(string projectPath, int number, string? expectedSha, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetChecksAsync(string projectPath, int number, CancellationToken cancellationToken = default);
}

public interface IScmProviderFactory
{
    IScmProvider? Create(string kind);
}

public interface IMergeQueue
{
    Task<IAsyncDisposable> AcquireAsync(Guid repoId, CancellationToken cancellationToken = default);
}

public interface INotificationSender
{
    Task SendAsync(Notification notification, CancellationToken cancellationToken = default);
}

public interface ISecretStore
{
    string? Get(string reference);
}

public interface IEventPublisher
{
    void Publish(string type, object payload);
}

public sealed class NullEventPublisher : IEventPublisher
{
    public void Publish(string type, object payload)
    {
    }
}

public interface IBackgroundTaskQueue
{
    ValueTask EnqueueAsync(
        Func<IServiceProvider, CancellationToken, Task> work,
        CancellationToken cancellationToken = default);

    IAsyncEnumerable<Func<IServiceProvider, CancellationToken, Task>> ReadAllAsync(
        CancellationToken cancellationToken = default);
}

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
