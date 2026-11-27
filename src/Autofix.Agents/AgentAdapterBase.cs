using System.Text.Json;
using Autofix.Application;
using Autofix.Domain;

namespace Autofix.Agents;

public abstract class AgentAdapterBase : IAgentAdapter
{
    public abstract AgentKind Kind { get; }
    public abstract AgentCommand BuildCommand(AgentRunRequest request);

    public virtual AgentEventData? ParseLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        using var document = TryParse(line);
        if (document is null)
        {
            return new AgentEventData
            {
                Type = "text",
                Text = line,
                PayloadJson = JsonUtil.Serialize(new { text = line })
            };
        }

        return ParseJson(document.RootElement);
    }

    public virtual string? ReadStructuredResult(string workingDirectory, string? resultPath)
    {
        var path = resultPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            path = Path.Combine(workingDirectory, ".autofix", "result.json");
        }

        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    protected abstract AgentEventData? ParseJson(JsonElement root);

    protected static JsonDocument? TryParse(string line)
    {
        try
        {
            return JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    protected static string? GetString(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
            {
                return value.GetString();
            }
        }

        return null;
    }

    protected static long GetLong(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number)
            {
                return value.GetInt64();
            }
        }

        return 0;
    }

    protected static AgentEventData TextEvent(string text)
    {
        return new AgentEventData
        {
            Type = "text",
            Text = text,
            PayloadJson = JsonUtil.Serialize(new { text })
        };
    }

    protected static AgentEventData ToolEvent(string name, JsonElement input)
    {
        return new AgentEventData
        {
            Type = "tool_call",
            ToolName = name,
            PayloadJson = JsonUtil.Serialize(new { tool = name, input = input.GetRawText() })
        };
    }
}
