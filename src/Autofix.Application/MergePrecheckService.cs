using Autofix.Domain;
using Microsoft.Extensions.Logging;

namespace Autofix.Application;

public sealed record MergePrecheckResult(bool Passed, string? CommitSha, string? Error)
{
    public static MergePrecheckResult Ok(string commitSha) => new(true, commitSha, null);

    public static MergePrecheckResult Fail(string error) => new(false, null, error);
}

public sealed class MergePrecheckService
{
    private readonly IGitService _git;
    private readonly IProcessRunner _processRunner;
    private readonly ILogger<MergePrecheckService> _logger;

    public MergePrecheckService(IGitService git, IProcessRunner processRunner, ILogger<MergePrecheckService> logger)
    {
        _git = git;
        _processRunner = processRunner;
        _logger = logger;
    }

    public async Task<MergePrecheckResult> RunLocalAsync(
        TaskRepo taskRepo,
        Repo repo,
        RepoConfig repoConfig,
        Module? module,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(taskRepo.WorktreePath) || !Directory.Exists(taskRepo.WorktreePath))
        {
            _logger.LogWarning("Merge precheck skipped: worktree for {Repo} is not local.", repo.ConfigId);
            return MergePrecheckResult.Fail("merge precheck requires a local worktree");
        }

        try
        {
            await _git.FetchAsync(repo.Path, repo.Remote, cancellationToken);
            if (!await _git.RebaseAsync(taskRepo.WorktreePath, $"origin/{repo.DefaultBranch}", cancellationToken))
            {
                _logger.LogWarning("Merge precheck failed: rebase conflict for {Repo}.", repo.ConfigId);
                return MergePrecheckResult.Fail("rebase conflict");
            }

            foreach (var verify in VerificationPlanBuilder.Resolve(repoConfig, module, OperatingSystem.IsWindows() ? "windows" : "linux"))
            {
                var request = OperatingSystem.IsWindows()
                    ? new ProcessRequest("cmd.exe", new[] { "/d", "/s", "/c", verify.Command }, taskRepo.WorktreePath, Timeout: TimeSpan.FromMinutes(20))
                    : new ProcessRequest("/bin/bash", new[] { "-lc", verify.Command }, taskRepo.WorktreePath, Timeout: TimeSpan.FromMinutes(20));
                var result = await _processRunner.RunAsync(request, cancellationToken: cancellationToken);
                if (result.ExitCode != 0 || result.TimedOut)
                {
                    _logger.LogWarning("Merge precheck failed: {Command} for {Repo}.", verify.Command, repo.ConfigId);
                    return MergePrecheckResult.Fail($"verification failed: {verify.Command}");
                }
            }

            // Only rewrite the remote branch once the rebased tree verified.
            await _git.ForcePushAsync(taskRepo.WorktreePath, repo.Remote, taskRepo.Branch, cancellationToken);
            var sha = await _git.GetHeadShaAsync(taskRepo.WorktreePath, cancellationToken);
            return MergePrecheckResult.Ok(sha);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Merge precheck failed for {Repo}.", repo.ConfigId);
            return MergePrecheckResult.Fail(ex.Message);
        }
    }
}
