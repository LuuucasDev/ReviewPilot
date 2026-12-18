using ReviewPilot.Core.Diff;

namespace ReviewPilot.Core.Review;

public interface IReviewer
{
    string Name { get; }
    Task<ReviewResult> ReviewAsync(IReadOnlyList<FileDiff> files, string? title, CancellationToken ct);
}
