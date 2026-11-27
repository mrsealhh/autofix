using Autofix.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Autofix.Agents;

public static class AgentServiceCollectionExtensions
{
    public static IServiceCollection AddAutofixAgents(this IServiceCollection services, AutofixConfig config)
    {
        services.AddSingleton<IAgentAdapterFactory, AgentAdapterFactory>();
        if (config.Agents.UseFake)
        {
            services.AddScoped<IAgentExecutor, FakeAgentExecutor>();
        }
        else
        {
            services.AddScoped<IAgentExecutor, ProcessAgentExecutor>();
        }

        return services;
    }
}
