using Autofix.Agents;
using Autofix.Application;
using Autofix.Infrastructure;
using Autofix.Server;
using Microsoft.EntityFrameworkCore;

var configPath = GetArg(args, "--config") ?? Environment.GetEnvironmentVariable("AUTOFIX_CONFIG");
var config = AutofixConfigLoader.Load(configPath);
var firstRepoPath = config.Repos.FirstOrDefault()?.Path ?? "-";
Console.WriteLine($"Autofix config: project={config.Project.Key}, execution={config.Server.ExecutionMode}, repo={firstRepoPath}, skills={config.Server.SkillsDirectory}, db={config.Server.DatabaseProvider}");

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(ResolveListenUrl(config));
builder.Services.AddAutofixInfrastructure(config);
builder.Services.AddAutofixApplication();
builder.Services.AddAutofixAgents(config);
builder.Services.AddScoped<DemoService>();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
});
builder.Services.AddHostedService<OfferExpiryService>();
builder.Services.AddHostedService<NotificationDispatchService>();
builder.Services.AddHostedService<QueuedHostedService>();

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AutofixDbContext>();
    var providerName = db.Database.ProviderName ?? string.Empty;
    if (providerName.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
    {
        await db.Database.MigrateAsync();
    }
    else
    {
        await db.Database.EnsureCreatedAsync();
    }

    await ConfigSeeder.SeedAsync(db, config);
}

app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (Exception ex)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
});

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseMiddleware<ApiTokenMiddleware>();
app.MapAutofixApi();
app.MapFallbackToFile("index.html");
app.Run();

static string ResolveListenUrl(AutofixConfig config)
{
    var explicitUrl = Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
    if (!string.IsNullOrWhiteSpace(explicitUrl))
    {
        return explicitUrl;
    }

    if (Uri.TryCreate(config.Server.PublicBaseUrl, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
    {
        return config.Server.PublicBaseUrl;
    }

    return "http://localhost:5080";
}

static string? GetArg(string[] args, string name)
{
    for (var i = 0; i < args.Length; i++)
    {
        if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
        {
            return args[i + 1];
        }
    }

    return null;
}
