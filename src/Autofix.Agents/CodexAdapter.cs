using System.Text.Json;
using Autofix.Application;
using Autofix.Domain;

namespace Autofix.Agents;

public sealed class CodexAdapter : AgentAdapterBase
{
    public override AgentKind Kind => AgentKind.Codex;

    public override AgentCommand BuildCommand(AgentRunRequest request)
    {
        var args = new List<string> { "exec" };
        if (request.Resume && !string.IsNullOrWhiteSpace(request.SessionId))
        {
            args.Add("resume");
            args.Add(request.SessionId!);
        }

        args.Add("--json");
        args.Add("--full-auto");
        args.Add("-C");
        args.Add(request.WorkingDirectory);

        if (!string.IsNullOrWhiteSpace(request.Model))
        {
            args.Add("--model");
            args.Add(request.Model!);
        }

        if (!string.IsNullOrWhiteSpace(request.OutputSchemaPath))
        {
            args.Add("--output-schema");
            args.Add(request.OutputSchemaPath!);
        }

        if (!string.IsNullOrWhiteSpace(request.ResultPath))
        {
            args.Add("-o");
            args.Add(request.ResultPath!);
        }

        args.Add(request.Prompt);
        return new AgentCommand("codex", args, new Dictionary<string, string>());
    }

    protected override AgentEventData? ParseJson(JsonElement root)
    {
        var type = GetString(root, "type") ?? string.Empty;

        if (root.TryGetProperty("usage", out var usage))
        {
            return new AgentEventData
            {
                Type = "usage",
                InputTokens = GetLong(usage, "input_tokens", "inputTokens", "prompt_tokens"),
                OutputTokens = GetLong(usage, "output_tokens", "outputTokens", "completion_tokens"),
                PayloadJson = root.GetRawText()
            };
        }

        if (root.TryGetProperty("item", out var item))
        {
            var itemType = GetString(item, "type") ?? string.Empty;
            if (itemType.Contains("message", StringComparison.OrdinalIgnoreCase) ||
                itemType.Contains("reasoning", StringComparison.OrdinalIgnoreCase))
            {
                var text = GetString(item, "text", "content");
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return TextEvent(text!);
                }
            }

            if (itemType.Contains("tool", StringComparison.OrdinalIgnoreCase) ||
                itemType.Contains("command", StringComparison.OrdinalIgnoreCase))
            {
                return new AgentEventData
                {
                    Type = "tool_call",
                    PayloadJson = item.GetRawText()
                };
            }
        }

        if (type.Contains("message", StringComparison.OrdinalIgnoreCase))
        {
            var text = GetString(root, "text", "content", "message");
            if (!string.IsNullOrWhiteSpace(text))
            {
                return TextEvent(text!);
            }
        }

        return new AgentEventData { Type = "raw", PayloadJson = root.GetRawText() };
    }
}
