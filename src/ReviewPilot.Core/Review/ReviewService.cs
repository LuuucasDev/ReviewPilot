using ReviewPilot.Core.Diff;

namespace ReviewPilot.Core.Review;

/// <summary>
/// Filters files, runs the reviewer and keeps only comments GitHub can actually place: lines that
/// exist on the new side of the diff. Invalid or duplicated comments are discarded, never posted.
/// </summary>
public sealed class ReviewService(IReviewer reviewer)
{
    public const int MaxCommentsPerFile = 3;
    public const int MaxComments = 20;
    private static readonly string[] SeverityOrder = ["critical", "major", "minor", "nit"];

    public async Task<PullRequestReview> ReviewDiffAsync(string diff, string? title, CancellationToken ct)
    {
        var files = DiffParser.Parse(diff);
        var skipped = new List<SkippedFile>();
        var reviewable = new List<FileDiff>();
        foreach (var f in files)
        {
            var (ok, reason) = FileFilter.Check(f);
            if (ok) reviewable.Add(f); else skipped.Add(new SkippedFile(f.Path, reason!));
        }

        if (reviewable.Count == 0)
            return new PullRequestReview("Nothing to review.", [], skipped, 0, reviewer.Name);

        var result = await reviewer.ReviewAsync(reviewable, title, ct);
        var byPath = reviewable.ToDictionary(f => f.Path);

        var valid = result.Comments
            .Where(c => byPath.TryGetValue(c.Path, out var f) && f.IsCommentable(c.Line) && !string.IsNullOrWhiteSpace(c.Comment))
            .Select(c => c with { Severity = SeverityOrder.Contains(c.Severity) ? c.Severity : "minor" })
            .DistinctBy(c => (c.Path, c.Line, c.Category))
            .GroupBy(c => c.Path)
            .SelectMany(g => g.OrderBy(c => Array.IndexOf(SeverityOrder, c.Severity)).Take(MaxCommentsPerFile))
            .OrderBy(c => Array.IndexOf(SeverityOrder, c.Severity))
            .Take(MaxComments)
            .ToList();

        return new PullRequestReview(result.Summary, valid, skipped, result.Comments.Count - valid.Count, reviewer.Name);
    }
}
