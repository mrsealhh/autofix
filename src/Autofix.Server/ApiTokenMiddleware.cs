using Autofix.Application;

namespace Autofix.Server;

public sealed class ApiTokenMiddleware
{
    private readonly RequestDelegate _next;
    private readonly AutofixConfig _config;

    public ApiTokenMiddleware(RequestDelegate next, AutofixConfig config)
    {
        _next = next;
        _config = config;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (string.IsNullOrWhiteSpace(_config.Server.ApiToken) ||
            !context.Request.Path.StartsWithSegments("/api") ||
            context.Request.Path.StartsWithSegments("/api/hooks") ||
            context.Request.Path.StartsWithSegments("/healthz"))
        {
            await _next(context);
            return;
        }

        var provided = context.Request.Headers["X-Autofix-Token"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(provided))
        {
            var authorization = context.Request.Headers.Authorization.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(authorization) &&
                authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                provided = authorization["Bearer ".Length..].Trim();
            }
        }

        if (!string.Equals(provided, _config.Server.ApiToken, StringComparison.Ordinal))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { error = "invalid or missing API token" });
            return;
        }

        await _next(context);
    }
}
