using System.Net;
using System.Text;
using Autofix.Application;
using Autofix.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Autofix.Tests;

public sealed class ScmProviderTests
{
    [Fact]
    public async Task Github_creates_pull_request_with_bearer_token()
    {
        var handler = new RecordingHandler("""{"number":12,"html_url":"https://github.com/ho/backend/pull/12","state":"open"}""");
        var factory = new FakeHttpClientFactory(handler);
        var provider = CreateFactory("github", "https://github.com", "secret:github", factory)
            .Create("github");

        var review = await provider!.CreateReviewAsync(new CreateReviewRequest(
            "ho/backend", "feature/x", "main", "title", "body"));

        Assert.Equal(12, review.Number);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.EndsWith("/repos/ho/backend/pulls", request.Uri!.AbsolutePath);
        Assert.Equal("Bearer token-github", request.Authorization);
        Assert.Contains("\"head\":\"feature/x\"", request.Body);
    }

    [Fact]
    public async Task Gitlab_uses_api_v4_and_private_token()
    {
        var handler = new RecordingHandler("""{"iid":7,"web_url":"https://gitlab/ho/backend/-/merge_requests/7","state":"opened"}""");
        var factory = new FakeHttpClientFactory(handler);
        var provider = CreateFactory("gitlab", "https://gitlab.company.com", "secret:gitlab", factory)
            .Create("gitlab");

        var review = await provider!.CreateReviewAsync(new CreateReviewRequest(
            "ho/backend", "feature/x", "main", "title", "body"));

        Assert.Equal(7, review.Number);
        var request = Assert.Single(handler.Requests);
        Assert.StartsWith("/api/v4/projects/", request.Uri!.AbsolutePath);
        Assert.Equal("token-gitlab", request.PrivateToken);
    }

    [Fact]
    public async Task Gitee_uses_access_token_query()
    {
        var handler = new RecordingHandler("""{"number":3,"html_url":"https://gitee.com/ho/backend/pulls/3","state":"open"}""");
        var factory = new FakeHttpClientFactory(handler);
        var provider = CreateFactory("gitee", "https://gitee.com", "secret:gitee", factory)
            .Create("gitee");

        var review = await provider!.CreateReviewAsync(new CreateReviewRequest(
            "ho/backend", "feature/x", "main", "title", "body"));

        Assert.Equal(3, review.Number);
        var request = Assert.Single(handler.Requests);
        Assert.Contains("access_token=token-gitee", request.Uri!.Query);
        Assert.Contains("/api/v5/repos/ho/backend/pulls", request.Uri.AbsolutePath);
    }

    private static ScmProviderFactory CreateFactory(
        string kind,
        string baseUrl,
        string tokenRef,
        IHttpClientFactory http)
    {
        var config = new AutofixConfig
        {
            Scm = new ScmConfig
            {
                Default = kind,
                Providers = new Dictionary<string, ScmProviderConfig>
                {
                    [kind] = new ScmProviderConfig
                    {
                        BaseUrl = baseUrl,
                        TokenRef = tokenRef
                    }
                }
            }
        };

        return new ScmProviderFactory(
            config,
            http,
            new StaticSecretStore(),
            NullLoggerFactory.Instance);
    }

    private sealed class StaticSecretStore : ISecretStore
    {
        public string? Get(string reference)
        {
            return reference switch
            {
                "secret:github" => "token-github",
                "secret:gitlab" => "token-gitlab",
                "secret:gitee" => "token-gitee",
                _ => "unknown"
            };
        }
    }

    private sealed class FakeHttpClientFactory : IHttpClientFactory
    {
        private readonly RecordingHandler _handler;

        public FakeHttpClientFactory(RecordingHandler handler)
        {
            _handler = handler;
        }

        public HttpClient CreateClient(string name)
        {
            return new HttpClient(_handler, disposeHandler: false)
            {
                BaseAddress = new Uri("http://localhost/")
            };
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly string _responseJson;

        public RecordingHandler(string responseJson)
        {
            _responseJson = responseJson;
        }

        public List<RecordedRequest> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri,
                request.Headers.Authorization?.ToString() ?? string.Empty,
                request.Headers.TryGetValues("PRIVATE-TOKEN", out var values) ? values.FirstOrDefault() ?? string.Empty : string.Empty,
                body));

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responseJson, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed record RecordedRequest(
        HttpMethod Method,
        Uri? Uri,
        string Authorization,
        string PrivateToken,
        string Body);
}
