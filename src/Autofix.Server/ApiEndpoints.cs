using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Autofix.Application;
using Autofix.Domain;
using Autofix.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Autofix.Server;

public static class ApiEndpoints
{
    public static void MapAutofixApi(this WebApplication app)
    {
        app.MapGet("/healthz", async (AutofixDbContext db) =>
        {
            var ok = await db.Database.CanConnectAsync();
            return ok
                ? Results.Ok(new { status = "ok", utc = DateTimeOffset.UtcNow })
                : Results.Json(new { status = "degraded", utc = DateTimeOffset.UtcNow }, statusCode: 503);
        });

        app.MapGet("/metrics", async (
            AutofixDbContext db,
            EventStreamService stream,
            CancellationToken ct) =>
        {
            var taskCounts = await db.Tasks
                .GroupBy(t => t.Status)
                .Select(g => new { Status = g.Key, Count = g.Count() })
                .ToListAsync(ct);
            var offers = await db.JobOffers.CountAsync(o => o.Status == JobOfferStatus.Offered, ct);
            var runsRunning = await db.Runs.CountAsync(r => r.Status == RunStatus.Running, ct);
            var runnersOnline = await db.Runners.CountAsync(r => r.Status == RunnerStatus.Online, ct);
            var ordersReady = await db.PublishOrders.CountAsync(o => o.Status == PublishOrderStatus.Ready, ct);
            var batchesPending = await db.ScheduledReleases.CountAsync(s => s.Status == ScheduledReleaseStatus.Pending, ct);
            var needsInput = taskCounts.FirstOrDefault(t => t.Status == TaskLifecycleStatus.NeedsInput)?.Count ?? 0;

            var lines = new List<string>
            {
                "# HELP autofix_tasks Tasks by lifecycle status.",
                "# TYPE autofix_tasks gauge",
                "# HELP autofix_offers_open Open job offers.",
                "# TYPE autofix_offers_open gauge",
                $"autofix_offers_open {offers}",
                "# HELP autofix_runs_running Running runs.",
                "# TYPE autofix_runs_running gauge",
                $"autofix_runs_running {runsRunning}",
                "# HELP autofix_runners_online Online runners.",
                "# TYPE autofix_runners_online gauge",
                $"autofix_runners_online {runnersOnline}",
                "# HELP autofix_publish_orders_ready Ready publish orders.",
                "# TYPE autofix_publish_orders_ready gauge",
                $"autofix_publish_orders_ready {ordersReady}",
                "# HELP autofix_publish_batches_pending Pending release batches.",
                "# TYPE autofix_publish_batches_pending gauge",
                $"autofix_publish_batches_pending {batchesPending}",
                "# HELP autofix_tasks_needs_input Tasks waiting for human input.",
                "# TYPE autofix_tasks_needs_input gauge",
                $"autofix_tasks_needs_input {needsInput}",
                "# HELP autofix_sse_subscribers Active SSE subscribers.",
                "# TYPE autofix_sse_subscribers gauge",
                $"autofix_sse_subscribers {stream.SubscriberCount}"
            };
            lines.InsertRange(2, taskCounts.Select(t => $"autofix_tasks{{status=\"{t.Status}\"}} {t.Count}"));

            return Results.Text(string.Join('\n', lines) + "\n", "text/plain; version=0.0.4");
        });

        app.MapGet("/api/me", (HttpContext http) =>
        {
            var user = http.Items["autofix.user"] as AutofixUser
                ?? new AutofixUser("anonymous", string.Empty, "Admin");
            return Results.Ok(user);
        });

        app.MapGet("/api/events", async (HttpContext context, EventStreamService stream, CancellationToken ct) =>
        {
            context.Response.Headers["Content-Type"] = "text/event-stream";
            context.Response.Headers["Cache-Control"] = "no-cache";
            context.Response.Headers["X-Accel-Buffering"] = "no";

            var (id, reader) = stream.Subscribe();
            try
            {
                await context.Response.WriteAsync(": connected\n\n", ct);
                await context.Response.Body.FlushAsync(ct);

                while (!ct.IsCancellationRequested)
                {
                    using var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    heartbeat.CancelAfter(TimeSpan.FromSeconds(15));
                    try
                    {
                        if (!await reader.WaitToReadAsync(heartbeat.Token))
                        {
                            break;
                        }

                        while (reader.TryRead(out var evt))
                        {
                            await context.Response.WriteAsync($"id: {evt.Id}\nevent: {evt.Type}\ndata: {evt.Data}\n\n", ct);
                        }

                        await context.Response.Body.FlushAsync(ct);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        await context.Response.WriteAsync(": ping\n\n", ct);
                        await context.Response.Body.FlushAsync(ct);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Client disconnected.
            }
            finally
            {
                stream.Unsubscribe(id);
            }
        });

        app.MapGet("/api/config", (AutofixConfig config) => Results.Ok(new
        {
            project = new { config.Project.Key, config.Project.Name },
            repos = config.Repos.Select(r => new { r.Id, r.Role, r.Stack, r.Path, r.DefaultBranch, r.Enabled }),
            agents = new { config.Agents.UseFake, config.Agents.DefaultAgent, config.Agents.DefaultModel },
            server = new { config.Server.ExecutionMode, config.Server.PublicBaseUrl }
        }));

        app.MapGet("/api/projects", async (AutofixDbContext db, CancellationToken ct) =>
        {
            var projects = await db.Projects
                .Include(p => p.Repos)
                .ThenInclude(r => r.Modules)
                .ToListAsync(ct);

            return Results.Ok(projects.Select(project => new ProjectView
            {
                Id = project.Id,
                Key = project.Key,
                Name = project.Name,
                Repos = project.Repos.Select(repo => new RepoView
                {
                    Id = repo.Id,
                    Name = repo.ConfigId,
                    Role = repo.Role.ToString(),
                    Stack = repo.Stack,
                    Path = repo.Path,
                    DefaultBranch = repo.DefaultBranch,
                    Modules = repo.Modules.Select(module => new ModuleView
                    {
                        Id = module.Id,
                        Name = module.Name,
                        Paths = JsonUtil.ToList(module.PathGlobsJson),
                        Owners = JsonUtil.ToList(module.OwnersJson)
                    }).ToList()
                }).ToList()
            }).ToList());
        });

        app.MapPost("/api/requirements", async (
            CreateRequirementRequest request,
            HttpContext http,
            TaskService tasks,
            CancellationToken ct) =>
        {
            var forbidden = RequireRole(http, "Admin", "Maintainer", "Developer");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var task = await tasks.CreateFromRequirementAsync(request, ct);
            return Results.Created($"/api/tasks/{task.Id}", task);
        });

        app.MapGet("/api/tasks", async (
            string? status,
            string? project,
            int? limit,
            int? offset,
            TaskService tasks,
            CancellationToken ct) =>
        {
            return Results.Ok(await tasks.ListAsync(status, project, limit ?? 100, offset ?? 0, ct));
        });

        app.MapGet("/api/tasks/{id:guid}/events", async (
            Guid id,
            Guid? runId,
            int? limit,
            int? offset,
            TaskService tasks,
            CancellationToken ct) =>
        {
            return Results.Ok(await tasks.GetEventsAsync(id, runId, limit ?? 100, offset ?? 0, ct));
        });

        app.MapGet("/api/tasks/{id:guid}/diff/{taskRepoId:guid}", async (
            Guid id,
            Guid taskRepoId,
            AutofixDbContext db,
            CancellationToken ct) =>
        {
            var taskRepo = await db.TaskRepos
                .AsNoTracking()
                .FirstOrDefaultAsync(tr => tr.Id == taskRepoId && tr.TaskId == id, ct);
            if (taskRepo is null)
            {
                return Results.NotFound();
            }

            var change = await db.ChangeSets
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.TaskRepoId == taskRepoId, ct);
            var diffText = change?.DiffText ?? string.Empty;
            return Results.Ok(new
            {
                taskRepoId,
                commitSha = change?.CommitSha,
                files = JsonUtil.ToList(change?.FilesJson),
                diffStat = change?.DiffStat ?? string.Empty,
                diffText,
                truncated = diffText.EndsWith("… diff truncated …", StringComparison.Ordinal)
            });
        });

        app.MapGet("/api/tasks/{id:guid}", async (Guid id, TaskService tasks, CancellationToken ct) =>
        {
            var task = await tasks.GetAsync(id, ct);
            return task is null ? Results.NotFound() : Results.Ok(task);
        });

        app.MapPost("/api/tasks/{id:guid}/answer", async (
            Guid id,
            AnswerRequest request,
            HttpContext http,
            AnswerService answers,
            CancellationToken ct) =>
        {
            var forbidden = RequireRole(http, "Admin", "Maintainer", "Developer");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var offer = await answers.AnswerAsync(id, request, GetActor(http), ct);
            return Results.Ok(offer);
        });

        app.MapPost("/api/tasks/{id:guid}/offer", async (
            Guid id,
            CreateOfferRequest request,
            HttpContext http,
            OfferService offers,
            CancellationToken ct) =>
        {
            var actor = GetActor(http);
            var offer = await offers.CreateOfferAsync(id, request, actor, ct);
            return Results.Ok(offer);
        });

        app.MapGet("/api/offers", async (
            Guid? userId,
            JobOfferStatus? status,
            int? limit,
            OfferService offers,
            CancellationToken ct) =>
        {
            return Results.Ok(await offers.ListAsync(userId, status, limit ?? 100, ct));
        });

        app.MapPost("/api/offers/{id:guid}/accept", async (
            Guid id,
            AcceptOfferBody? body,
            HttpContext http,
            OfferService offers,
            CancellationToken ct) =>
        {
            var forbidden = RequireRole(http, "Admin", "Maintainer", "Developer");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var actor = GetActor(http);
            var run = await offers.AcceptAsync(id, body?.UserId, actor, ct);
            return Results.Ok(run);
        });

        app.MapPost("/api/offers/{id:guid}/decline", async (
            Guid id,
            DeclineOfferBody body,
            HttpContext http,
            OfferService offers,
            CancellationToken ct) =>
        {
            var actor = GetActor(http);
            var offer = await offers.DeclineAsync(id, body.Reason ?? "declined", body.UserId, actor, ct);
            return Results.Ok(offer);
        });

        app.MapPost("/api/runners/register", async (
            RegisterRunnerRequest request,
            AutofixDbContext db,
            IClock clock,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                return Results.BadRequest(new { error = "name is required" });
            }

            var runner = await db.Runners.FirstOrDefaultAsync(r => r.Name == request.Name, ct);
            if (runner is null)
            {
                runner = new Runner { Name = request.Name };
                db.Runners.Add(runner);
            }

            runner.Kind = request.Kind;
            runner.OwnerUserId = request.OwnerUserId;
            runner.OwnerName = request.OwnerName;
            runner.Platform = request.Platform;
            runner.LabelsJson = JsonUtil.Serialize(request.Labels);
            runner.WorkspaceRoot = request.WorkspaceRoot;
            runner.MaxSlots = Math.Max(1, request.MaxSlots);
            runner.AllowPublish = request.AllowPublish;
            runner.AutoAccept = request.AutoAccept;
            runner.Version = request.Version;
            runner.Status = RunnerStatus.Online;
            runner.LastHeartbeatAt = clock.UtcNow;

            await db.SaveChangesAsync(ct);
            return Results.Ok(ToRunnerView(runner));
        });

        app.MapPost("/api/runners/{id:guid}/heartbeat", async (
            Guid id,
            RunnerHeartbeatRequest? request,
            AutofixDbContext db,
            IClock clock,
            CancellationToken ct) =>
        {
            var runner = await db.Runners.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (runner is null)
            {
                return Results.NotFound();
            }

            runner.Status = request?.Status ?? RunnerStatus.Online;
            runner.LastHeartbeatAt = clock.UtcNow;
            if (!string.IsNullOrWhiteSpace(request?.Version))
            {
                runner.Version = request.Version!;
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(ToRunnerView(runner));
        });

        app.MapGet("/api/runners", async (AutofixDbContext db, CancellationToken ct) =>
        {
            var runners = await db.Runners.OrderBy(r => r.Name).ToListAsync(ct);
            return Results.Ok(runners.Select(ToRunnerView).ToList());
        });

        app.MapPost("/api/runs/{id:guid}/events", async (
            Guid id,
            ReportEventRequest request,
            AutofixDbContext db,
            IClock clock,
            CancellationToken ct) =>
        {
            var runExists = await db.Runs.AnyAsync(r => r.Id == id, ct);
            if (!runExists)
            {
                return Results.NotFound();
            }

            var nextSeq = request.Seq > 0
                ? request.Seq
                : (await db.AgentEvents.Where(e => e.RunId == id).MaxAsync(e => (long?)e.Seq, ct) ?? 0) + 1;

            db.AgentEvents.Add(new AgentEvent
            {
                RunId = id,
                Seq = nextSeq,
                Type = request.Type,
                PayloadJson = request.PayloadJson,
                CreatedAt = clock.UtcNow
            });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { seq = nextSeq });
        });

        app.MapPost("/api/runners/{id:guid}/jobs/claim", async (
            Guid id,
            RunnerJobService jobs,
            CancellationToken ct) =>
        {
            var job = await jobs.ClaimAsync(id, ct);
            return job is null ? Results.NoContent() : Results.Ok(job);
        });

        app.MapPost("/api/runs/{id:guid}/events/batch", async (
            Guid id,
            List<ReportEventRequest> events,
            AutofixDbContext db,
            IClock clock,
            CancellationToken ct) =>
        {
            if (!await db.Runs.AnyAsync(r => r.Id == id, ct))
            {
                return Results.NotFound();
            }

            var existing = await db.AgentEvents
                .Where(e => e.RunId == id)
                .Select(e => e.Seq)
                .ToListAsync(ct);
            var used = existing.ToHashSet();
            var next = existing.Count == 0 ? 0 : existing.Max();

            var added = 0;
            foreach (var request in events.OrderBy(e => e.Seq))
            {
                var seq = request.Seq > 0 ? request.Seq : ++next;
                if (!used.Add(seq))
                {
                    continue;
                }

                db.AgentEvents.Add(new AgentEvent
                {
                    RunId = id,
                    Seq = seq,
                    Type = request.Type,
                    PayloadJson = request.PayloadJson,
                    CreatedAt = clock.UtcNow
                });
                added++;
            }

            if (added > 0)
            {
                await db.SaveChangesAsync(ct);
            }

            return Results.Ok(new { added });
        });

        app.MapPost("/api/runs/{id:guid}/complete", async (
            Guid id,
            RunnerJobResultRequest request,
            HttpContext http,
            RunnerJobService jobs,
            CancellationToken ct) =>
        {
            var summary = await jobs.CompleteAsync(id, request, GetActor(http), ct);
            return Results.Ok(summary);
        });

        app.MapPost("/api/runs/{id:guid}/result", async (
            Guid id,
            ReportRunResultRequest request,
            AutofixDbContext db,
            IClock clock,
            CancellationToken ct) =>
        {
            var run = await db.Runs.Include(r => r.Task).FirstOrDefaultAsync(r => r.Id == id, ct);
            if (run is null)
            {
                return Results.NotFound();
            }

            run.Status = request.Status;
            run.ExitCode = request.ExitCode;
            run.Summary = request.Summary;
            run.ResultJson = request.ResultJson;
            run.InputTokens = request.InputTokens;
            run.OutputTokens = request.OutputTokens;
            run.CostUsd = request.CostUsd;
            run.EndedAt = clock.UtcNow;

            if (run.Task is not null)
            {
                run.Task.Status = request.Status == RunStatus.Succeeded
                    ? TaskLifecycleStatus.Review
                    : TaskLifecycleStatus.Failed;
                run.Task.UpdatedAt = clock.UtcNow;
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { run.Id, run.Status });
        });

        app.MapGet("/api/notifications", async (
            Guid? userId,
            int? limit,
            NotificationService notifications,
            CancellationToken ct) =>
        {
            return Results.Ok(await notifications.ListAsync(userId, limit ?? 100, ct));
        });

        app.MapGet("/api/tasks/{id:guid}/merge-policy", async (
            Guid id,
            MergePolicyService policy,
            CancellationToken ct) =>
        {
            return Results.Ok(await policy.EvaluateAsync(id, ct));
        });

        app.MapPost("/api/tasks/{id:guid}/merge", async (
            Guid id,
            MergeService merge,
            HttpContext http,
            CancellationToken ct) =>
        {
            var forbidden = RequireRole(http, "Admin", "Maintainer");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var decision = await merge.MergeTaskAsync(
                id,
                GetActor(http),
                automatic: false,
                skipPrecheck: false,
                cancellationToken: ct);
            return decision.Allowed ? Results.Ok(decision) : Results.BadRequest(decision);
        });

        app.MapPost("/api/tasks/{id:guid}/release", async (
            Guid id,
            PrepareReleaseRequest request,
            HttpContext http,
            ReleaseService releases,
            CancellationToken ct) =>
        {
            var forbidden = RequireRole(http, "Admin", "Maintainer", "Developer");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var order = await releases.PrepareAsync(id, request, GetActor(http), ct);
            return Results.Ok(order);
        });

        app.MapGet("/api/publish-batches", async (
            int? limit,
            ReleaseBatchService batches,
            CancellationToken ct) =>
        {
            return Results.Ok(await batches.ListAsync(limit ?? 100, ct));
        });

        app.MapGet("/api/publish-orders", async (
            int? limit,
            ReleaseService releases,
            CancellationToken ct) =>
        {
            return Results.Ok(await releases.ListAsync(limit ?? 100, ct));
        });

        app.MapGet("/api/publish-orders/{id:guid}", async (
            Guid id,
            ReleaseService releases,
            CancellationToken ct) =>
        {
            var order = await releases.GetAsync(id, ct);
            return order is null ? Results.NotFound() : Results.Ok(order);
        });

        app.MapPost("/api/publish-orders/{id:guid}/approve", async (
            Guid id,
            HttpContext http,
            ReleaseService releases,
            CancellationToken ct) =>
        {
            var forbidden = RequireRole(http, "Admin", "Maintainer");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var order = await releases.ApproveAsync(id, GetActor(http), ct);
            return Results.Ok(order);
        });

        app.MapPost("/api/publish-orders/{id:guid}/result", async (
            Guid id,
            ExecutePublishOrderRequest request,
            HttpContext http,
            ReleaseService releases,
            CancellationToken ct) =>
        {
            var forbidden = RequireRole(http, "Admin", "Maintainer", "Developer");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var order = await releases.MarkExecutedAsync(id, request, GetActor(http), ct);
            return Results.Ok(order);
        });

        app.MapPost("/api/publish-orders/{id:guid}/rollback", async (
            Guid id,
            ExecutePublishOrderRequest request,
            HttpContext http,
            ReleaseService releases,
            CancellationToken ct) =>
        {
            var forbidden = RequireRole(http, "Admin", "Maintainer", "Developer");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var order = await releases.MarkRolledBackAsync(id, request, GetActor(http), ct);
            return Results.Ok(order);
        });

        app.MapPost("/api/demo/run", async (DemoService demo, CancellationToken ct) =>
        {
            var result = await demo.RunAsync(ct);
            return Results.Ok(result);
        });

        app.MapPost("/api/hooks/gitlab", async (
            HttpContext http,
            AutofixDbContext db,
            AutofixConfig config,
            ISecretStore secrets,
            NotificationService notifications,
            AuditService audit,
            IClock clock,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            using var reader = new StreamReader(http.Request.Body);
            var body = await reader.ReadToEndAsync(ct);
            var logger = loggerFactory.CreateLogger("GitLabWebhook");

            if (config.Scm.Providers.TryGetValue("gitlab", out var provider) &&
                !string.IsNullOrWhiteSpace(provider.WebhookSecretRef))
            {
                var expected = secrets.Get(provider.WebhookSecretRef);
                var provided = http.Request.Headers["X-Gitlab-Token"].FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(expected) && !FixedTimeEquals(expected, provided))
                {
                    logger.LogWarning("GitLab webhook rejected: invalid token.");
                    return Results.Unauthorized();
                }
            }

            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var kind = root.TryGetProperty("object_kind", out var kindNode) ? kindNode.GetString() : null;
            if (!string.Equals(kind, "merge_request", StringComparison.OrdinalIgnoreCase))
            {
                return Results.Ok(new { received = true, ignored = kind ?? "unknown" });
            }

            if (!root.TryGetProperty("object_attributes", out var attributes) ||
                !attributes.TryGetProperty("iid", out var iidNode))
            {
                return Results.Ok(new { received = true, ignored = "missing merge_request attributes" });
            }

            var iid = iidNode.GetInt32();
            var state = attributes.TryGetProperty("state", out var stateNode) ? stateNode.GetString() : null;
            var action = attributes.TryGetProperty("action", out var actionNode) ? actionNode.GetString() : null;

            var pullRequest = await db.PullRequests
                .FirstOrDefaultAsync(p => p.Provider == "gitlab" && p.Number == iid, ct);
            if (pullRequest is null)
            {
                logger.LogInformation("GitLab webhook for unknown MR !{Iid}.", iid);
                return Results.Ok(new { received = true, ignored = "unknown merge request" });
            }

            pullRequest.State = state ?? action ?? pullRequest.State;
            if (string.Equals(state, "merged", StringComparison.OrdinalIgnoreCase))
            {
                var taskRepo = await db.TaskRepos.FirstOrDefaultAsync(tr => tr.Id == pullRequest.TaskRepoId, ct);
                if (taskRepo is not null)
                {
                    taskRepo.Status = TaskRepoStatus.Merged;
                    var task = await db.Tasks
                        .Include(t => t.TaskRepos)
                        .FirstOrDefaultAsync(t => t.Id == taskRepo.TaskId, ct);
                    if (task is not null && task.TaskRepos.All(tr => tr.Status == TaskRepoStatus.Merged))
                    {
                        if (TaskLifecycle.CanTransition(task.Status, TaskLifecycleStatus.Merged))
                        {
                            task.Status = TaskLifecycleStatus.Merged;
                            task.UpdatedAt = clock.UtcNow;
                        }

                        notifications.Queue("task.merged", null, task.Title, new
                        {
                            taskId = task.Id,
                            source = "gitlab-webhook",
                            mergeRequest = iid
                        });
                    }

                    audit.Add(ActorType.System, "gitlab-webhook", "mr.merged", pullRequest.Id.ToString(), null, new
                    {
                        iid,
                        taskRepoId = taskRepo.Id,
                        taskId = taskRepo.TaskId
                    });
                }
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { received = true, iid, state });
        });

