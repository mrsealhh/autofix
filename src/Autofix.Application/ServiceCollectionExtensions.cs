using Microsoft.Extensions.DependencyInjection;

namespace Autofix.Application;

public static class ApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddAutofixApplication(this IServiceCollection services)
    {
        services.AddSingleton<IClock, SystemClock>();
        services.AddScoped<AuditService>();
        services.AddScoped<NotificationService>();
        services.AddScoped<RoutingService>();
        services.AddScoped<TaskService>();
        services.AddScoped<OfferService>();
        services.AddScoped<TaskExecutionService>();
        services.AddScoped<ReleaseService>();
        services.AddScoped<MergePolicyService>();
        services.AddScoped<MergeService>();
        services.AddScoped<TaskCompletionService>();
        services.AddScoped<RunnerJobService>();
        services.AddScoped<AnswerService>();
        services.AddScoped<ScmWebhookService>();
        services.AddScoped<ReleaseBatchService>();
        services.AddScoped<TaskRetryService>();
        services.AddScoped<MergePrecheckService>();
        services.AddScoped<QueueScheduler>();
        return services;
    }
}
