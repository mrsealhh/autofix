using Autofix.Application;

namespace Autofix.Server;

public sealed class ApiTokenMiddleware
{
    private readonly RequestDelegate _next;
    private readonly AutofixConfig _config;
    private readonly Dictionary<string, AutofixUser> _users;

    public ApiTokenMiddleware(RequestDelegate next, AutofixConfig config, ISecretStore secrets)
    {
        _next = next;
        _config = config;
        _users = new Dictionary<string, AutofixUser>(StringComparer.Ordinal);
        foreach (var user in config.Server.Users ?? new List<ApiUserConfig>())
        {
            var token = !string.IsNullOrWhiteSpace(user.Token)
                ? user.Token
                : (string.IsNullOrWhiteSpace(user.TokenRef) ? null : secrets.Get(user.TokenRef));
            if (!string.IsNullOrWhiteSpace(token))
            {
                _users[token!] = new AutofixUser(user.Name, user.Email, user.Role);
            }
        }
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api") ||
            context.Request.Path.StartsWithSegments("/api/hooks"))
        {
            await _next(context);
            return;
        }

        if (string.Equals(_config.Server.Auth.Mode, "oidc", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(_config.Server.Auth.Authority))
        {
            if (context.User.Identity?.IsAuthenticated != true)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "authentication required" });
                return;
            }

            var name = context.User.Identity.Name
                ?? context.User.FindFirst(_config.Server.Auth.NameClaimType)?.Value
                ?? "oidc-user";
            var role = context.User.FindFirst(_config.Server.Auth.RoleClaimType)?.Value ?? "Developer";
            context.Items["autofix.user"] = new AutofixUser(name, string.Empty, role);
            await _next(context);
            return;
        }

        var provided = context.Request.Headers["X-Autofix-Token"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(provided) &&
            context.Request.Path.StartsWithSegments("/api/events"))
        {
            provided = context.Request.Query["token"].FirstOrDefault();
        }

        if (string.IsNullOrWhiteSpace(provided))
        {
            var authorization = context.Request.Headers.Authorization.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(authorization) &&
                authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                provided = authorization["Bearer ".Length..].Trim();
            }
        }

        if (_users.Count > 0)
        {
            if (string.IsNullOrWhiteSpace(provided) || !_users.TryGetValue(provided, out var user))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "invalid or missing API token" });
                return;
            }

            context.Items["autofix.user"] = user;
            await _next(context);
            return;
        }

        if (!string.IsNullOrWhiteSpace(_config.Server.ApiToken))
        {
            if (!string.Equals(provided, _config.Server.ApiToken, StringComparison.Ordinal))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "invalid or missing API token" });
                return;
            }

            context.Items["autofix.user"] = new AutofixUser("api", string.Empty, "Admin");
        }

        await _next(context);
    }
}
