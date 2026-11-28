using System.Net.Http.Json;
using System.Text.Json;
using Autofix.Application;
using Autofix.Domain;
using Autofix.Infrastructure;

var command = args.FirstOrDefault() ?? "help";
var server = GetOption(args, "--server") ?? "http://localhost:5080";
var token = GetOption(args, "--token") ?? Environment.GetEnvironmentVariable("AUTOFIX_API_TOKEN");

switch (command)
{
    case "demo":
        await RunDemoAsync(server, token);
        break;
    case "task":
        await RunTaskCommandAsync(args.Skip(1).ToArray(), server, token);
        break;
    case "offer":
        await RunOfferCommandAsync(args.Skip(1).ToArray(), server, token);
        break;
    case "runner":
        await RunRunnerCommandAsync(args.Skip(1).ToArray(), server, token);
        break;
    case "publish":
        await RunPublishCommandAsync(args.Skip(1).ToArray(), server, token);
        break;
    case "workspace":
        await RunWorkspaceCommandAsync(args.Skip(1).ToArray());
        break;
    case "gitlab":
        await RunGitLabDoctorAsync(args.Skip(1).ToArray());
        break;
    case "config":
        ShowConfig();
        break;
    default:
        PrintHelp();
        break;
}

static async Task RunDemoAsync(string server, string? token)
{
    using var http = CreateClient(server, token);
    Console.WriteLine($"Starting demo against {server} ...");
    using var response = await http.PostAsJsonAsync("/api/demo/run", new { });
    var body = await response.Content.ReadAsStringAsync();
    if (!response.IsSuccessStatusCode)
    {
        Console.WriteLine($"Demo failed: {(int)response.StatusCode} {body}");
        Console.WriteLine("Is the server running? dotnet run --project src/Autofix.Server");
        return;
    }

    using var document = JsonDocument.Parse(body);
    if (!document.RootElement.TryGetProperty("taskId", out var taskIdNode) ||
        !taskIdNode.TryGetGuid(out var taskId))
    {
        Console.WriteLine($"Demo response did not contain a taskId: {body}");
        return;
    }

    Console.WriteLine($"Task {taskId} created. Waiting for the worker ...");

    var deadline = DateTimeOffset.UtcNow.AddMinutes(3);
    TaskView? last = null;
    while (DateTimeOffset.UtcNow < deadline)
    {
        var task = await http.GetFromJsonAsync<TaskView>($"/api/tasks/{taskId}", JsonUtil.Options);
        if (task is not null && (last is null || task.Status != last.Status || HasNewRun(task, last)))
        {
            PrintTask(task);
            last = task;
        }

        if (task is not null &&
            task.Status is TaskLifecycleStatus.Review
                or TaskLifecycleStatus.Merged
                or TaskLifecycleStatus.Verified
                or TaskLifecycleStatus.NeedsInput
                or TaskLifecycleStatus.Done
                or TaskLifecycleStatus.Failed
                or TaskLifecycleStatus.Cancelled)
        {
            return;
        }

        await Task.Delay(1000);
    }

    Console.WriteLine("Timed out waiting for the demo.");
}

static bool HasNewRun(TaskView task, TaskView last)
{
    return task.Runs.Count != last.Runs.Count ||
           task.Runs.Any(r => r.Events.Count > 0 && last.Runs.All(l => l.Id != r.Id));
}

