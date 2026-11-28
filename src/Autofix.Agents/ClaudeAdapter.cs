using System.Text.Json;
using Autofix.Application;
using Autofix.Domain;

namespace Autofix.Agents;

public sealed class ClaudeAdapter : AgentAdapterBase
{
    public override AgentKind Kind => AgentKind.Claude;

    public override AgentCommand BuildCommand(AgentRunRequest request)
    {
        var args = new List<string>
        {
            "-p",
            "--output-format",
            "stream-json",
            "--verbose",
            "--include-partial-messages",
            "--permission-mode",
            request.PermissionProfile == "analyze" ? "plan" : "acceptEdits"
        };

        if (!string.IsNullOrWhiteSpace(request.Model))
        {
            args.Add("--model");
            args.Add(request.Model!);
        }

        if (!string.IsNullOrWhiteSpace(request.SessionId))
        {
            if (request.Resume)
            {
                args.Add("--resume");
            }
            else
            {
                args.Add("--session-id");
            }

            args.Add(request.SessionId!);
        }

        if (!string.IsNullOrWhiteSpace(request.OutputSchemaPath))
        {
            args.Add("--json-schema");
            args.Add(request.OutputSchemaPath!);
        }

        args.Add(request.Prompt);
        return new AgentCommand("claude", args, new Dictionary<string, string>());
    }

    protected override AgentEventData? ParseJson(JsonElement root)
    {
        var type = GetString(root, "type");
        if (type == "system")
        {
            var sessionId = GetString(root, "session_id");
            return new AgentEventData
            {
                Type = "session",
                SessionId = sessionId,
                PayloadJson = root.GetRawText()
            };
        }

        if (type == "assistant" && root.TryGetProperty("message", out var message))
        {
            return ParseMessage(message);
        }

        if (type == "user" && root.TryGetProperty("message", out var userMessage))
        {
            return new AgentEventData
            {
                Type = "tool_result",
                PayloadJson = userMessage.GetRawText()
            };
        }

        if (type == "result")
        {
            var result = GetString(root, "result", "text");
            return new AgentEventData
            {
                Type = "result",
                Text = result,
                InputTokens = GetLong(root, "input_tokens", "usage"),
                OutputTokens = GetLong(root, "output_tokens"),
                PayloadJson = root.GetRawText()
            };
        }

        return new AgentEventData { Type = "raw", PayloadJson = root.GetRawText() };
    }

    private static AgentEventData? ParseMessage(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var block in content.EnumerateArray())
        {
            var blockType = block.TryGetProperty("type", out var t) ? t.GetString() : null;
            if (blockType == "text" && block.TryGetProperty("text", out var text))
            {
                return TextEvent(text.GetString() ?? string.Empty);
            }

            if (blockType == "tool_use")
            {
                var name = block.TryGetProperty("name", out var n) ? n.GetString() ?? "tool" : "tool";
                var input = block.TryGetProperty("input", out var i) ? i : default;
                return ToolEvent(name, input);
            }
        }

        return null;
    }
}
