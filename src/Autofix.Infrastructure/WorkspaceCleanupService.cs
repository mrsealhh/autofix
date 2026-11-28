using System.Text.RegularExpressions;
using Autofix.Application;

namespace Autofix.Infrastructure;

public sealed class WorkspaceCleanupService
{
    private readonly IProcessRunner _processRunner;

    public WorkspaceCleanupService(IProcessRunner processRunner)
    {
        _processRunner = processRunner;
    }

    public async Task<CleanupResult> CleanupAsync(
        string root,
        int olderThanDays,
        bool dryRun,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(root))
        {
            return new CleanupResult(0, 0, new List<string> { $"root not found: {root}" });
        }

        var cutoff = DateTime.UtcNow.AddDays(-Math.Max(1, olderThanDays));
        var removed = 0;
        var skipped = 0;
        var messages = new List<string>();

        foreach (var runDirectory in Directory.GetDirectories(root))
        {
            foreach (var worktree in Directory.GetDirectories(runDirectory))
            {
                var gitFile = Path.Combine(worktree, ".git");
                if (!File.Exists(gitFile))
                {
                    skipped++;
                    continue;
                }

                var lastWrite = Directory.GetLastWriteTimeUtc(worktree);
                if (lastWrite > cutoff)
                {
                    skipped++;
                    continue;
                }

                var repoPath = TryResolveRepoPath(gitFile);
                if (repoPath is null)
                {
                    skipped++;
                    messages.Add($"cannot resolve repo for {worktree}");
                    continue;
                }

                if (dryRun)
                {
                    messages.Add($"would remove {worktree} (repo: {repoPath}, lastWrite: {lastWrite:O})");
                    removed++;
                    continue;
                }

                var result = await _processRunner.RunAsync(
                    new ProcessRequest("git", new[] { "-C", repoPath, "worktree", "remove", "--force", worktree }, repoPath, Timeout: TimeSpan.FromMinutes(5)),
                    cancellationToken: cancellationToken);

                if (result.ExitCode == 0)
                {
                    removed++;
                    messages.Add($"removed {worktree}");
                    if (!Directory.EnumerateFileSystemEntries(runDirectory).Any())
                    {
                        Directory.Delete(runDirectory);
                    }
                }
                else
                {
                    skipped++;
                    messages.Add($"failed to remove {worktree}: {result.StdErr.Trim()}");
                }
            }
        }

        return new CleanupResult(removed, skipped, messages);
    }

    private static string? TryResolveRepoPath(string gitFile)
    {
        try
        {
            var text = File.ReadAllText(gitFile).Trim();
            var match = Regex.Match(text, @"gitdir:\s*(.+)", RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                return null;
            }

            var gitDir = match.Groups[1].Value.Trim().Replace('/', Path.DirectorySeparatorChar);
            var marker = Path.Combine(".git", "worktrees");
            var index = gitDir.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            return index > 0 ? gitDir[..index].TrimEnd(Path.DirectorySeparatorChar) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}

public sealed record CleanupResult(int Removed, int Skipped, IReadOnlyList<string> Messages);
