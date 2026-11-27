using System.Net.Http.Json;
using System.Text.Json;
using Autofix.Application;
using Microsoft.Extensions.Logging;

namespace Autofix.Infrastructure;

public sealed class GitHubScmProvider : IScmProvider
{
    private readonly HttpClient _http;
    private readonly ScmProviderConfig _config;
    private readonly ISecretStore _secrets;
    private readonly ILogger<GitHubScmProvider> _logger;

    public GitHubScmProvider(
        HttpClient http,
        ScmProviderConfig config,
        ISecretStore secrets,
        ILogger<GitHubScmProvider> logger)
    {
        _http = http;
        _config = config;
        _secrets = secrets;
        _logger = logger;
    }

    public string Kind => "github";

    public async Task<ReviewInfo> CreateReviewAsync(CreateReviewRequest request, CancellationToken cancellationToken = default)
    {
        var token = RequireToken(request.ProjectPath);
        var path = $"repos/{request.ProjectPath}/pulls";
        var body = new
        {
            title = request.Title,
            head = request.SourceBranch,
            @base = request.TargetBranch,
            body = request.Description,
            draft = false
        };

        using var document = await SendAsync(HttpMethod.Post, path, token, body, cancellationToken);
        var root = document.RootElement;
        return new ReviewInfo(
            root.GetProperty("number").GetInt32(),
            root.GetProperty("html_url").GetString() ?? string.Empty,
            root.GetProperty("state").GetString() ?? "open");
    }

    public async Task CommentAsync(string projectPath, int number, string body, CancellationToken cancellationToken = default)
    {
        var token = RequireToken(projectPath);
        using var _ = await SendAsync(
            HttpMethod.Post,
            $"repos/{projectPath}/issues/{number}/comments",
            token,
            new { body },
            cancellationToken);
    }

    public async Task<ReviewInfo?> GetReviewAsync(string projectPath, int number, CancellationToken cancellationToken = default)
    {
        var token = RequireToken(projectPath);
        using var document = await SendAsync(HttpMethod.Get, $"repos/{projectPath}/pulls/{number}", token, null, cancellationToken);
        var root = document.RootElement;
        return new ReviewInfo(
            root.GetProperty("number").GetInt32(),
            root.GetProperty("html_url").GetString() ?? string.Empty,
            root.GetProperty("state").GetString() ?? "open");
    }

    public async Task MergeAsync(string projectPath, int number, string? expectedSha, CancellationToken cancellationToken = default)
    {
        var token = RequireToken(projectPath);
        var body = new Dictionary<string, object> { ["merge_method"] = "merge" };
        if (!string.IsNullOrWhiteSpace(expectedSha))
        {
            body["sha"] = expectedSha;
        }

        using var _ = await SendAsync(
            HttpMethod.Put,
            $"repos/{projectPath}/pulls/{number}/merge",
            token,
            body,
            cancellationToken);
    }

    public async Task<IReadOnlyList<string>> GetChecksAsync(string projectPath, int number, CancellationToken cancellationToken = default)
    {
        var token = RequireToken(projectPath);
        using var pr = await SendAsync(HttpMethod.Get, $"repos/{projectPath}/pulls/{number}", token, null, cancellationToken);
        if (!pr.RootElement.TryGetProperty("head", out var head) ||
            !head.TryGetProperty("sha", out var shaNode))
        {
            return Array.Empty<string>();
        }

        var sha = shaNode.GetString();
        using var checks = await SendAsync(
            HttpMethod.Get,
            $"repos/{projectPath}/commits/{sha}/check-runs",
            token,
            null,
            cancellationToken);

        if (!checks.RootElement.TryGetProperty("check_runs", out var runs) ||
            runs.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        return runs.EnumerateArray()
            .Select(r => r.TryGetProperty("conclusion", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString() ?? "unknown"
                : (r.TryGetProperty("status", out var s) ? s.GetString() ?? "unknown" : "unknown"))
            .ToList();
    }

    private string RequireToken(string projectPath)
    {
        var reference = _config.Tokens.TryGetValue(projectPath, out var projectToken)
            ? projectToken
            : _config.TokenRef;
        var token = string.IsNullOrWhiteSpace(reference) ? null : _secrets.Get(reference);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException(
                $"GitHub token is not configured for '{projectPath}'. Set scm.providers.github.tokenRef or tokens.");
        }

        return token;
    }

    private async Task<JsonDocument> SendAsync(
        HttpMethod method,
        string relativePath,
        string token,
        object? body,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, relativePath);
        request.Headers.Add("Authorization", "Bearer " + token);
        request.Headers.Add("Accept", "application/vnd.github+json");
        request.Headers.Add("User-Agent", "autofix");
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await _http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("GitHub {Method} {Path} failed: {Status} {Body}", method, relativePath, (int)response.StatusCode, text);
            throw new InvalidOperationException($"GitHub API {method} {relativePath} failed: {(int)response.StatusCode} {text}");
        }

        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
    }
}

