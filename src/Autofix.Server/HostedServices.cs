using Autofix.Application;
using Autofix.Domain;
using Autofix.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Autofix.Server;

public sealed class OfferExpiryService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<OfferExpiryService> _logger;

    public OfferExpiryService(IServiceScopeFactory scopeFactory, ILogger<OfferExpiryService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await using var scope = _scopeFactory.CreateAsyncScope();
                    var offers = scope.ServiceProvider.GetRequiredService<OfferService>();
                    var expired = await offers.ExpireDueAsync(stoppingToken);
                    if (expired > 0)
                    {
                        _logger.LogInformation("Expired {Count} job offer(s).", expired);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Offer expiry sweep failed.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }
}

public sealed class NotificationDispatchService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<NotificationDispatchService> _logger;

    public NotificationDispatchService(IServiceScopeFactory scopeFactory, ILogger<NotificationDispatchService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await using var scope = _scopeFactory.CreateAsyncScope();
                    var notifications = scope.ServiceProvider.GetRequiredService<NotificationService>();
                    await notifications.DispatchPendingAsync(50, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Notification dispatch failed.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }
}

public sealed class QueuedHostedService : BackgroundService
{
    private readonly IBackgroundTaskQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<QueuedHostedService> _logger;

    public QueuedHostedService(
        IBackgroundTaskQueue queue,
        IServiceScopeFactory scopeFactory,
        ILogger<QueuedHostedService> logger)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var work in _queue.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await using var scope = _scopeFactory.CreateAsyncScope();
                    await work(scope.ServiceProvider, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Background execution failed.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }
}

public sealed class RunRecoveryService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<RunRecoveryService> _logger;

    public RunRecoveryService(IServiceScopeFactory scopeFactory, ILogger<RunRecoveryService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await using var scope = _scopeFactory.CreateAsyncScope();
                    var sp = scope.ServiceProvider;
                    var db = sp.GetRequiredService<AutofixDbContext>();
                    var clock = sp.GetRequiredService<IClock>();
                    var config = sp.GetRequiredService<AutofixConfig>();
                    var notifications = sp.GetRequiredService<NotificationService>();
                    var audit = sp.GetRequiredService<AuditService>();
                    var now = clock.UtcNow;

                    var staleRunners = await db.Runners
                        .Where(r => r.Status != Domain.RunnerStatus.Offline &&
                                    r.LastHeartbeatAt != null &&
                                    r.LastHeartbeatAt < now.AddSeconds(-90))
                        .ToListAsync(stoppingToken);
                    foreach (var runner in staleRunners)
                    {
                        runner.Status = Domain.RunnerStatus.Offline;
                        audit.Add(ActorType.System, "recovery", "runner.offline", runner.Id.ToString(), null, new { runner.Name });
                    }

                    var cutoff = now.AddMinutes(-Math.Max(10, config.Execution.MaxRunMinutes));
                    var stalledRuns = await db.Runs
                        .Include(r => r.Task)
                        .Where(r => r.Status == Domain.RunStatus.Running && r.StartedAt != null && r.StartedAt < cutoff)
                        .ToListAsync(stoppingToken);
                    foreach (var run in stalledRuns)
                    {
                        run.Status = Domain.RunStatus.Unknown;
                        run.EndedAt = now;
                        run.Summary = "Run stalled: runner heartbeat or execution timeout.";
                        if (run.Task is not null)
                        {
                            run.Task.Status = Domain.TaskLifecycleStatus.Failed;
                            run.Task.UpdatedAt = now;
                            notifications.Queue("run.stalled", null, run.Task.Title, new
                            {
                                taskId = run.Task.Id,
                                runId = run.Id,
                                maxRunMinutes = config.Execution.MaxRunMinutes
                            });
                        }

                        audit.Add(ActorType.System, "recovery", "run.stalled", run.Id.ToString(), null, new { run.Summary });
                    }

                    if (staleRunners.Count > 0 || stalledRuns.Count > 0)
                    {
                        await db.SaveChangesAsync(stoppingToken);
                        _logger.LogWarning("Recovery: {Runners} runner(s) offline, {Runs} run(s) stalled.", staleRunners.Count, stalledRuns.Count);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Run recovery sweep failed.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }
}

public sealed class RetrySchedulerService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<RetrySchedulerService> _logger;

    public RetrySchedulerService(IServiceScopeFactory scopeFactory, ILogger<RetrySchedulerService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await using var scope = _scopeFactory.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<AutofixDbContext>();
                    var offers = scope.ServiceProvider.GetRequiredService<OfferService>();
                    var now = DateTimeOffset.UtcNow;
                    var due = await db.Tasks
                        .Where(t => t.Status == TaskLifecycleStatus.Queued &&
                                    t.NextAttemptAt != null &&
                                    t.NextAttemptAt <= now)
                        .OrderBy(t => t.NextAttemptAt)
                        .Take(20)
                        .ToListAsync(stoppingToken);

                    foreach (var task in due)
                    {
                        var runnerId = await db.Runs
                            .Where(r => r.TaskId == task.Id)
                            .OrderByDescending(r => r.StartedAt ?? r.EndedAt)
                            .Select(r => r.RunnerId)
                            .FirstOrDefaultAsync(stoppingToken);
                        if (runnerId == Guid.Empty)
                        {
                            var online = await db.Runners
                                .Where(r => r.Status == RunnerStatus.Online && !r.Paused)
                                .OrderByDescending(r => r.AutoAccept)
                                .FirstOrDefaultAsync(stoppingToken);
                            runnerId = online?.Id ?? Guid.Empty;
                        }

                        if (runnerId == Guid.Empty)
                        {
                            _logger.LogInformation("Retry for task {TaskId} waits for an online runner.", task.Id);
                            continue;
                        }

                        try
                        {
                            await offers.CreateOfferAsync(task.Id, new CreateOfferRequest
                            {
                                RunnerId = runnerId
                            }, "retry-scheduler", stoppingToken);
                            task.NextAttemptAt = null;
                            await db.SaveChangesAsync(stoppingToken);
                        }
                        catch (Exception ex)
                        {
                            task.NextAttemptAt = now.AddMinutes(1);
                            await db.SaveChangesAsync(stoppingToken);
                            _logger.LogWarning(ex, "Retry offer failed for task {TaskId}; retrying in 1 minute.", task.Id);
                        }
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Retry scheduler failed.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }
}

