using Autofix.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Autofix.Application;

public sealed class RoutingService
{
    private readonly IAutofixDbContext _db;
    private readonly AutofixConfig _config;
    private readonly ILogger<RoutingService> _logger;

    public RoutingService(IAutofixDbContext db, AutofixConfig config, ILogger<RoutingService> logger)
    {
        _db = db;
        _config = config;
        _logger = logger;
    }

    public async Task<RoutingResult> RouteAsync(CreateRequirementRequest request, CancellationToken cancellationToken = default)
    {
        var projects = await _db.Projects.ToListAsync(cancellationToken);
        if (projects.Count == 0)
        {
            throw new InvalidOperationException("No projects are configured. Add a project to autofix.yaml first.");
        }

        Project? explicitProject = null;
        if (!string.IsNullOrWhiteSpace(request.ProjectKey))
        {
            explicitProject = projects.FirstOrDefault(p =>
                p.Key.Equals(request.ProjectKey, StringComparison.OrdinalIgnoreCase) ||
                p.Name.Equals(request.ProjectKey, StringComparison.OrdinalIgnoreCase));
            if (explicitProject is null)
            {
                throw new InvalidOperationException($"Project '{request.ProjectKey}' was not found.");
            }
        }

        var moduleQuery = _db.Modules.AsQueryable();
        if (explicitProject is not null)
        {
            moduleQuery = moduleQuery.Where(m => m.ProjectId == explicitProject.Id);
        }

        var modules = await moduleQuery.ToListAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(request.Module))
        {
            var explicitModule = modules.FirstOrDefault(m =>
                m.Name.Equals(request.Module, StringComparison.OrdinalIgnoreCase) ||
                m.ConfigId.Equals(request.Module, StringComparison.OrdinalIgnoreCase));
            if (explicitModule is null)
            {
                throw new InvalidOperationException($"Module '{request.Module}' was not found in project.");
            }

            return new RoutingResult(explicitModule.ProjectId, explicitModule.Id, 1.0, "explicit-module");
        }

        var text = (request.Title + "\n" + request.Body).ToLowerInvariant();
        var best = FindBestModule(modules, text);
        if (best is not null)
        {
            _logger.LogInformation("Routed requirement to module {Module} ({Project}) by keyword.", best.Name, best.ProjectId);
            return new RoutingResult(best.ProjectId, best.Id, 0.85, $"keyword:{best.Name}");
        }

        if (explicitProject is not null)
        {
            return new RoutingResult(explicitProject.Id, null, 0.70, "explicit-project");
        }

        var byName = projects.FirstOrDefault(p =>
            text.Contains(p.Key.ToLowerInvariant(), StringComparison.Ordinal) ||
            text.Contains(p.Name.ToLowerInvariant(), StringComparison.Ordinal));
        if (byName is not null)
        {
            return new RoutingResult(byName.Id, null, 0.65, "project-name-mention");
        }

        if (projects.Count == 1)
        {
            return new RoutingResult(projects[0].Id, null, 0.60, "single-project-fallback");
        }

        throw new InvalidOperationException(
            "Could not route requirement to a project. Specify projectKey, or add keywords to module configuration.");
    }

    private static Module? FindBestModule(IEnumerable<Module> modules, string text)
    {
        Module? best = null;
        var bestScore = 0;
        foreach (var module in modules)
        {
            var score = 0;
            foreach (var keyword in JsonUtil.ToList(module.KeywordsJson))
            {
                if (!string.IsNullOrWhiteSpace(keyword) &&
                    text.Contains(keyword.ToLowerInvariant(), StringComparison.Ordinal))
                {
                    score += 2;
                }
            }

            foreach (var glob in JsonUtil.ToList(module.PathGlobsJson))
            {
                var normalized = glob.Replace("**", string.Empty).Replace("*", string.Empty).Trim('/', '\\').ToLowerInvariant();
                if (normalized.Length > 3 && text.Contains(normalized, StringComparison.Ordinal))
                {
                    score += 1;
                }
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = module;
            }
        }

        return bestScore > 0 ? best : null;
    }
}