public sealed class GiteeScmProvider : IScmProvider
{
    private readonly HttpClient _http;
    private readonly ScmProviderConfig _config;
    private readonly ISecretStore _secrets;
    private readonly ILogger<GiteeScmProvider> _logger;

    public GiteeScmProvider(
        HttpClient http,
        ScmProviderConfig config,
        ISecretStore secrets,
        ILogger<GiteeScmProvider> logger)
    {
        _http = http;
        _config = config;
        _secrets = secrets;
        _logger = logger;
    }

    public string Kind => "gitee";

    public async Task<ReviewInfo> CreateReviewAsync(CreateReviewRequest request, CancellationToken cancellationToken = default)
    {
        var token = RequireToken(request.ProjectPath);
        var path = $"repos/{request.ProjectPath}/pulls?access_token={Uri.EscapeDataString(token)}";
        var body = new
        {
            title = request.Title,
            head = request.SourceBranch,
            @base = request.TargetBranch,
            body = request.Description
        };

        using var document = await SendAsync(HttpMethod.Post, path, body, cancellationToken);
        var root = document.RootElement;
        return new ReviewInfo(
            root.GetProperty("number").GetInt32(),
            root.GetProperty("html_url").GetString() ?? string.Empty,
            root.GetProperty("state").GetString() ?? "open");
    }

    public async Task CommentAsync(string projectPath, int number, string body, CancellationToken cancellationToken = default)
    {
        var token = RequireToken(projectPath);
        using var _ = await SendAsync(
            HttpMethod.Post,
            $"repos/{projectPath}/pulls/{number}/comments?access_token={Uri.EscapeDataString(token)}",
            new { body },
            cancellationToken);
    }

    public async Task<ReviewInfo?> GetReviewAsync(string projectPath, int number, CancellationToken cancellationToken = default)
    {
        var token = RequireToken(projectPath);
        using var document = await SendAsync(
            HttpMethod.Get,
            $"repos/{projectPath}/pulls/{number}?access_token={Uri.EscapeDataString(token)}",
            null,
            cancellationToken);
        var root = document.RootElement;
        return new ReviewInfo(
            root.GetProperty("number").GetInt32(),
            root.GetProperty("html_url").GetString() ?? string.Empty,
            root.GetProperty("state").GetString() ?? "open");
    }

    public async Task MergeAsync(string projectPath, int number, string? expectedSha, CancellationToken cancellationToken = default)
    {
        var token = RequireToken(projectPath);
        using var _ = await SendAsync(
            HttpMethod.Put,
            $"repos/{projectPath}/pulls/{number}/merge?access_token={Uri.EscapeDataString(token)}",
            new { merge_method = "merge" },
            cancellationToken);
    }

    public Task<IReadOnlyList<string>> GetChecksAsync(string projectPath, int number, CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    private string RequireToken(string projectPath)
    {
        var reference = _config.Tokens.TryGetValue(projectPath, out var projectToken)
            ? projectToken
            : _config.TokenRef;
        var token = string.IsNullOrWhiteSpace(reference) ? null : _secrets.Get(reference);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException(
                $"Gitee token is not configured for '{projectPath}'. Set scm.providers.gitee.tokenRef or tokens.");
        }

        return token;
    }

    private async Task<JsonDocument> SendAsync(
        HttpMethod method,
        string relativePath,
        object? body,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, relativePath);
        request.Headers.Add("User-Agent", "autofix");
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await _http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("Gitee {Method} {Path} failed: {Status} {Body}", method, relativePath, (int)response.StatusCode, text);
            throw new InvalidOperationException($"Gitee API {method} {relativePath} failed: {(int)response.StatusCode} {text}");
        }

        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
    }
}
