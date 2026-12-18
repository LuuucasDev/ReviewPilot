using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace ReviewPilot.Core.GitHub;

public sealed record PullRequestEvent(
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("number")] int Number,
    [property: JsonPropertyName("pull_request")] PullRequestInfo PullRequest,
    [property: JsonPropertyName("repository")] RepositoryInfo Repository);

public sealed record PullRequestInfo(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("draft")] bool Draft,
    [property: JsonPropertyName("head")] CommitRef Head);

public sealed record CommitRef([property: JsonPropertyName("sha")] string Sha);

public sealed record RepositoryInfo([property: JsonPropertyName("full_name")] string FullName);

public sealed record ReviewJob(string Repository, int Number, string Title, string HeadSha);

public interface IGitHubClient
{
    Task<string> GetPullRequestDiffAsync(string repository, int number, CancellationToken ct);
    Task PostReviewAsync(string repository, int number, string commitSha, string body, IReadOnlyList<Review.ReviewComment> comments, CancellationToken ct);
}

/// <summary>Validates the X-Hub-Signature-256 header (HMAC-SHA256 of the raw body with the webhook secret).</summary>
public static class WebhookSignature
{
    public static bool IsValid(string secret, byte[] body, string? header)
    {
        if (string.IsNullOrEmpty(secret) || header is null || !header.StartsWith("sha256=", StringComparison.Ordinal)) return false;
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body);
        byte[] received;
        try { received = Convert.FromHexString(header[7..]); }
        catch (FormatException) { return false; }
        return CryptographicOperations.FixedTimeEquals(expected, received); // constant time: no timing side-channel
    }

    public static string Sign(string secret, byte[] body) =>
        "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));
}
