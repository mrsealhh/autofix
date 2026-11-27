using System.Net.Http.Json;
using System.Text.Json;
using Autofix.Application;
using Microsoft.Extensions.Logging;

namespace Autofix.Infrastructure;

public sealed class GitLabScmProvider : IScmProvider
{
    private readonly HttpClient _http;
    private readonly GitLabProviderConfig _config;
    private readonly ISecretStore _secrets;
    private readonly ILogger<GitLabScmProvider> _logger;

    public GitLabScmProvider(
        HttpClient http,
        GitLabProviderConfig config,
        ISecretStore secrets,
        ILogger<GitLabScmProvider> logger)
    {
        _http = http;
        _config = config;
        _secrets = secrets;
        _logger = logger;
    }

    public string Kind => "gitlab";

    public async Task<ReviewInfo> CreateReviewAsync(CreateReviewRequest request, CancellationToken cancellationToken = default)
    {
        var token = RequireToken(request.ProjectPath);
        var path = $"projects/{Uri.EscapeDataString(request.ProjectPath)}/merge_requests";
        var body = new
        {
            source_branch = request.SourceBranch,
            target_branch = request.TargetBranch,
            title = request.Title,
            description = request.Description,
            remove_source_branch = request.RemoveSourceBranch
        };

        using var document = await SendAsync(HttpMethod.Post, path, token, body, cancellationToken);
        var root = document.RootElement;
        return new ReviewInfo(
            root.GetProperty("iid").GetInt32(),
            root.GetProperty("web_url").GetString() ?? string.Empty,
            root.GetProperty("state").GetString() ?? "opened");
    }

    public async Task CommentAsync(string projectPath, int number, string body, CancellationToken cancellationToken = default)
    {
        var token = RequireToken(projectPath);
        var path = $"projects/{Uri.EscapeDataString(projectPath)}/merge_requests/{number}/notes";
        using var _ = await SendAsync(HttpMethod.Post, path, token, new { body }, cancellationToken);
    }

    public async Task<ReviewInfo?> GetReviewAsync(string projectPath, int number, CancellationToken cancellationToken = default)
    {
        var token = RequireToken(projectPath);
        var path = $"projects/{Uri.EscapeDataString(projectPath)}/merge_requests/{number}";
        using var document = await SendAsync(HttpMethod.Get, path, token, null, cancellationToken);
        var root = document.RootElement;
        return new ReviewInfo(
            root.GetProperty("iid").GetInt32(),
            root.GetProperty("web_url").GetString() ?? string.Empty,
            root.GetProperty("state").GetString() ?? "opened");
    }

    public async Task MergeAsync(string projectPath, int number, string? expectedSha, CancellationToken cancellationToken = default)
    {
        var token = RequireToken(projectPath);
        var path = $"projects/{Uri.EscapeDataString(projectPath)}/merge_requests/{number}/merge";
        var body = new Dictionary<string, object>
        {
            ["merge_when_pipeline_succeeds"] = true
        };
        if (!string.IsNullOrWhiteSpace(expectedSha))
        {
            body["sha"] = expectedSha;
        }

        using var _ = await SendAsync(HttpMethod.Put, path, token, body, cancellationToken);
    }

    public async Task<IReadOnlyList<string>> GetChecksAsync(string projectPath, int number, CancellationToken cancellationToken = default)
    {
        var token = RequireToken(projectPath);
        var path = $"projects/{Uri.EscapeDataString(projectPath)}/merge_requests/{number}/pipelines";
        using var document = await SendAsync(HttpMethod.Get, path, token, null, cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        return document.RootElement
            .EnumerateArray()
            .Select(p => p.TryGetProperty("status", out var status) ? status.GetString() ?? "unknown" : "unknown")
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
                $"GitLab token is not configured for '{projectPath}'. Set scm.providers.gitlab.tokenRef or tokens, then provide the secret via AUTOFIX_SECRET_* environment variable.");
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
        request.Headers.Add("PRIVATE-TOKEN", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await _http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("GitLab {Method} {Path} failed: {Status} {Body}", method, relativePath, (int)response.StatusCode, text);
            throw new InvalidOperationException($"GitLab API {method} {relativePath} failed: {(int)response.StatusCode} {text}");
        }

        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
    }
}

public sealed class ScmProviderFactory : IScmProviderFactory
{
    private readonly AutofixConfig _config;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ISecretStore _secrets;
    private readonly ILoggerFactory _loggerFactory;

    public ScmProviderFactory(
        AutofixConfig config,
        IHttpClientFactory httpClientFactory,
        ISecretStore secrets,
        ILoggerFactory loggerFactory)
    {
        _config = config;
        _httpClientFactory = httpClientFactory;
        _secrets = secrets;
        _loggerFactory = loggerFactory;
    }

    public IScmProvider? Create(string kind)
    {
        if (!string.Equals(kind, "gitlab", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!_config.Scm.Providers.TryGetValue("gitlab", out var provider))
        {
            return null;
        }

        var http = _httpClientFactory.CreateClient("gitlab");
        http.BaseAddress = new Uri(provider.BaseUrl.TrimEnd('/') + "/api/v4/");
        http.Timeout = TimeSpan.FromSeconds(60);
        return new GitLabScmProvider(http, provider, _secrets, _loggerFactory.CreateLogger<GitLabScmProvider>());
    }
}