static async Task RunTaskCommandAsync(string[] args, string server, string? token)
{
    using var http = CreateClient(server, token);
    var action = args.FirstOrDefault() ?? "list";
    switch (action)
    {
        case "list":
        {
            var tasks = await http.GetFromJsonAsync<List<TaskView>>("/api/tasks", JsonUtil.Options) ?? new();
            foreach (var task in tasks)
            {
                Console.WriteLine($"{task.Id}  {task.Status,-16}  {task.ProjectKey,-8}  {task.Title}");
            }

            break;
        }
        case "show":
        {
            var id = ParseGuid(args.ElementAtOrDefault(1));
            var task = await http.GetFromJsonAsync<TaskView>($"/api/tasks/{id}", JsonUtil.Options);
            if (task is null)
            {
                Console.WriteLine("Task not found.");
                return;
            }

            PrintTask(task);
            break;
        }
        case "answer":
        {
            var id = ParseGuid(args.ElementAtOrDefault(1));
            var answer = GetOption(args, "--text") ?? GetOption(args, "--answer");
            if (string.IsNullOrWhiteSpace(answer))
            {
                Console.WriteLine("Usage: autofix task answer <id> --text \"...\"");
                return;
            }

            using var response = await http.PostAsJsonAsync($"/api/tasks/{id}/answer", new { answer });
            var body = await response.Content.ReadAsStringAsync();
            Console.WriteLine(response.IsSuccessStatusCode ? body : $"Answer failed: {(int)response.StatusCode} {body}");
            break;
        }
        case "create":
        {
            var request = new CreateRequirementRequest
            {
                ProjectKey = GetOption(args, "--project"),
                Module = GetOption(args, "--module"),
                Title = GetOption(args, "--title") ?? "Untitled requirement",
                Body = GetOption(args, "--body") ?? string.Empty,
                Acceptance = GetOption(args, "--acceptance"),
                Reporter = GetOption(args, "--reporter") ?? Environment.UserName,
                Priority = int.TryParse(GetOption(args, "--priority"), out var priority) ? priority : 3
            };
            using var response = await http.PostAsJsonAsync("/api/requirements", request);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                Console.WriteLine($"Create failed: {(int)response.StatusCode} {body}");
                return;
            }

            var task = JsonSerializer.Deserialize<TaskView>(body, JsonUtil.Options);
            if (task is not null)
            {
                Console.WriteLine($"Created task {task.Id} ({task.Status}) with {task.Repos.Count} repo(s).");
            }

            break;
        }
        default:
            Console.WriteLine("Usage: autofix task list|show <id>|create --title ...");
            break;
    }
}

static async Task RunOfferCommandAsync(string[] args, string server, string? token)
{
    using var http = CreateClient(server, token);
    var action = args.FirstOrDefault() ?? "list";
    if (action == "list")
    {
        var offers = await http.GetFromJsonAsync<List<OfferView>>("/api/offers?status=Offered", JsonUtil.Options) ?? new();
        foreach (var offer in offers)
        {
            Console.WriteLine($"{offer.Id}  {offer.Status,-10}  {offer.RunnerName,-20}  {offer.TaskTitle}  expires {offer.ExpiresAt:HH:mm}");
        }

        return;
    }

    if (action == "accept")
    {
        var id = ParseGuid(args.ElementAtOrDefault(1));
        using var response = await http.PostAsJsonAsync($"/api/offers/{id}/accept", new { });
        var body = await response.Content.ReadAsStringAsync();
        Console.WriteLine(response.IsSuccessStatusCode ? $"Accepted: {body}" : $"Accept failed: {(int)response.StatusCode} {body}");
        return;
    }

    Console.WriteLine("Usage: autofix offer list|accept <id>");
}

