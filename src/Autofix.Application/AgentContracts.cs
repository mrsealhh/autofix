using Autofix.Domain;

namespace Autofix.Application;

public sealed record AgentCommand(
    string FileName,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment);

public sealed class AgentRunRequest
{
    public AgentKind Kind { get; init; }
    public string WorkingDirectory { get; init; } = string.Empty;
    public string Prompt { get; init; } = string.Empty;
    public string? Model { get; init; }
    public string PermissionProfile { get; init; } = "work";
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(45);
    public string? SessionId { get; init; }
    public bool Resume { get; init; }
    public string? OutputSchemaPath { get; init; }
    public string? ResultPath { get; init; }
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
}

public sealed class AgentEventData
{
    public string Type { get; init; } = "text";
    public string? Text { get; init; }
    public string? ToolName { get; init; }
    public string PayloadJson { get; init; } = "{}";
    public long InputTokens { get; init; }
    public long OutputTokens { get; init; }
    public string? SessionId { get; init; }
}

public sealed class AgentExecutionRequest
{
    public AgentKind Kind { get; init; }
    public string WorkingDirectory { get; init; } = string.Empty;
    public string Prompt { get; init; } = string.Empty;
    public string? Model { get; init; }
    public string PermissionProfile { get; init; } = "work";
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(45);
    public string? SessionId { get; init; }
    public bool Resume { get; init; }
    public string? OutputSchemaPath { get; init; }
    public string? ResultPath { get; init; }
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
}

public sealed class AgentExecutionResult
{
    public bool Success { get; init; }
    public int ExitCode { get; init; }
    public string Summary { get; init; } = string.Empty;
    public string StructuredResultJson { get; init; } = "{}";
    public long InputTokens { get; init; }
    public long OutputTokens { get; init; }
    public string? Error { get; init; }
    public string? SessionId { get; init; }
    public string RawOutput { get; init; } = string.Empty;
}

public interface IAgentAdapter
{
    AgentKind Kind { get; }
    AgentCommand BuildCommand(AgentRunRequest request);
    AgentEventData? ParseLine(string line);
    string? ReadStructuredResult(string workingDirectory, string? resultPath);
}

public interface IAgentAdapterFactory
{
    IAgentAdapter Create(AgentKind kind);
}

public interface IAgentExecutor
{
    Task<AgentExecutionResult> ExecuteAsync(
        AgentExecutionRequest request,
        Func<AgentEventData, Task>? onEvent,
        CancellationToken cancellationToken);
}
