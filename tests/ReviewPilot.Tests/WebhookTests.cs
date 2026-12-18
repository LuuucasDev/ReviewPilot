using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ReviewPilot.Core.GitHub;
using ReviewPilot.Core.Review;

namespace ReviewPilot.Tests;

public sealed class WebhookTests : IClassFixture<WebhookTests.Factory>
{
    private const string Secret = "test-secret";
    private readonly Factory _factory;

    public WebhookTests(Factory factory) => _factory = factory;

    public sealed class Factory : WebApplicationFactory<Program>
    {
        public FakeGitHub GitHub { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("GitHub:WebhookSecret", Secret);
            builder.ConfigureServices(s =>
            {
                s.RemoveAll<IGitHubClient>();
                s.AddSingleton<IGitHubClient>(GitHub);
            });
        }
    }

    public sealed class FakeGitHub : IGitHubClient
    {
        public ConcurrentBag<(string Repo, int Number, string Sha, string Body, IReadOnlyList<ReviewComment> Comments)> Posted { get; } = [];

        public Task<string> GetPullRequestDiffAsync(string repository, int number, CancellationToken ct) => Task.FromResult(DiffAndReviewTests.SampleDiff);

        public Task PostReviewAsync(string repository, int number, string commitSha, string body, IReadOnlyList<ReviewComment> comments, CancellationToken ct)
        {
            Posted.Add((repository, number, commitSha, body, comments));
            return Task.CompletedTask;
        }
    }

    private static string Payload(int number, string sha, string action = "opened", bool draft = false) =>
        $$$"""{"action":"{{{action}}}","number":{{{number}}},"pull_request":{"title":"Add order sync","draft":{{{draft.ToString().ToLowerInvariant()}}},"head":{"sha":"{{{sha}}}"}},"repository":{"full_name":"acme/shop"}}""";

    private async Task<HttpResponseMessage> Send(string payload, string? signature = null)
    {
        var bytes = Encoding.UTF8.GetBytes(payload);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/github") { Content = new ByteArrayContent(bytes) };
        request.Headers.Add("X-GitHub-Event", "pull_request");
        request.Headers.Add("X-Hub-Signature-256", signature ?? WebhookSignature.Sign(Secret, bytes));
        return await _factory.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Invalid_signature_is_rejected()
    {
        var response = await Send(Payload(1, "aaa"), "sha256=" + new string('0', 64));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Opened_pull_request_is_reviewed_and_comments_are_posted_once_per_commit()
    {
        (await Send(Payload(42, "sha-42"))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await Send(Payload(42, "sha-42"))).StatusCode.Should().Be(HttpStatusCode.OK, "GitHub redeliveries must not trigger a second review");

        for (var i = 0; i < 50 && !_factory.GitHub.Posted.Any(p => p.Number == 42); i++) await Task.Delay(100, TestContext.Current.CancellationToken);

        var posted = _factory.GitHub.Posted.Where(p => p.Number == 42).Should().ContainSingle().Subject;
        posted.Sha.Should().Be("sha-42");
        posted.Body.Should().Contain("ReviewPilot").And.Contain("package-lock.json");
        posted.Comments.Should().Contain(c => c.Line == 17 && c.Category == "security");
    }

    [Fact]
    public async Task Draft_pull_requests_and_closed_events_are_ignored()
    {
        (await Send(Payload(7, "sha-7", draft: true))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Send(Payload(8, "sha-8", action: "closed"))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public void Github_comment_format_includes_severity_and_suggestion()
    {
        var text = GitHubRestClient.Format(new ReviewComment("a.cs", 1, "critical", "security", "Use parameters.", "cmd.Parameters.Add(id);"));

        text.Should().StartWith("🔴 **critical** · security").And.Contain("```suggestion\ncmd.Parameters.Add(id);\n```");
    }
}