static async Task RunRunnerCommandAsync(string[] args, string server, string? token)
{
    using var http = CreateClient(server, token);
    var action = args.FirstOrDefault() ?? "list";
    if (action == "list")
    {
        var runners = await http.GetFromJsonAsync<List<RunnerView>>("/api/runners", JsonUtil.Options) ?? new();
        foreach (var runner in runners)
        {
            Console.WriteLine($"{runner.Id}  {runner.Status,-8}  {runner.Name,-24}  {runner.OwnerName,-12}  publish={runner.AllowPublish}");
        }

        return;
    }

    if (action == "register")
    {
        var request = new RegisterRunnerRequest
        {
            Name = GetOption(args, "--name") ?? $"{Environment.MachineName.ToLowerInvariant()}-runner",
            Kind = RunnerKind.Personal,
            OwnerName = GetOption(args, "--owner") ?? Environment.UserName,
            WorkspaceRoot = GetOption(args, "--workspace") ?? Path.Combine(Path.GetTempPath(), "autofix-worktrees"),
            MaxSlots = int.TryParse(GetOption(args, "--slots"), out var slots) ? slots : 1,
            AllowPublish = HasFlag(args, "--allow-publish"),
            AutoAccept = HasFlag(args, "--auto-accept")
        };

        using var response = await http.PostAsJsonAsync("/api/runners/register", request);
        var body = await response.Content.ReadAsStringAsync();
        Console.WriteLine(response.IsSuccessStatusCode ? body : $"Register failed: {(int)response.StatusCode} {body}");
        return;
    }

    Console.WriteLine("Usage: autofix runner list|register --name ... --workspace ...");
}

