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

        // Test hook: the first run asks a question, the second run (same
        // worktree, after a human answer) completes normally.
        var needsInputMarker = Path.Combine(dir, "fake-needs-input.once");
        if (string.Equals(Environment.GetEnvironmentVariable("AUTOFIX_FAKE_NEEDS_INPUT"), "1", StringComparison.Ordinal) &&
            !File.Exists(needsInputMarker))
        {
            await File.WriteAllTextAsync(needsInputMarker, DateTimeOffset.UtcNow.ToString("O"), cancellationToken);
            var questionResult = JsonUtil.Serialize(new
            {
                status = "needs_input",
                summary = "Fake agent needs a decision.",
                changedFiles = Array.Empty<string>(),
                verification = Array.Empty<object>(),
                risks = Array.Empty<string>(),
                questions = new[]
                {
                    new { id = "q1", question = "Should I add the greeting file?", options = new[] { "yes", "no" } }
                },
                remaining = Array.Empty<string>()
            });
            await File.WriteAllTextAsync(Path.Combine(dir, "result.json"), questionResult, cancellationToken);
            if (onEvent is not null)
            {
                await onEvent(new AgentEventData
                {
                    Type = "result",
                    Text = "Fake agent needs input.",
                    PayloadJson = questionResult
                });
            }

            return new AgentExecutionResult
            {
                Success = true,
                ExitCode = 0,
                Summary = "Fake agent needs a decision.",
                StructuredResultJson = questionResult,
                InputTokens = 5,
                OutputTokens = 5,
                SessionId = request.SessionId ?? "fake-" + Guid.NewGuid().ToString("N"),
                RawOutput = "fake-needs-input"
            };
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
            SessionId = request.SessionId ?? "fake-" + Guid.NewGuid().ToString("N"),
            RawOutput = "fake"
        };
    }
}
