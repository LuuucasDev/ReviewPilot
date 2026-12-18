using System.ComponentModel;

namespace ReviewPilot.Core.Review;

[Description("Code review of a set of changed files.")]
public sealed record ReviewResult(
    [property: Description("2-3 sentence overview of the change and its main risks.")] string Summary,
    [property: Description("Actionable comments. Empty if the code is fine — do not invent problems.")] IReadOnlyList<ReviewComment> Comments);

public sealed record ReviewComment(
    [property: Description("File path exactly as given.")] string Path,
    [property: Description("Line number on the NEW file, taken from the [L123] prefix of an added (+) line.")] int Line,
    [property: Description("critical (bug/security in production), major, minor or nit.")] string Severity,
    [property: Description("bug, security, performance, concurrency, error-handling, maintainability or tests.")] string Category,
    [property: Description("What is wrong and why it matters, in 1-3 sentences.")] string Comment,
    [property: Description("Optional replacement code for that line.")] string? Suggestion);

public sealed record SkippedFile(string Path, string Reason);

public sealed record PullRequestReview(string Summary, IReadOnlyList<ReviewComment> Comments, IReadOnlyList<SkippedFile> Skipped, int Discarded, string ReviewedBy);
