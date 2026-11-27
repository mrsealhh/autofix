using Autofix.Application;
using Autofix.Domain;

namespace Autofix.Agents;

public sealed class AgentAdapterFactory : IAgentAdapterFactory
{
    private readonly Dictionary<AgentKind, IAgentAdapter> _adapters;

    public AgentAdapterFactory()
    {
        IAgentAdapter[] adapters =
        {
            new FakeAgentAdapter(),
            new OpenCodeAdapter(),
            new ClaudeAdapter(),
            new CodexAdapter()
        };
        _adapters = adapters.ToDictionary(a => a.Kind);
    }

    public IAgentAdapter Create(AgentKind kind)
    {
        return _adapters.TryGetValue(kind, out var adapter)
            ? adapter
            : throw new NotSupportedException($"Agent '{kind}' is not supported.");
    }
}
