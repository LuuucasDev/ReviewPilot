using System.Net.Http.Headers;
using System.Net.Http.Json;
using ReviewPilot.Core.Review;

namespace ReviewPilot.Core.GitHub;

public sealed class GitHubRestClient(HttpClient http) : IGitHubClient
{
    public async Task<string> GetPullRequestDiffAsync(string repository, int number, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"repos/{repository}/pulls/{number}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github.diff"));
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct);
    }

    public async Task PostReviewAsync(string repository, int number, string commitSha, string body, IReadOnlyList<ReviewComment> comments, CancellationToken ct)
    {
        var payload = new
        {
            commit_id = commitSha,
            @event = "COMMENT", // never approves or blocks: humans own the merge decision
            body,
            comments = comments.Select(c => new
            {
                path = c.Path,
                line = c.Line,
                side = "RIGHT",
                body = Format(c),
            }),
        };
        using var response = await http.PostAsJsonAsync($"repos/{repository}/pulls/{number}/reviews", payload, ct);
        response.EnsureSuccessStatusCode();
    }

    public static string Format(ReviewComment c)
    {
        var icon = c.Severity switch { "critical" => "🔴", "major" => "🟠", "minor" => "🟡", _ => "⚪" };
        var text = $"{icon} **{c.Severity}** · {c.Category}\n\n{c.Comment}";
        return c.Suggestion is { Length: > 0 } s ? $"{text}\n\n```suggestion\n{s}\n```" : text;
    }
}
