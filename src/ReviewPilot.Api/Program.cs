using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.RateLimiting;
using Anthropic;
using Anthropic.Core;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.AI;
using ReviewPilot.Api;
using ReviewPilot.Core.GitHub;
using ReviewPilot.Core.Review;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

var apiKey = builder.Configuration["Anthropic:ApiKey"];
if (string.IsNullOrWhiteSpace(apiKey))
{
    builder.Services.AddSingleton<IReviewer, HeuristicReviewer>();
}
else
{
    builder.Services.AddChatClient(_ => new AnthropicClient(new ClientOptions { ApiKey = apiKey })
            .AsIChatClient(builder.Configuration["Anthropic:Model"] ?? "claude-sonnet-5-5", 8192))
        .UseLogging()
        .UseOpenTelemetry(sourceName: "ReviewPilot.AI", configure: c => c.EnableSensitiveData = false);
    builder.Services.AddSingleton<IReviewer, ClaudeReviewer>();
}
builder.Services.AddSingleton<ReviewService>();
builder.Services.AddHttpClient<IGitHubClient, GitHubRestClient>(c =>
{
    c.BaseAddress = new Uri("https://api.github.com/");
    c.DefaultRequestHeaders.UserAgent.ParseAdd("ReviewPilot/1.0");
    c.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    if (builder.Configuration["GitHub:Token"] is { Length: > 0 } token)
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
});
builder.Services.AddSingleton<ReviewBacklog>();
builder.Services.AddSingleton<ReviewWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ReviewWorker>());

builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("ai", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseRateLimiter();
app.MapOpenApi();
app.MapScalarApiReference(o => o.WithTitle("ReviewPilot API"));
app.MapHealthChecks("/health");
app.MapGet("/", () => Results.Redirect("/scalar")).ExcludeFromDescription();

string[] reviewActions = ["opened", "synchronize", "reopened", "ready_for_review"];

app.MapPost("/webhooks/github", async Task<Results<Accepted, Ok<string>, UnauthorizedHttpResult, BadRequest<string>>> (HttpRequest request, ReviewBacklog queue, IConfiguration config, CancellationToken ct) =>
    {
        using var ms = new MemoryStream();
        await request.Body.CopyToAsync(ms, ct);
        var body = ms.ToArray();

        if (!WebhookSignature.IsValid(config["GitHub:WebhookSecret"] ?? string.Empty, body, request.Headers["X-Hub-Signature-256"]))
            return TypedResults.Unauthorized();

        if (request.Headers["X-GitHub-Event"] != "pull_request") return TypedResults.Ok("ignored: event");

        var evt = JsonSerializer.Deserialize<PullRequestEvent>(body);
        if (evt is null) return TypedResults.BadRequest("invalid payload");
        if (!reviewActions.Contains(evt.Action) || evt.PullRequest.Draft) return TypedResults.Ok($"ignored: {evt.Action}");

        var queued = queue.TryEnqueue(new ReviewJob(evt.Repository.FullName, evt.Number, evt.PullRequest.Title, evt.PullRequest.Head.Sha));
        return queued ? TypedResults.Accepted((string?)null) : TypedResults.Ok("ignored: already reviewed this commit");
    })
    .WithTags("GitHub").WithSummary("GitHub webhook (pull_request). Verifies the HMAC signature, queues the review and returns 202.");

app.MapPost("/api/v1/reviews", async Task<Results<Ok<PullRequestReview>, ProblemHttpResult>> (DiffRequest req, ReviewService service, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(req.Diff) || req.Diff.Length > 500_000
            ? TypedResults.Problem("Send a unified diff (max 500 KB).", statusCode: StatusCodes.Status400BadRequest)
            : TypedResults.Ok(await service.ReviewDiffAsync(req.Diff, req.Title, ct)))
    .RequireRateLimiting("ai").WithTags("Reviews")
    .WithSummary("Reviews a unified diff directly (e.g. `git diff main | curl ...`) without GitHub.");

app.MapGet("/api/v1/reviews/recent", (ReviewWorker worker) => worker.History).WithTags("Reviews").WithSummary("Last reviews processed from webhooks.");

app.Run();

public partial class Program;