public sealed class ReleaseBatchSchedulerService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ReleaseBatchSchedulerService> _logger;

    public ReleaseBatchSchedulerService(IServiceScopeFactory scopeFactory, ILogger<ReleaseBatchSchedulerService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await using var scope = _scopeFactory.CreateAsyncScope();
                    var batches = scope.ServiceProvider.GetRequiredService<ReleaseBatchService>();
                    var count = await batches.ProcessDueAsync(stoppingToken);
                    if (count > 0)
                    {
                        _logger.LogInformation("Prepared {Count} scheduled release batch(es).", count);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Release batch scheduler failed.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }
}

public sealed class DemoService
{
    private readonly AutofixConfig _config;
    private readonly AutofixDbContext _db;
    private readonly TaskService _tasks;
    private readonly OfferService _offers;
    private readonly IProcessRunner _processRunner;
    private readonly ILogger<DemoService> _logger;

    public DemoService(
        AutofixConfig config,
        AutofixDbContext db,
        TaskService tasks,
        OfferService offers,
        IProcessRunner processRunner,
        ILogger<DemoService> logger)
    {
        _config = config;
        _db = db;
        _tasks = tasks;
        _offers = offers;
        _processRunner = processRunner;
        _logger = logger;
    }

    public async Task<DemoRunResult> RunAsync(CancellationToken cancellationToken)
    {
        var repoConfig = _config.Repos.FirstOrDefault(r => r.Enabled)
            ?? throw new InvalidOperationException("No enabled repo in configuration.");
        await EnsureDemoRepositoryAsync(repoConfig, cancellationToken);

        var runner = await _db.Runners
            .Where(r => !r.Paused && r.Status == Domain.RunnerStatus.Online)
            .OrderByDescending(r => r.AutoAccept)
            .FirstOrDefaultAsync(cancellationToken);
        if (runner is null)
        {
            runner = new Domain.Runner
            {
                Name = "demo-runner",
                Kind = Domain.RunnerKind.Personal,
                OwnerName = "demo-owner",
                WorkspaceRoot = Path.Combine(Path.GetTempPath(), "autofix-demo-worktrees"),
                MaxSlots = 1,
                AutoAccept = true,
                AllowPublish = false,
                Status = Domain.RunnerStatus.Online,
                LastHeartbeatAt = DateTimeOffset.UtcNow
            };
            _db.Runners.Add(runner);
            await _db.SaveChangesAsync(cancellationToken);
        }

        var taskView = await _tasks.CreateFromRequirementAsync(new CreateRequirementRequest
        {
            ProjectKey = _config.Project.Key,
            Title = "Demo: add a greeting file",
            Body = "Create or update a file named demo-greeting.txt with a short greeting. Keep the change minimal.",
            Acceptance = "demo-greeting.txt exists and contains a greeting.",
            Reporter = "demo",
            Priority = 2
        }, cancellationToken);

        var offer = await _offers.CreateOfferAsync(taskView.Id, new CreateOfferRequest
        {
            RunnerId = runner.Id,
            UserId = runner.OwnerUserId,
            TtlMinutes = 30
        }, "demo", cancellationToken);

        var run = await _offers.AcceptAsync(offer.Id, runner.OwnerUserId, "demo", cancellationToken);
        _logger.LogInformation("Demo started: task {TaskId}, offer {OfferId}, run {RunId}.", taskView.Id, offer.Id, run.Id);
        return new DemoRunResult(taskView.Id, offer.Id, run.Id);
    }

    private async Task EnsureDemoRepositoryAsync(RepoConfig repo, CancellationToken cancellationToken)
    {
        if (Directory.Exists(repo.Path) && Directory.Exists(Path.Combine(repo.Path, ".git")))
        {
            return;
        }

        Directory.CreateDirectory(repo.Path);
        await RunGitAsync(repo.Path, cancellationToken, "init", "-b", repo.DefaultBranch);
        await File.WriteAllTextAsync(Path.Combine(repo.Path, "README.md"), "# Autofix demo repository\n", cancellationToken);
        await RunGitAsync(repo.Path, cancellationToken, "add", "-A");
        await RunGitAsync(repo.Path, cancellationToken, "-c", "user.name=Autofix Demo", "-c", "user.email=demo@local", "commit", "-m", "chore: initialize demo repo");
        _logger.LogInformation("Created demo repository at {Path}.", repo.Path);
    }

    private async Task RunGitAsync(string workingDirectory, CancellationToken cancellationToken, params string[] arguments)
    {
        var result = await _processRunner.RunAsync(
            new ProcessRequest("git", arguments, workingDirectory, Timeout: TimeSpan.FromMinutes(2)),
            cancellationToken: cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {result.StdErr}{result.StdOut}");
        }
    }
}

public sealed record DemoRunResult(Guid TaskId, Guid OfferId, Guid RunId);
