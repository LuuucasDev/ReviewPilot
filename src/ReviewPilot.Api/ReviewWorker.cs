using System.Collections.Concurrent;
using System.Threading.Channels;
using ReviewPilot.Core.GitHub;
using ReviewPilot.Core.Review;

namespace ReviewPilot.Api;

public sealed class ReviewBacklog
{
    private readonly Channel<ReviewJob> _channel = Channel.CreateBounded<ReviewJob>(new BoundedChannelOptions(100) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly ConcurrentDictionary<string, byte> _seen = new();

    /// <summary>Returns false if this commit was already queued (GitHub retries webhooks; we must not review twice).</summary>
    public bool TryEnqueue(ReviewJob job) => _seen.TryAdd($"{job.Repository}#{job.Number}@{job.HeadSha}", 0) && _channel.Writer.TryWrite(job);

    public ChannelReader<ReviewJob> Reader => _channel.Reader;
}

public sealed record ProcessedReview(ReviewJob Job, PullRequestReview Review, bool Posted, DateTimeOffset At);

/// <summary>Reviews pull requests in the background so the webhook can answer GitHub within its 10 s timeout.</summary>
public sealed partial class ReviewWorker(ReviewBacklog queue, IServiceScopeFactory scopes, IConfiguration config, ILogger<ReviewWorker> logger) : BackgroundService
{
    private readonly ConcurrentQueue<ProcessedReview> _history = new();

    public IReadOnlyList<ProcessedReview> History => _history.Reverse().ToList();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var github = scope.ServiceProvider.GetRequiredService<IGitHubClient>();
                var service = scope.ServiceProvider.GetRequiredService<ReviewService>();

                var diff = await github.GetPullRequestDiffAsync(job.Repository, job.Number, stoppingToken);
                var review = await service.ReviewDiffAsync(diff, job.Title, stoppingToken);

                var post = config.GetValue("GitHub:PostReviews", true);
                if (post)
                {
                    var body = $"🤖 **ReviewPilot** ({review.ReviewedBy})\n\n{review.Summary}" +
                        (review.Skipped.Count > 0 ? $"\n\n<sub>Skipped: {string.Join(", ", review.Skipped.Select(s => $"`{s.Path}` ({s.Reason})"))}</sub>" : string.Empty);
                    await github.PostReviewAsync(job.Repository, job.Number, job.HeadSha, body, review.Comments, stoppingToken);
                }
                _history.Enqueue(new ProcessedReview(job, review, post, DateTimeOffset.UtcNow));
                while (_history.Count > 50) _history.TryDequeue(out _);
                LogDone(logger, job.Repository, job.Number, review.Comments.Count);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogFailed(logger, job.Repository, job.Number, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Reviewed {Repo}#{Number}: {Count} comments")]
    private static partial void LogDone(ILogger logger, string repo, int number, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Review of {Repo}#{Number} failed")]
    private static partial void LogFailed(ILogger logger, string repo, int number, Exception ex);
}
