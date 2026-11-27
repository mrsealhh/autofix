using Autofix.Application;
using Autofix.Domain;

namespace Autofix.Agents;

public sealed class FakeAgentAdapter : AgentAdapterBase
{
    public override AgentKind Kind => AgentKind.Fake;

    public override AgentCommand BuildCommand(AgentRunRequest request)
    {
        return new AgentCommand("dotnet", new[] { "--info" }, new Dictionary<string, string>());
    }

    protected override AgentEventData? ParseJson(System.Text.Json.JsonElement root)
    {
        return new AgentEventData { Type = "raw", PayloadJson = root.GetRawText() };
    }
}
