using System.Text;
using System.Text.Json;
using Autofix.Application;

namespace Autofix.Agents;

public sealed class ProcessAgentExecutor : IAgentExecutor
{
    private readonly IAgentAdapterFactory _adapterFactory;
    private readonly IProcessRunner _processRunner;

    public ProcessAgentExecutor(IAgentAdapterFactory adapterFactory, IProcessRunner processRunner)
    {
        _adapterFactory = adapterFactory;
        _processRunner = processRunner;
    }

    public async Task<AgentExecutionResult> ExecuteAsync(
        AgentExecutionRequest request,
        Func<AgentEventData, Task>? onEvent,
        CancellationToken cancellationToken)
    {
        var adapter = _adapterFactory.Create(request.Kind);
        var command = adapter.BuildCommand(new AgentRunRequest
        {
            Kind = request.Kind,
            WorkingDirectory = request.WorkingDirectory,
            Prompt = request.Prompt,
            Model = request.Model,
            PermissionProfile = request.PermissionProfile,
            Timeout = request.Timeout,
            SessionId = request.SessionId,
            Resume = request.Resume,
            OutputSchemaPath = request.OutputSchemaPath,
            ResultPath = request.ResultPath,
            Environment = request.Environment
        });

        var raw = new StringBuilder();
        long inputTokens = 0;
        long outputTokens = 0;
        var sessionId = request.SessionId;

        var processResult = await _processRunner.RunAsync(
            new ProcessRequest(
                command.FileName,
                command.Arguments,
                request.WorkingDirectory,
                command.Environment,
                request.Timeout),
            onStdout: line =>
            {
                raw.AppendLine(line);
                var evt = adapter.ParseLine(line);
                if (evt is not null)
                {
                    inputTokens += evt.InputTokens;
                    outputTokens += evt.OutputTokens;
                    if (!string.IsNullOrWhiteSpace(evt.SessionId))
                    {
                        sessionId = evt.SessionId;
                    }

                    if (onEvent is not null)
                    {
                        onEvent(evt).GetAwaiter().GetResult();
                    }
                }

                return true;
            },
            onStderr: line =>
            {
                raw.AppendLine(line);
                return true;
            },
            cancellationToken: cancellationToken);

        var structured = adapter.ReadStructuredResult(request.WorkingDirectory, request.ResultPath);
        var summary = ExtractSummary(structured) ?? (processResult.ExitCode == 0 ? "Agent finished." : "Agent failed.");
        var success = processResult.ExitCode == 0 && !processResult.TimedOut;

        return new AgentExecutionResult
        {
            Success = success,
            ExitCode = processResult.ExitCode,
            Summary = summary,
            StructuredResultJson = structured ?? "{}",
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            Error = success ? null : (processResult.TimedOut ? "Agent timed out." : processResult.StdErr),
            SessionId = sessionId,
            RawOutput = raw.ToString()
        };
    }

    private static string? ExtractSummary(string? structured)
    {
        if (string.IsNullOrWhiteSpace(structured))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(structured);
            if (document.RootElement.TryGetProperty("summary", out var summary) &&
                summary.ValueKind == JsonValueKind.String)
            {
                return summary.GetString();
            }
        }
        catch (JsonException)
        {
            // Ignore; the caller will show the raw result.
        }

        return null;
    }
}