        app.MapPost("/api/hooks/github", async (
            HttpContext http,
            AutofixConfig config,
            ISecretStore secrets,
            ScmWebhookService webhooks,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            using var reader = new StreamReader(http.Request.Body);
            var body = await reader.ReadToEndAsync(ct);
            var logger = loggerFactory.CreateLogger("GitHubWebhook");

            if (config.Scm.Providers.TryGetValue("github", out var provider) &&
                !string.IsNullOrWhiteSpace(provider.WebhookSecretRef))
            {
                var secret = secrets.Get(provider.WebhookSecretRef);
                var signature = http.Request.Headers["X-Hub-Signature-256"].FirstOrDefault();
                if (string.IsNullOrWhiteSpace(secret) || !VerifyGitHubSignature(body, signature, secret))
                {
                    logger.LogWarning("GitHub webhook rejected: invalid signature.");
                    return Results.Unauthorized();
                }
            }

            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (!root.TryGetProperty("pull_request", out var pullRequest) ||
                !pullRequest.TryGetProperty("number", out var numberNode))
            {
                return Results.Ok(new { received = true, ignored = "missing pull_request" });
            }

            var number = numberNode.GetInt32();
            var merged = pullRequest.TryGetProperty("merged", out var mergedNode) &&
                         mergedNode.ValueKind == JsonValueKind.True;
            var state = merged
                ? "merged"
                : (pullRequest.TryGetProperty("state", out var stateNode) ? stateNode.GetString() : null);

            await webhooks.HandleReviewAsync("github", number, state, ct);
            return Results.Ok(new { received = true, number, state });
        });

