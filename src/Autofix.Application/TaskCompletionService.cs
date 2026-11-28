using Autofix.Domain;
using Microsoft.Extensions.Logging;

namespace Autofix.Application;

public sealed class TaskCompletionService
{
    private readonly AutofixConfig _config;
    private readonly MergeService _merge;
    private readonly ReleaseService _releases;
    private readonly ReleaseBatchService _batches;
    private readonly ILogger<TaskCompletionService> _logger;

    public TaskCompletionService(
        AutofixConfig config,
        MergeService merge,
        ReleaseService releases,
        ReleaseBatchService batches,
        ILogger<TaskCompletionService> logger)
    {
        _config = config;
        _merge = merge;
        _releases = releases;
        _batches = batches;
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
            var decision = await _merge.MergeTaskAsync(
                task.Id,
                "auto-merge",
                automatic: true,
                skipPrecheck: false,
                cancellationToken: cancellationToken);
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
            var batchWindow = ParseWindow(_config.Delivery.Publish.BatchWindow);
            if (batchWindow > TimeSpan.Zero)
            {
                var batch = await _batches.EnqueueAsync(task.Id, "test", platform, skillId, batchWindow, "auto-merge", cancellationToken);
                _logger.LogInformation(
                    "Queued task {TaskId} into release batch {BatchId} (due {DueAt}).",
                    task.Id,
                    batch.Id,
                    batch.DueAt);
                return;
            }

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

    private static TimeSpan ParseWindow(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return TimeSpan.Zero;
        }

        var text = value.Trim().ToLowerInvariant();
        if (text is "0" or "off" or "none")
        {
            return TimeSpan.Zero;
        }

        var unit = text[^1];
        var numberText = char.IsLetter(unit) ? text[..^1] : text;
        if (!int.TryParse(numberText, out var number))
        {
            return TimeSpan.Zero;
        }

        return unit switch
        {
            's' => TimeSpan.FromSeconds(number),
            'm' => TimeSpan.FromMinutes(number),
            'h' => TimeSpan.FromHours(number),
            _ => TimeSpan.Zero
        };
    }
}