static async Task RunPublishCommandAsync(string[] args, string server, string? token)
{
    using var http = CreateClient(server, token);
    var action = args.FirstOrDefault() ?? "list";

    if (action == "list")
    {
        var orders = await http.GetFromJsonAsync<List<PublishOrderView>>("/api/publish-orders", JsonUtil.Options) ?? new();
        foreach (var order in orders)
        {
            Console.WriteLine($"{order.OrderId}  {order.Status,-10}  {order.Project,-8}  {order.Env,-6}  {order.SkillId}  expires {order.ExpiresAt:yyyy-MM-dd HH:mm}");
        }

        return;
    }

    if (action == "show")
    {
        var id = ParseGuid(args.ElementAtOrDefault(1));
        var order = await http.GetFromJsonAsync<PublishOrderView>($"/api/publish-orders/{id}", JsonUtil.Options);
        Console.WriteLine(JsonSerializer.Serialize(order, new JsonSerializerOptions(JsonUtil.Options) { WriteIndented = true }));
        return;
    }

    if (action == "rollback")
    {
        var rollbackOrderPath = GetOption(args, "--order");
        if (string.IsNullOrWhiteSpace(rollbackOrderPath) || !File.Exists(rollbackOrderPath))
        {
            Console.WriteLine("--order <file> is required and must exist.");
            return;
        }

        var order = JsonSerializer.Deserialize<PublishOrderView>(await File.ReadAllTextAsync(rollbackOrderPath), JsonUtil.Options);
        if (order is null ||
            !Ed25519ReleaseSigner.VerifyWithPublicKey(order.PayloadJson, order.Signature, order.PublicKeyBase64))
        {
            Console.WriteLine("Signature verification failed. Refusing to roll back.");
            return;
        }

        using var payload = JsonDocument.Parse(order.PayloadJson);
        var skillNode = payload.RootElement.GetProperty("skill");
        var skillId = skillNode.GetProperty("id").GetString() ?? order.SkillId;
        var skillHash = skillNode.GetProperty("hash").GetString() ?? order.SkillHash;
        if (!skillNode.TryGetProperty("rollback", out var rollbackSteps) || rollbackSteps.ValueKind != JsonValueKind.Array)
        {
            Console.WriteLine("This publish order has no rollback steps.");
            return;
        }

        var config = AutofixConfigLoader.Load(GetOption(args, "--config"));
        var catalog = new SkillCatalog(config, Microsoft.Extensions.Logging.Abstractions.NullLogger<SkillCatalog>.Instance);
        var skill = catalog.Get(skillId);
        if (skill is null || !string.Equals(skill.Hash, skillHash, StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("Rollback skill is missing or its hash does not match the signed order.");
            return;
        }

        var runner = new ProcessRunner();
        var log = new System.Text.StringBuilder();
        var success = true;
        foreach (var step in rollbackSteps.EnumerateArray())
        {
            var run = step.GetProperty("run").GetString() ?? string.Empty;
            var argsList = step.TryGetProperty("args", out var argsNode) && argsNode.ValueKind == JsonValueKind.Array
                ? argsNode.EnumerateArray().Select(a => Substitute(a.GetString() ?? string.Empty, order)).ToList()
                : new List<string>();
            var runPath = Path.IsPathRooted(run) ? run : Path.Combine(skill.Directory, run);
            log.AppendLine($"$ {runPath} {string.Join(' ', argsList)}");
            var result = await runner.RunAsync(
                new ProcessRequest(runPath, argsList, skill.Directory, Timeout: TimeSpan.FromMinutes(20)),
                onStdout: line => { log.AppendLine(line); Console.WriteLine(line); return true; },
                onStderr: line => { log.AppendLine(line); Console.Error.WriteLine(line); return true; });
            if (result.ExitCode != 0 || result.TimedOut)
            {
                success = false;
                break;
            }
        }

        var logPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(rollbackOrderPath)) ?? ".", $"rollback-{order.OrderId:N}.log");
        await File.WriteAllTextAsync(logPath, log.ToString());
        var executedBy = GetOption(args, "--executed-by") ?? Environment.UserName;
        if (HasFlag(args, "--offline"))
        {
            await File.WriteAllTextAsync(rollbackOrderPath + ".rollback.result.json", JsonSerializer.Serialize(new
            {
                orderId = order.OrderId,
                executedBy,
                success,
                logRef = logPath
            }, JsonUtil.Options));
            return;
        }

        using var response = await http.PostAsJsonAsync($"/api/publish-orders/{order.OrderId}/rollback", new ExecutePublishOrderRequest
        {
            ExecutedBy = executedBy,
            Success = success,
            LogRef = logPath
        });
        Console.WriteLine(response.IsSuccessStatusCode
            ? await response.Content.ReadAsStringAsync()
            : $"Rollback report failed: {(int)response.StatusCode}");
        return;
    }

    if (action == "approve")
    {
        var id = ParseGuid(args.ElementAtOrDefault(1));
        using var response = await http.PostAsJsonAsync($"/api/publish-orders/{id}/approve", new { });
        var body = await response.Content.ReadAsStringAsync();
        Console.WriteLine(response.IsSuccessStatusCode ? body : $"Approve failed: {(int)response.StatusCode} {body}");
        return;
    }

    if (action == "prepare")
    {
        var taskId = ParseGuid(args.ElementAtOrDefault(1));
        var request = new PrepareReleaseRequest
        {
            Env = GetOption(args, "--env") ?? "test",
            Platform = GetOption(args, "--platform") ?? (OperatingSystem.IsWindows() ? "windows" : "linux"),
            SkillId = GetOption(args, "--skill") ?? "publish-demo"
        };

        using var response = await http.PostAsJsonAsync($"/api/tasks/{taskId}/release", request);
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            Console.WriteLine($"Prepare failed: {(int)response.StatusCode} {body}");
            return;
        }

        var output = GetOption(args, "--output");
        if (!string.IsNullOrWhiteSpace(output))
        {
            await File.WriteAllTextAsync(output, body);
            Console.WriteLine($"Publish order written to {Path.GetFullPath(output)}");
        }
        else
        {
            Console.WriteLine(body);
        }

        return;
    }

    if (action == "execute")
    {
        var orderPath = GetOption(args, "--order");
        if (string.IsNullOrWhiteSpace(orderPath))
        {
            Console.WriteLine("--order <file> is required.");
            return;
        }

        if (!File.Exists(orderPath))
        {
            Console.WriteLine($"Publish order file not found: {orderPath}");
            return;
        }

        var executedMarker = orderPath + ".executed";
        if (File.Exists(executedMarker) && !HasFlag(args, "--force"))
        {
            Console.WriteLine($"This order was already executed on this machine ({executedMarker}). Use --force to run again.");
            return;
        }

        PublishOrderView? order;
        try
        {
            order = JsonSerializer.Deserialize<PublishOrderView>(await File.ReadAllTextAsync(orderPath), JsonUtil.Options);
        }
        catch (JsonException ex)
        {
            Console.WriteLine($"Invalid publish order JSON: {ex.Message}");
            return;
        }

        if (order is null)
        {
            Console.WriteLine("Invalid publish order file.");
            return;
        }

        if (!Ed25519ReleaseSigner.VerifyWithPublicKey(order.PayloadJson, order.Signature, order.PublicKeyBase64))
        {
            Console.WriteLine("Signature verification failed. Refusing to execute.");
            return;
        }

        using var payload = JsonDocument.Parse(order.PayloadJson);
        var root = payload.RootElement;
        var expiresAt = root.GetProperty("expiresAt").GetDateTimeOffset();
        if (expiresAt <= DateTimeOffset.UtcNow)
        {
            Console.WriteLine($"Order expired at {expiresAt:O}.");
            return;
        }

        var skillNode = root.GetProperty("skill");
        var skillId = skillNode.GetProperty("id").GetString() ?? order.SkillId;
        var skillHash = skillNode.GetProperty("hash").GetString() ?? order.SkillHash;
        var config = AutofixConfigLoader.Load(GetOption(args, "--config"));
        var catalog = new SkillCatalog(config, Microsoft.Extensions.Logging.Abstractions.NullLogger<SkillCatalog>.Instance);
        var skill = catalog.Get(skillId);
        if (skill is null)
        {
            Console.WriteLine($"Skill '{skillId}' was not found in {config.Server.SkillsDirectory}.");
            return;
        }

        if (!string.Equals(skill.Hash, skillHash, StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("Skill hash mismatch. The local skill differs from the signed order.");
            return;
        }

        var steps = skillNode.GetProperty("steps").EnumerateArray().ToList();
        var runner = new ProcessRunner();
        var log = new System.Text.StringBuilder();
        var success = true;
        foreach (var step in steps)
        {
            var run = step.GetProperty("run").GetString() ?? string.Empty;
            var argsList = step.TryGetProperty("args", out var argsNode) && argsNode.ValueKind == JsonValueKind.Array
                ? argsNode.EnumerateArray().Select(a => Substitute(a.GetString() ?? string.Empty, order)).ToList()
                : new List<string>();
            var timeout = step.TryGetProperty("timeoutMinutes", out var timeoutNode)
                ? TimeSpan.FromMinutes(Math.Max(1, timeoutNode.GetInt32()))
                : TimeSpan.FromMinutes(20);

            var runPath = Path.IsPathRooted(run) ? run : Path.Combine(skill.Directory, run);
            log.AppendLine($"$ {runPath} {string.Join(' ', argsList)}");
            Console.WriteLine($"$ {runPath} {string.Join(' ', argsList)}");
            var result = await runner.RunAsync(
                new ProcessRequest(runPath, argsList, skill.Directory, Timeout: timeout),
                onStdout: line => { log.AppendLine(line); Console.WriteLine(line); return true; },
                onStderr: line => { log.AppendLine(line); Console.Error.WriteLine(line); return true; });

            if (result.ExitCode != 0 || result.TimedOut)
            {
                success = false;
                log.AppendLine($"step failed: exit={result.ExitCode} timedOut={result.TimedOut}");
                break;
            }
        }

        var logPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(orderPath)) ?? ".", $"publish-{order.OrderId:N}.log");
        await File.WriteAllTextAsync(logPath, log.ToString());
        await File.WriteAllTextAsync(executedMarker, $"{DateTimeOffset.UtcNow:O} {Environment.UserName} success={success}");
        Console.WriteLine($"Publish log: {logPath}");

        var executedBy = GetOption(args, "--executed-by") ?? Environment.UserName;
        if (HasFlag(args, "--offline"))
        {
            var resultPath = orderPath + ".result.json";
            await File.WriteAllTextAsync(resultPath, JsonSerializer.Serialize(new
            {
                orderId = order.OrderId,
                executedBy,
                success,
                logRef = logPath
            }, JsonUtil.Options));
            Console.WriteLine($"Offline result written to {resultPath}");
            return;
        }

        using var report = await http.PostAsJsonAsync($"/api/publish-orders/{order.OrderId}/result", new ExecutePublishOrderRequest
        {
            ExecutedBy = executedBy,
            Success = success,
            LogRef = logPath
        });
        var reportBody = await report.Content.ReadAsStringAsync();
        Console.WriteLine(report.IsSuccessStatusCode
            ? $"Reported: {reportBody}"
            : $"Report failed: {(int)report.StatusCode} {reportBody}");
        return;
    }

    Console.WriteLine("Usage: autofix publish list|show <id>|prepare <taskId> --skill publish-demo --output order.json|execute --order order.json");
}

