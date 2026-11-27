using System.ComponentModel;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Autofix.Application;
using ModelContextProtocol.Server;

namespace Autofix.Mcp;

[McpServerToolType]
public static class AutofixTools
{
    [McpServerTool, Description("List Autofix tasks. Optional status/project filters.")]
    public static Task<string> TaskList(
        [Description("Optional task status, e.g. Queued, Review, NeedsInput")] string? status = null,
        [Description("Optional project key, e.g. HO")] string? project = null)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(status)) query.Add("status=" + Uri.EscapeDataString(status));
        if (!string.IsNullOrWhiteSpace(project)) query.Add("project=" + Uri.EscapeDataString(project));
        var path = "/api/tasks" + (query.Count > 0 ? "?" + string.Join("&", query) : string.Empty);
        return GetAsync(path);
    }

    [McpServerTool, Description("Get one Autofix task by id, including repos, runs, events and verifications.")]
    public static Task<string> TaskGet([Description("Task id (GUID)")] string taskId)
    {
        return GetAsync($"/api/tasks/{taskId}");
    }

    [McpServerTool, Description("Create a requirement and let Autofix route it to a project/module and queue a task.")]
    public static Task<string> TaskCreate(
        [Description("Requirement title")] string title,
        [Description("Requirement body / specification")] string? body = null,
        [Description("Optional project key")] string? projectKey = null,
        [Description("Optional module name")] string? module = null,
        [Description("Optional acceptance criteria")] string? acceptance = null,
        [Description("Priority, default 3")] int priority = 3)
    {
        return PostAsync("/api/requirements", new
        {
            title,
            body,
            projectKey,
            module,
            acceptance,
            priority,
            reporter = "mcp"
        });
    }

    [McpServerTool, Description("List open Job Offers. Members accept offers to start work.")]
    public static Task<string> OfferList()
    {
        return GetAsync("/api/offers?status=Offered");
    }

    [McpServerTool, Description("Accept a Job Offer and create a Run.")]
    public static Task<string> OfferAccept([Description("Offer id (GUID)")] string offerId)
    {
        return PostAsync($"/api/offers/{offerId}/accept", new { });
    }

    [McpServerTool, Description("Answer a task that is waiting for human input (NeedsInput).")]
    public static Task<string> TaskAnswer(
        [Description("Task id (GUID)")] string taskId,
        [Description("Answer text")] string answer)
    {
        return PostAsync($"/api/tasks/{taskId}/answer", new { answer });
    }

    [McpServerTool, Description("List publish orders (assisted publish).")]
    public static Task<string> PublishList()
    {
        return GetAsync("/api/publish-orders");
    }

    [McpServerTool, Description("List registered runners and their status.")]
    public static Task<string> RunnerList()
    {
        return GetAsync("/api/runners");
    }

    [McpServerTool, Description("Get the merge policy decision (score/blockers) for a task.")]
    public static Task<string> MergePolicy([Description("Task id (GUID)")] string taskId)
    {
        return GetAsync($"/api/tasks/{taskId}/merge-policy");
    }

    private static async Task<string> GetAsync(string path)
    {
        using var http = CreateClient();
        var response = await http.GetAsync(path);
        return await FormatAsync(response);
    }

    private static async Task<string> PostAsync(string path, object body)
    {
        using var http = CreateClient();
        var response = await http.PostAsJsonAsync(path, body);
        return await FormatAsync(response);
    }

    private static HttpClient CreateClient()
    {
        var server = Environment.GetEnvironmentVariable("AUTOFIX_SERVER") ?? "http://localhost:5080";
        var client = new HttpClient { BaseAddress = new Uri(server.TrimEnd('/') + "/") };
        var token = Environment.GetEnvironmentVariable("AUTOFIX_API_TOKEN");
        if (!string.IsNullOrWhiteSpace(token))
        {
            client.DefaultRequestHeaders.Add("X-Autofix-Token", token);
        }

        return client;
    }

    private static async Task<string> FormatAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                status = (int)response.StatusCode,
                error = text
            });
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return "{}";
        }

        try
        {
            var node = JsonNode.Parse(text);
            return node?.ToJsonString(new JsonSerializerOptions(JsonUtil.Options) { WriteIndented = true }) ?? text;
        }
        catch (JsonException)
        {
            return text;
        }
    }
}
