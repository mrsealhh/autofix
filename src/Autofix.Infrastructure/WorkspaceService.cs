using Autofix.Application;
using Autofix.Domain;

namespace Autofix.Infrastructure;

public sealed class WorkspaceService : IWorkspaceService
{
    private readonly IGitService _git;
    private readonly IProcessRunner _processRunner;

    public WorkspaceService(IGitService git, IProcessRunner processRunner)
    {
        _git = git;
        _processRunner = processRunner;
    }

    public async Task<WorktreeInfo> PrepareAsync(
        WorkTask task,
        TaskRepo taskRepo,
        Repo repo,
        Runner runner,
        CancellationToken cancellationToken = default)
    {
        var root = string.IsNullOrWhiteSpace(runner.WorkspaceRoot)
            ? Path.Combine(Path.GetTempPath(), "autofix-worktrees")
            : runner.WorkspaceRoot;

        var worktreePath = Path.Combine(root, task.ProjectId.ToString("N"), taskRepo.Id.ToString("N"));
        var worktree = await _git.CreateWorktreeAsync(
            repo.Path,
            worktreePath,
            taskRepo.Branch,
            repo.DefaultBranch,
            cancellationToken);

        await RunBootstrapAsync(worktree.Path, repo, cancellationToken);
        return worktree;
    }

    public Task CleanupAsync(Repo repo, TaskRepo taskRepo, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(taskRepo.WorktreePath))
        {
            return Task.CompletedTask;
        }

        return _git.RemoveWorktreeAsync(repo.Path, taskRepo.WorktreePath, cancellationToken);
    }

    private async Task RunBootstrapAsync(string worktree, Repo repo, CancellationToken cancellationToken)
    {
        var bootstrap = JsonUtil.ToDictionary<List<string>>(repo.BootstrapJson);
        var platform = OperatingSystem.IsWindows() ? "windows" : "linux";
        if (!bootstrap.TryGetValue(platform, out var commands) || commands.Count == 0)
        {
            return;
        }

        foreach (var command in commands)
        {
            if (string.IsNullOrWhiteSpace(command))
            {
                continue;
            }

            var result = await _processRunner.RunAsync(
                BuildShellRequest(command, worktree, TimeSpan.FromMinutes(20)),
                cancellationToken: cancellationToken);

            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException($"Bootstrap command failed: {command}\n{result.StdErr}{result.StdOut}");
            }
        }
    }

    private static ProcessRequest BuildShellRequest(string command, string workingDirectory, TimeSpan timeout)
    {
        if (OperatingSystem.IsWindows())
        {
            return new ProcessRequest("cmd.exe", new[] { "/d", "/s", "/c", command }, workingDirectory, Timeout: timeout);
        }

        return new ProcessRequest("/bin/bash", new[] { "-lc", command }, workingDirectory, Timeout: timeout);
    }
}