static string Substitute(string value, PublishOrderView order)
{
    return value
        .Replace("{orderId}", order.OrderId.ToString(), StringComparison.OrdinalIgnoreCase)
        .Replace("{releaseId}", order.ReleaseId.ToString(), StringComparison.OrdinalIgnoreCase)
        .Replace("{env}", order.Env, StringComparison.OrdinalIgnoreCase)
        .Replace("{platform}", order.Platform, StringComparison.OrdinalIgnoreCase);
}

static async Task RunWorkspaceCommandAsync(string[] args)
{
    var action = args.FirstOrDefault() ?? "cleanup";
    if (action != "cleanup")
    {
        Console.WriteLine("Usage: autofix workspace cleanup --root <path> [--days 7] [--dry-run]");
        return;
    }

    var root = GetOption(args, "--root")
        ?? Environment.GetEnvironmentVariable("AUTOFIX_WORKSPACE_ROOT")
        ?? Path.Combine(Path.GetTempPath(), "autofix-worktrees");
    var days = int.TryParse(GetOption(args, "--days"), out var parsed) ? parsed : 7;
    var dryRun = HasFlag(args, "--dry-run");

    var service = new WorkspaceCleanupService(new ProcessRunner());
    var result = await service.CleanupAsync(root, days, dryRun);
    Console.WriteLine($"{(dryRun ? "DRY RUN" : "CLEANUP")} root={Path.GetFullPath(root)} days={days}");
    foreach (var message in result.Messages)
    {
        Console.WriteLine("  " + message);
    }

    Console.WriteLine($"removed={result.Removed} skipped={result.Skipped}");
}