        app.MapPost("/api/hooks/gitee", async (
            HttpContext http,
            AutofixConfig config,
            ISecretStore secrets,
            ScmWebhookService webhooks,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            using var reader = new StreamReader(http.Request.Body);
            var body = await reader.ReadToEndAsync(ct);
            var logger = loggerFactory.CreateLogger("GiteeWebhook");

            if (config.Scm.Providers.TryGetValue("gitee", out var provider) &&
                !string.IsNullOrWhiteSpace(provider.WebhookSecretRef))
            {
                var secret = secrets.Get(provider.WebhookSecretRef);
                var token = http.Request.Headers["X-Gitee-Token"].FirstOrDefault();
                if (string.IsNullOrWhiteSpace(secret) || !FixedTimeEquals(secret, token))
                {
                    logger.LogWarning("Gitee webhook rejected: invalid token.");
                    return Results.Unauthorized();
                }
            }

            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var attributes = root.TryGetProperty("object_attributes", out var objectAttributes)
                ? objectAttributes
                : root;
            var number = attributes.TryGetProperty("iid", out var iidNode) && iidNode.ValueKind == JsonValueKind.Number
                ? iidNode.GetInt32()
                : (root.TryGetProperty("number", out var numberNode) && numberNode.ValueKind == JsonValueKind.Number
                    ? numberNode.GetInt32()
                    : 0);
            if (number == 0)
            {
                return Results.Ok(new { received = true, ignored = "missing pull request number" });
            }

            var state = attributes.TryGetProperty("state", out var stateNode)
                ? stateNode.GetString()
                : (root.TryGetProperty("state", out var rootState) ? rootState.GetString() : null);
            await webhooks.HandleReviewAsync("gitee", number, state, ct);
            return Results.Ok(new { received = true, number, state });
        });
    }

    private static string GetActor(HttpContext http)
    {
        if (http.Items["autofix.user"] is AutofixUser user)
        {
            return user.Name;
        }

        return http.Request.Headers["X-Autofix-Actor"].FirstOrDefault()
            ?? http.User?.Identity?.Name
            ?? "api";
    }

    private static IResult? RequireRole(HttpContext http, params string[] roles)
    {
        if (http.Items["autofix.user"] is not AutofixUser user)
        {
            return null;
        }

        return roles.Any(role => string.Equals(role, user.Role, StringComparison.OrdinalIgnoreCase))
            ? null
            : Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    private static bool VerifyGitHubSignature(string body, string? signature, string secret)
    {
        if (string.IsNullOrWhiteSpace(signature) ||
            !signature.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var expected = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
        return FixedTimeEquals(expected, signature["sha256=".Length..].ToLowerInvariant());
    }

    private static bool FixedTimeEquals(string expected, string? provided)
    {
        if (provided is null)
        {
            return false;
        }

        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var providedBytes = Encoding.UTF8.GetBytes(provided);
        return expectedBytes.Length == providedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    private static RunnerView ToRunnerView(Runner runner)
    {
        return new RunnerView
        {
            Id = runner.Id,
            Name = runner.Name,
            Kind = runner.Kind,
            OwnerName = runner.OwnerName,
            Platform = runner.Platform,
            Status = runner.Status,
            LastHeartbeatAt = runner.LastHeartbeatAt,
            WorkspaceRoot = runner.WorkspaceRoot,
            MaxSlots = runner.MaxSlots,
            AllowPublish = runner.AllowPublish,
            AutoAccept = runner.AutoAccept,
            Paused = runner.Paused
        };
    }
}

public sealed class AcceptOfferBody
{
    public Guid? UserId { get; set; }
}

public sealed class DeclineOfferBody
{
    public Guid? UserId { get; set; }
    public string? Reason { get; set; }
}
