using Autofix.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Autofix.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddAutofixInfrastructure(
        this IServiceCollection services,
        AutofixConfig config)
    {
        services.AddSingleton(config);
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IEventPublisher, NullEventPublisher>();

        services.AddDbContext<AutofixDbContext>(options =>
        {
            if (string.Equals(config.Server.DatabaseProvider, "postgres", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(config.Server.DatabaseProvider, "postgresql", StringComparison.OrdinalIgnoreCase))
            {
                options.UseNpgsql(config.Server.ConnectionString);
            }
            else
            {
                options.UseSqlite(config.Server.ConnectionString);
            }
        });

        services.AddScoped<IAutofixDbContext>(sp => sp.GetRequiredService<AutofixDbContext>());
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<IGitService, GitService>();
        services.AddScoped<IWorkspaceService, WorkspaceService>();
        services.AddSingleton<ISecretStore, EnvironmentSecretStore>();
        services.AddSingleton<IBackgroundTaskQueue, ChannelBackgroundTaskQueue>();
        services.AddSingleton<INotificationSender, WebhookNotificationSender>();
        services.AddSingleton<IScmProviderFactory, ScmProviderFactory>();
        services.AddSingleton<IMergeQueue, InMemoryMergeQueue>();
        services.AddSingleton<ISkillCatalog, SkillCatalog>();
        services.AddSingleton<IReleaseSigner, Ed25519ReleaseSigner>();
        services.AddSingleton<IHealthChecker, HttpHealthChecker>();
        services.AddHttpClient();

        return services;
    }
}