static async Task RunGitLabDoctorAsync(string[] args)
{
    var config = AutofixConfigLoader.Load(GetOption(args, "--config"));
    if (!config.Scm.Providers.TryGetValue("gitlab", out var provider))
    {
        Console.WriteLine("No gitlab provider configured.");
        return;
    }

    var secretStore = new EnvironmentSecretStore();
    var reference = provider.TokenRef;
    var token = string.IsNullOrWhiteSpace(reference) ? null : secretStore.Get(reference);
    if (string.IsNullOrWhiteSpace(token))
    {
        Console.WriteLine("GitLab token is not available.");
        Console.WriteLine("Set AUTOFIX_SECRET_GITLAB_BOT (or the configured tokenRef) before running doctor.");
        return;
    }

    using var http = new HttpClient { BaseAddress = new Uri(provider.BaseUrl.TrimEnd('/') + "/api/v4/") };
    http.DefaultRequestHeaders.Add("PRIVATE-TOKEN", token);
    var user = await http.GetFromJsonAsync<JsonElement>("user");
    Console.WriteLine($"Token user: {user.GetProperty("username").GetString()} (id {user.GetProperty("id").GetInt32()})");

    if (!string.IsNullOrWhiteSpace(provider.Group))
    {
        var groupPath = Uri.EscapeDataString(provider.Group);
        var group = await http.GetFromJsonAsync<JsonElement>($"groups/{groupPath}");
        Console.WriteLine($"Group: {group.GetProperty("full_path").GetString()} (id {group.GetProperty("id").GetInt32()})");
        var projects = await http.GetFromJsonAsync<JsonElement>($"groups/{group.GetProperty("id").GetInt32()}/projects?include_subgroups=true&per_page=100");
        Console.WriteLine($"Projects visible: {projects.GetArrayLength()}");
        foreach (var project in projects.EnumerateArray())
        {
            Console.WriteLine($"  - {project.GetProperty("path_with_namespace").GetString()}");
        }
    }

    Console.WriteLine("GitLab doctor finished.");
}

