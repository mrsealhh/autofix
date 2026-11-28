using Autofix.Infrastructure;
using Xunit;

namespace Autofix.Tests;

public sealed class WorkspaceCleanupTests
{
    [Fact]
    public async Task Removes_old_worktrees_and_keeps_recent_ones()
    {
        var root = Path.Combine(Path.GetTempPath(), "autofix-cleanup-" + Guid.NewGuid().ToString("N"));
        var repo = Path.Combine(root, "repo");
        var oldWorktree = Path.Combine(root, "run-old", "wt");
        var newWorktree = Path.Combine(root, "run-new", "wt");
        Directory.CreateDirectory(repo);

        try
        {
            await Git(repo, "init", "-b", "main");
            await File.WriteAllTextAsync(Path.Combine(repo, "README.md"), "# test\n");
            await Git(repo, "add", "-A");
            await Git(repo, "-c", "user.name=Test", "-c", "user.email=test@local", "commit", "-m", "init");
            await Git(repo, "worktree", "add", oldWorktree, "-b", "old");
            await Git(repo, "worktree", "add", newWorktree, "-b", "new");

            Directory.SetLastWriteTimeUtc(oldWorktree, DateTime.UtcNow.AddDays(-10));

            var service = new WorkspaceCleanupService(new ProcessRunner());
            var result = await service.CleanupAsync(root, olderThanDays: 7, dryRun: false);

            Assert.Equal(1, result.Removed);
            Assert.False(Directory.Exists(oldWorktree));
            Assert.True(Directory.Exists(newWorktree));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                    }
                    catch (IOException)
                    {
                    }
                }

                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static async Task Git(string cwd, params string[] args)
    {
        var result = await new ProcessRunner().RunAsync(
            new Application.ProcessRequest("git", args, cwd, Timeout: TimeSpan.FromMinutes(2)));
        Assert.Equal(0, result.ExitCode);
    }
}
