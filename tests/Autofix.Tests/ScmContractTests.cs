using System.Net;
using System.Text;
using Autofix.Application;
using Autofix.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Autofix.Tests;

public sealed class ScmContractTests
{
    [Fact]
    public async Task GitLab_provider_uses_expected_endpoints_and_payloads()
    {
        var handler = new RecordingHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path.EndsWith("/merge_requests", StringComparison.Ordinal))
            {
                return Json("""{"iid":12,"web_url":"https://gitlab.example.com/group/backend/-/merge_requests/12","state":"opened"}""");
            }

            if (request.Method == HttpMethod.Get && path.EndsWith("/pipelines", StringComparison.Ordinal))
            {
                return Json("""[{"status":"success"},{"status":"failed"}]""");
            }

            return Json("{}");
        });

        var http = new HttpClient(handler) { BaseAddress = new Uri("https://gitlab.example.com/api/v4/") };
        var provider = new GitLabScmProvider(
            http,
            new ScmProviderConfig { TokenRef = "gitlab-token" },
            new StubSecrets(),
            NullLogger<GitLabScmProvider>.Instance);

        var review = await provider.CreateReviewAsync(new CreateReviewRequest(
            "group/backend",
            "autofix/task-1",
            "main",
            "Autofix change",
            "body",
            true));
        Assert.Equal(12, review.Number);
        Assert.Equal("opened", review.State);

        var create = handler.Requests[0];
        Assert.Equal("https://gitlab.example.com/api/v4/projects/group%2Fbackend/merge_requests", create.Url);
        Assert.Equal("secret", create.PrivateToken);
        Assert.Contains("\"source_branch\":\"autofix/task-1\"", create.Body);
        Assert.Contains("\"target_branch\":\"main\"", create.Body);
        Assert.Contains("\"remove_source_branch\":true", create.Body);

        var checks = await provider.GetChecksAsync("group/backend", 12);
        Assert.Equal(new[] { "success", "failed" }, checks);

        await provider.MergeAsync("group/backend", 12, "sha-1");
        var merge = handler.Requests.Last();
        Assert.Equal("PUT", merge.Method);
        Assert.EndsWith("/projects/group%2Fbackend/merge_requests/12/merge", merge.Url, StringComparison.Ordinal);
        Assert.Contains("\"merge_when_pipeline_succeeds\":true", merge.Body);
        Assert.Contains("\"sha\":\"sha-1\"", merge.Body);
    }

    [Fact]
    public async Task GitHub_provider_reads_head_commit_checks_and_pins_merge_sha()
    {
        var handler = new RecordingHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path.EndsWith("/pulls", StringComparison.Ordinal))
            {
                return Json("""{"number":5,"html_url":"https://github.com/owner/repo/pull/5","state":"open"}""");
            }

            if (path.EndsWith("/pulls/5", StringComparison.Ordinal))
            {
                return Json("""{"number":5,"html_url":"https://github.com/owner/repo/pull/5","state":"open","head":{"sha":"head-sha"}}""");
            }

            if (path.Contains("/commits/head-sha/check-runs", StringComparison.Ordinal))
            {
                return Json("""{"check_runs":[{"conclusion":"success"},{"conclusion":"failure"},{"status":"in_progress"}]}""");
            }

            return Json("{}");
        });

        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") };
        var provider = new GitHubScmProvider(
            http,
            new ScmProviderConfig { TokenRef = "github-token" },
            new StubSecrets(),
            NullLogger<GitHubScmProvider>.Instance);

        var review = await provider.CreateReviewAsync(new CreateReviewRequest(
            "owner/repo",
            "autofix/task-1",
            "main",
            "Autofix change",
            "body",
            true));
        Assert.Equal(5, review.Number);

        var create = handler.Requests[0];
        Assert.Equal("https://api.github.com/repos/owner/repo/pulls", create.Url);
        Assert.Equal("Bearer secret", create.Authorization);
        Assert.Contains("\"head\":\"autofix/task-1\"", create.Body);
        Assert.Contains("\"base\":\"main\"", create.Body);

        var checks = await provider.GetChecksAsync("owner/repo", 5);
        Assert.Equal(new[] { "success", "failure", "in_progress" }, checks);

        await provider.MergeAsync("owner/repo", 5, "head-sha");
        var merge = handler.Requests.Last();
        Assert.Equal("PUT", merge.Method);
        Assert.EndsWith("/repos/owner/repo/pulls/5/merge", merge.Url, StringComparison.Ordinal);
        Assert.Contains("\"merge_method\":\"merge\"", merge.Body);
        Assert.Contains("\"sha\":\"head-sha\"", merge.Body);
    }

    [Fact]
    public async Task Gitee_provider_sends_token_in_query_and_reports_no_checks()
    {
        var handler = new RecordingHandler(request =>
        {
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/pulls", StringComparison.Ordinal))
            {
                return Json("""{"number":9,"html_url":"https://gitee.com/owner/repo/pulls/9","state":"open"}""");
            }

            return Json("{}");
        });

        var http = new HttpClient(handler) { BaseAddress = new Uri("https://gitee.example.com/api/v5/") };
        var provider = new GiteeScmProvider(
            http,
            new ScmProviderConfig { TokenRef = "gitee-token" },
            new StubSecrets(),
            NullLogger<GiteeScmProvider>.Instance);

        var review = await provider.CreateReviewAsync(new CreateReviewRequest(
            "owner/repo",
            "autofix/task-1",
            "main",
            "Autofix change",
            "body",
            true));
        Assert.Equal(9, review.Number);

        var create = handler.Requests[0];
        Assert.StartsWith("https://gitee.example.com/api/v5/repos/owner/repo/pulls", create.Url, StringComparison.Ordinal);
        Assert.Contains("access_token=secret", create.Url);
        Assert.Contains("\"head\":\"autofix/task-1\"", create.Body);
        Assert.Contains("\"base\":\"main\"", create.Body);

        Assert.Empty(await provider.GetChecksAsync("owner/repo", 9));
        await provider.MergeAsync("owner/repo", 9, "ignored");
        Assert.Equal("PUT", handler.Requests.Last().Method);
        Assert.Contains("access_token=secret", handler.Requests.Last().Url);
    }

    [Theory]
    [InlineData("https://github.com", "https://api.github.com/")]
    [InlineData("https://github.company.com", "https://github.company.com/api/v3/")]
    public async Task GitHub_factory_uses_api_host_only_for_public_github(string baseUrl, string expectedPrefix)
    {
        var handler = new RecordingHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/pulls/1", StringComparison.Ordinal)
                ? Json("""{"head":{"sha":"abc"}}""")
                : Json("""{"check_runs":[]}"""));
        var http = new HttpClient(handler);
        var factory = new ScmProviderFactory(
            new AutofixConfig
            {
                Scm = new ScmConfig
                {
                    Default = "github",
                    Providers = new Dictionary<string, ScmProviderConfig>
                    {
                        ["github"] = new() { BaseUrl = baseUrl, TokenRef = "github-token" }
                    }
                }
            },
            new StubHttpClientFactory(http),
            new StubSecrets(),
            NullLoggerFactory.Instance);

        var provider = factory.Create("github");
        Assert.NotNull(provider);
        await provider!.GetChecksAsync("owner/repo", 1);

        Assert.StartsWith(expectedPrefix, handler.Requests[0].Url, StringComparison.Ordinal);
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpClient _client;

        public StubHttpClientFactory(HttpClient client)
        {
            _client = client;
        }

        public HttpClient CreateClient(string name) => _client;
    }

    private sealed class StubSecrets : ISecretStore
    {
        public string? Get(string reference) => "secret";
    }

    private sealed record RecordedRequest(
        string Method,
        string Url,
        string? PrivateToken,
        string? Authorization,
        string Body);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        public List<RecordedRequest> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new RecordedRequest(
                request.Method.Method,
                request.RequestUri!.ToString(),
                request.Headers.TryGetValues("PRIVATE-TOKEN", out var privateToken) ? privateToken.FirstOrDefault() : null,
                request.Headers.TryGetValues("Authorization", out var authorization) ? authorization.FirstOrDefault() : null,
                body));
            return _respond(request);
        }
    }
}
