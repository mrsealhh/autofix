using Autofix.Domain;
using Microsoft.Extensions.Logging;

namespace Autofix.Application;

public sealed class TaskCompletionService
{
    private readonly AutofixConfig _config;
    private readonly MergeService _merge;
    private readonly ReleaseService _releases;
    private readonly ILogger<TaskCompletionService> _logger;

    public TaskCompletionService(
        AutofixConfig config,
        MergeService merge,
        ReleaseService releases,
        ILogger<TaskCompletionService> logger)
    {
        _config = config;
        _merge = merge;
        _releases = releases;
        _logger = logger;
    }

    public async Task CompleteAfterReviewAsync(
        WorkTask task,
        IReadOnlyCollection<TaskRepo> taskRepos,
        CancellationToken cancellationToken = default)
    {
        if (!_config.Delivery.Merge.Mode.StartsWith("auto", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            var decision = await _merge.MergeTaskAsync(task.Id, "auto-merge", automatic: true, cancellationToken);
            if (!decision.Allowed)
            {
                _logger.LogInformation(
                    "Auto-merge skipped for task {TaskId}: {Reasons}.",
                    task.Id,
                    string.Join("; ", decision.Reasons.Concat(decision.Blockers)));
                return;
            }

            if (!_config.Delivery.Publish.Mode.StartsWith("auto", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(_config.Publish.Mode, "assisted", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var skillId = taskRepos
                .Select(tr => tr.Repo?.PublishPipelineId)
                .FirstOrDefault(id => !string.IsNullOrWhiteSpace(id))
                ?? _config.Publish.DefaultSkill;
            var platform = OperatingSystem.IsWindows() ? "windows" : "linux";
            var order = await _releases.PrepareAsync(task.Id, new PrepareReleaseRequest
            {
                Env = "test",
                Platform = platform,
                SkillId = skillId
            }, "system", cancellationToken);
            _logger.LogInformation("Auto-prepared publish order {OrderId} for task {TaskId}.", order.OrderId, task.Id);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Auto-merge/release preparation failed for task {TaskId}; leaving it for human action.", task.Id);
        }
    }
}
