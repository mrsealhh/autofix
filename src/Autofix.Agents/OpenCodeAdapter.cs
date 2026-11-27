using System.Text.Json;
using Autofix.Application;
using Autofix.Domain;

namespace Autofix.Agents;

public sealed class OpenCodeAdapter : AgentAdapterBase
{
    public override AgentKind Kind => AgentKind.OpenCode;

    public override AgentCommand BuildCommand(AgentRunRequest request)
    {
        var args = new List<string>
        {
            "run",
            "--format",
            "json",
            "--auto",
            "--title",
            "Autofix task"
        };

        if (!string.IsNullOrWhiteSpace(request.Model))
        {
            args.Add("--model");
            args.Add(request.Model!);
        }

        if (!string.IsNullOrWhiteSpace(request.SessionId))
        {
            args.Add("--session");
            args.Add(request.SessionId!);
        }

        args.Add(request.Prompt);
        return new AgentCommand("opencode", args, new Dictionary<string, string>());
    }

    protected override AgentEventData? ParseJson(JsonElement root)
    {
        var type = GetString(root, "type", "event");
        if (type is "text" or "message" or "assistant_message")
        {
            var text = GetString(root, "text", "content", "message");
            return text is null ? null : TextEvent(text);
        }

        if (type is "tool" or "tool_call" or "tool_use")
        {
            var name = GetString(root, "name", "tool") ?? "tool";
            var input = root.TryGetProperty("input", out var i) ? i : default;
            return ToolEvent(name, input);
        }

        if (type is "usage" or "result")
        {
            return new AgentEventData
            {
                Type = type,
                InputTokens = GetLong(root, "input_tokens", "inputTokens", "prompt_tokens"),
                OutputTokens = GetLong(root, "output_tokens", "outputTokens", "completion_tokens"),
                PayloadJson = root.GetRawText()
            };
        }

        if (root.TryGetProperty("text", out var direct) && direct.ValueKind == JsonValueKind.String)
        {
            return TextEvent(direct.GetString() ?? string.Empty);
        }

        return new AgentEventData { Type = "raw", PayloadJson = root.GetRawText() };
    }
}
