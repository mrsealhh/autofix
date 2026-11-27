using System.Net.Http.Json;
using Autofix.Application;
using Autofix.Domain;

var server = GetOption(args, "--server") ?? Environment.GetEnvironmentVariable("AUTOFIX_SERVER") ?? "http://localhost:5080";
var token = GetOption(args, "--token") ?? Environment.GetEnvironmentVariable("AUTOFIX_API_TOKEN");
var name = GetOption(args, "--name") ?? $"{Environment.MachineName.ToLowerInvariant()}-{Environment.UserName.ToLowerInvariant()}";
var owner = GetOption(args, "--owner") ?? Environment.UserName;
var workspace = GetOption(args, "--workspace") ?? Path.Combine(Path.GetTempPath(), "autofix-worktrees");
var kind = string.Equals(GetOption(args, "--kind"), "shared", StringComparison.OrdinalIgnoreCase) ? RunnerKind.Shared : RunnerKind.Personal;
var autoAccept = HasFlag(args, "--auto-accept");
var allowPublish = HasFlag(args, "--allow-publish");
var intervalSeconds = int.TryParse(GetOption(args, "--interval"), out var interval) ? Math.Max(3, interval) : 5;

using var http = new HttpClient { BaseAddress = new Uri(server.TrimEnd('/') + "/") };
if (!string.IsNullOrWhiteSpace(token))
{
    http.DefaultRequestHeaders.Add("X-Autofix-Token", token);
}

Console.WriteLine($"Registering runner '{name}' ({kind}) at {server} ...");
using var registerResponse = await http.PostAsJsonAsync("/api/runners/register", new RegisterRunnerRequest
{
    Name = name,
    Kind = kind,
    OwnerName = owner,
    WorkspaceRoot = workspace,
    MaxSlots = 1,
    AllowPublish = allowPublish,
    AutoAccept = autoAccept,
    Version = "0.1.0"
});
var registerBody = await registerResponse.Content.ReadAsStringAsync();
if (!registerResponse.IsSuccessStatusCode)
{
    Console.WriteLine($"Registration failed: {(int)registerResponse.StatusCode} {registerBody}");
    return;
}

var runner = System.Text.Json.JsonSerializer.Deserialize<RunnerView>(registerBody, JsonUtil.Options);
if (runner is null)
{
    Console.WriteLine("Registration returned an empty runner.");
    return;
}

Console.WriteLine($"Runner {runner.Id} registered. autoAccept={autoAccept}, publish={allowPublish}");
Console.WriteLine("Press Ctrl+C to stop. This runner advertises offers; execution stays on the server in local mode.");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cts.Cancel();
};

var lastHeartbeat = DateTimeOffset.MinValue;
while (!cts.IsCancellationRequested)
{
    try
    {
        if (DateTimeOffset.UtcNow - lastHeartbeat > TimeSpan.FromSeconds(15))
        {
            await http.PostAsJsonAsync(
                $"/api/runners/{runner.Id}/heartbeat",
                new RunnerHeartbeatRequest { Status = RunnerStatus.Online, Version = "0.1.0" },
                cts.Token);
            lastHeartbeat = DateTimeOffset.UtcNow;
        }

        var offers = await http.GetFromJsonAsync<List<OfferView>>("/api/offers?status=Offered", JsonUtil.Options, cts.Token) ?? new();
        var mine = offers.Where(o => o.RunnerId == runner.Id).ToList();
        foreach (var offer in mine)
        {
            Console.WriteLine($"[offer] {offer.Id}  {offer.TaskTitle}  expires {offer.ExpiresAt:HH:mm}");
            if (autoAccept)
            {
                using var accept = await http.PostAsJsonAsync($"/api/offers/{offer.Id}/accept", new { }, cts.Token);
                var body = await accept.Content.ReadAsStringAsync(cts.Token);
                Console.WriteLine(accept.IsSuccessStatusCode
                    ? $"  accepted: {body}"
                    : $"  accept failed: {(int)accept.StatusCode} {body}");
            }
        }

        await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), cts.Token);
    }
    catch (OperationCanceledException)
    {
        break;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Runner loop error: {ex.Message}");
        await Task.Delay(TimeSpan.FromSeconds(10), cts.Token);
    }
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
