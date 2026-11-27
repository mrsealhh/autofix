using Autofix.Application;

namespace Autofix.Agents;

public sealed class FakeAgentExecutor : IAgentExecutor
{
    public async Task<AgentExecutionResult> ExecuteAsync(
        AgentExecutionRequest request,
        Func<AgentEventData, Task>? onEvent,
        CancellationToken cancellationToken)
    {
        var dir = Path.Combine(request.WorkingDirectory, ".autofix");
        Directory.CreateDirectory(dir);

        if (onEvent is not null)
        {
            await onEvent(new AgentEventData
            {
                Type = "text",
                Text = "Fake agent started. Writing a deterministic change.",
                PayloadJson = "{\"text\":\"Fake agent started.\"}"
            });
        }

        var changePath = Path.Combine(request.WorkingDirectory, "demo-greeting.txt");
        await File.WriteAllTextAsync(
            changePath,
            $"Hello from Autofix at {DateTimeOffset.UtcNow:O}\n",
            cancellationToken);

        var result = new
        {
            status = "done",
            summary = "Fake agent completed the task.",
            changedFiles = new[] { "demo-greeting.txt" },
            verification = Array.Empty<object>(),
            risks = Array.Empty<string>(),
            questions = Array.Empty<object>(),
            remaining = Array.Empty<string>()
        };
        var json = JsonUtil.Serialize(result);
        await File.WriteAllTextAsync(
            Path.Combine(dir!, "result.json"),
            json,
            cancellationToken);

        if (onEvent is not null)
        {
            await onEvent(new AgentEventData
            {
                Type = "result",
                Text = "Fake agent completed.",
                PayloadJson = json
            });
        }

        return new AgentExecutionResult
        {
            Success = true,
            ExitCode = 0,
            Summary = "Fake agent completed the task.",
            StructuredResultJson = json,
            InputTokens = 10,
            OutputTokens = 20,
            RawOutput = "fake"
        };
    }
}