static void ShowConfig()
{
    var config = AutofixConfigLoader.Load();
    Console.WriteLine(JsonSerializer.Serialize(config, new JsonSerializerOptions(JsonUtil.Options) { WriteIndented = true }));
}

static void PrintTask(TaskView task)
{
    Console.WriteLine();
    Console.WriteLine($"Task {task.Id}");
    Console.WriteLine($"  {task.Status}  {task.ProjectKey}  {task.Title}");
    foreach (var repo in task.Repos)
    {
        Console.WriteLine($"  repo {repo.RepoName}: {repo.Status} branch={repo.Branch} commit={repo.CommitSha ?? "-"} pr={repo.PullRequestUrl ?? "-"}");
    }

    foreach (var run in task.Runs)
    {
        Console.WriteLine($"  run {run.Id}: {run.Status} exit={run.ExitCode} session={run.SessionId ?? "-"} summary={run.Summary}");
        foreach (var verification in run.Verifications)
        {
            Console.WriteLine($"    verify {verification.Kind}: {verification.Status} exit={verification.ExitCode}");
        }

        foreach (var evt in run.Events.TakeLast(5))
        {
            Console.WriteLine($"    event {evt.Seq} {evt.Type}: {Truncate(evt.Text, 120)}");
        }
    }
}

static string Truncate(string value, int length)
{
    return value.Length <= length ? value : value[..length] + "...";
}

static HttpClient CreateClient(string server, string? token)
{
    var http = new HttpClient { BaseAddress = new Uri(server.TrimEnd('/') + "/") };
    if (!string.IsNullOrWhiteSpace(token))
    {
        http.DefaultRequestHeaders.Add("X-Autofix-Token", token);
    }

    return http;
}

static Guid ParseGuid(string? value)
{
    return Guid.TryParse(value, out var id) ? id : Guid.Empty;
}

static string? GetOption(string[] args, string name)
{
    for (var i = 0; i < args.Length; i++)
    {
        if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
        {
            return args[i + 1];
        }
    }

    return null;
}

static bool HasFlag(string[] args, string name)
{
    return args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
}

static void PrintHelp()
{
    Console.WriteLine("""
    autofix - local-first task automation control plane

    Usage:
      autofix demo [--server http://localhost:5080] [--token ...]
      autofix task list|show <id>|create --title "..." [--body "..."] [--project KEY]
      autofix task answer <id> --text "..."
      autofix offer list|accept <id>
      autofix runner list|register --name ... [--workspace ...] [--owner ...]
      autofix publish list|show <id>|approve <id>|prepare <taskId> [--skill publish-demo] [--output order.json]
      autofix publish execute --order order.json [--offline] [--force]
      autofix publish rollback --order order.json [--offline]
      autofix workspace cleanup --root <path> [--days 7] [--dry-run]
      autofix gitlab doctor [--config autofix.yaml]
      autofix config

    Environment:
      AUTOFIX_API_TOKEN   API token (when server.apiToken is set)
      AUTOFIX_CONFIG      Path to autofix.yaml
    """);
}

