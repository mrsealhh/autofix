using Autofix.Application;

namespace Autofix.Infrastructure;

public sealed class GitService : IGitService
{
    private readonly IProcessRunner _processRunner;

    public GitService(IProcessRunner processRunner)
    {
        _processRunner = processRunner;
    }

    public async Task<bool> IsGitRepositoryAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(path))
        {
            return false;
        }

        var result = await RunGitAsync(path, cancellationToken, "rev-parse", "--is-inside-work-tree");
        return result.ExitCode == 0 && result.StdOut.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<WorktreeInfo> CreateWorktreeAsync(
        string repoPath,
        string worktreePath,
        string branch,
        string baseRef,
        CancellationToken cancellationToken = default)
    {
        if (!await IsGitRepositoryAsync(repoPath, cancellationToken))
        {
            throw new InvalidOperationException($"'{repoPath}' is not a git repository.");
        }

        if (Directory.Exists(worktreePath) && File.Exists(Path.Combine(worktreePath, ".git")))
        {
            return new WorktreeInfo(worktreePath, branch, baseRef);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(worktreePath) ?? worktreePath);

        var baseExists = await RunGitAsync(repoPath, cancellationToken, "rev-parse", "--verify", "--quiet", baseRef);
        if (baseExists.ExitCode != 0)
        {
            var remoteRef = $"origin/{baseRef}";
            var remoteExists = await RunGitAsync(repoPath, cancellationToken, "rev-parse", "--verify", "--quiet", remoteRef);
            if (remoteExists.ExitCode == 0)
            {
                baseRef = remoteRef;
            }
        }

        var branchExists = await RunGitAsync(
            repoPath,
            cancellationToken,
            "show-ref",
            "--verify",
            "--quiet",
            $"refs/heads/{branch}");

        ProcessResult result;
        if (branchExists.ExitCode == 0)
        {
            result = await RunGitAsync(repoPath, cancellationToken, "worktree", "add", worktreePath, branch);
        }
        else
        {
            result = await RunGitAsync(repoPath, cancellationToken, "worktree", "add", "-b", branch, worktreePath, baseRef);
        }

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"git worktree add failed: {result.StdErr}{result.StdOut}");
        }

        return new WorktreeInfo(worktreePath, branch, baseRef);
    }

    public async Task RemoveWorktreeAsync(string repoPath, string worktreePath, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(worktreePath))
        {
            return;
        }

        var result = await RunGitAsync(repoPath, cancellationToken, "worktree", "remove", "--force", worktreePath);
        if (result.ExitCode != 0)
        {
            // Best effort: leave the directory in place rather than deleting user data.
            return;
        }
    }

    public async Task<IReadOnlyList<string>> GetChangedFilesAsync(string worktreePath, CancellationToken cancellationToken = default)
    {
        var result = await RunGitAsync(worktreePath, cancellationToken, "status", "--porcelain");
        if (result.ExitCode != 0)
        {
            return Array.Empty<string>();
        }

        var files = new List<string>();
        foreach (var line in result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length < 4)
            {
                continue;
            }

            var path = line.Substring(3).Trim();
            var renameIndex = path.IndexOf(" -> ", StringComparison.Ordinal);
            if (renameIndex >= 0)
            {
                path = path[(renameIndex + 4)..];
            }

            if (!string.IsNullOrWhiteSpace(path))
            {
                files.Add(path.Trim('"'));
            }
        }

        return files;
    }

    public async Task<CommitInfo> CommitAsync(
        string worktreePath,
        string message,
        string authorName,
        string authorEmail,
        CancellationToken cancellationToken = default)
    {
        var add = await RunGitAsync(worktreePath, cancellationToken, "add", "-A");
        if (add.ExitCode != 0)
        {
            throw new InvalidOperationException($"git add failed: {add.StdErr}{add.StdOut}");
        }

        var commit = await RunGitAsync(
            worktreePath,
            cancellationToken,
            "-c",
            $"user.name={authorName}",
            "-c",
            $"user.email={authorEmail}",
            "commit",
            "-m",
            message);

        if (commit.ExitCode != 0)
        {
            throw new InvalidOperationException($"git commit failed: {commit.StdErr}{commit.StdOut}");
        }

        var head = await RunGitAsync(worktreePath, cancellationToken, "rev-parse", "HEAD");
        var sha = head.StdOut.Trim();

        var filesResult = await RunGitAsync(worktreePath, cancellationToken, "show", "--name-only", "--pretty=format:", "HEAD");
        var files = filesResult.StdOut
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(f => f.Trim())
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .ToList();

        var diffStat = await GetDiffStatAsync(worktreePath, cancellationToken);
        return new CommitInfo(sha, files, diffStat);
    }

    public async Task PushAsync(string worktreePath, string remote, string branch, CancellationToken cancellationToken = default)
    {
        var result = await RunGitAsync(worktreePath, cancellationToken, "push", "-u", remote, branch);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"git push failed: {result.StdErr}{result.StdOut}");
        }
    }

    public async Task ForcePushAsync(string worktreePath, string remote, string branch, CancellationToken cancellationToken = default)
    {
        var result = await RunGitAsync(worktreePath, cancellationToken, "push", "--force-with-lease", remote, branch);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"git force push failed: {result.StdErr}{result.StdOut}");
        }
    }

    public async Task FetchAsync(string repoPath, string remote, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(remote))
        {
            return;
        }

        var result = await RunGitAsync(repoPath, cancellationToken, "fetch", remote, "--prune");
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"git fetch failed: {result.StdErr}{result.StdOut}");
        }
    }

    public async Task<string> GetHeadShaAsync(string worktreePath, CancellationToken cancellationToken = default)
    {
        var result = await RunGitAsync(worktreePath, cancellationToken, "rev-parse", "HEAD");
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"git rev-parse failed: {result.StdErr}{result.StdOut}");
        }

        return result.StdOut.Trim();
    }

    public async Task<bool> RebaseAsync(string worktreePath, string baseRef, CancellationToken cancellationToken = default)
    {
        var result = await RunGitAsync(worktreePath, cancellationToken, "rebase", baseRef);
        if (result.ExitCode == 0)
        {
            return true;
        }

        await RunGitAsync(worktreePath, cancellationToken, "rebase", "--abort");
        return false;
    }

    public async Task<bool> HasRemoteAsync(string repoPath, string remote, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(remote))
        {
            return false;
        }

        var result = await RunGitAsync(repoPath, cancellationToken, "remote", "get-url", remote);
        return result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.StdOut);
    }

    public async Task<string> GetDiffStatAsync(string worktreePath, CancellationToken cancellationToken = default)
    {
        var result = await RunGitAsync(worktreePath, cancellationToken, "diff", "--stat", "HEAD~1", "HEAD");
        return result.ExitCode == 0 ? result.StdOut.Trim() : string.Empty;
    }

    public async Task<string> GetDiffTextAsync(
        string worktreePath,
        string commitSha,
        CancellationToken cancellationToken = default)
    {
        var result = await RunGitAsync(
            worktreePath,
            cancellationToken,
            "show",
            "--format=",
            "--patch",
            "--no-color",
            "--no-ext-diff",
            commitSha);
        return result.ExitCode == 0 ? result.StdOut : string.Empty;
    }

    private Task<ProcessResult> RunGitAsync(
        string workingDirectory,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        return _processRunner.RunAsync(
            new ProcessRequest("git", arguments, workingDirectory, Timeout: TimeSpan.FromMinutes(10)),
            cancellationToken: cancellationToken);
    }
}
