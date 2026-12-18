using ReviewPilot.Core.Diff;
using ReviewPilot.Core.Review;

namespace ReviewPilot.Tests;

public class DiffAndReviewTests
{
    public static string SampleDiff => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", "pr.diff"));

    [Fact]
    public void Parser_maps_added_lines_to_new_file_line_numbers()
    {
        var files = DiffParser.Parse(SampleDiff);

        files.Select(f => f.Path).Should().Equal("src/Orders/OrderService.cs", "src/Orders/Notifier.cs", "package-lock.json");
        var service = files[0];
        service.AddedLines.First().NewLine.Should().Be(13);
        service.AddedLines.Single(l => l.Content.Contains("SELECT")).NewLine.Should().Be(17);
        service.IsCommentable(10).Should().BeTrue("context lines on the new side can be commented");
        service.IsCommentable(200).Should().BeFalse();
        files[1].AddedLines.Should().HaveCount(8);
    }

    [Fact]
    public void Lock_files_and_deleted_files_are_skipped()
    {
        var files = DiffParser.Parse(SampleDiff);

        FileFilter.Check(files[2]).Should().Be((false, "generated or lock file"));
        FileFilter.Check(new FileDiff("a.cs", true, false, [])).Review.Should().BeFalse();
        FileFilter.Check(files[0]).Review.Should().BeTrue();
    }

    [Fact]
    public async Task Heuristic_reviewer_finds_the_planted_issues()
    {
        var review = await new ReviewService(new HeuristicReviewer()).ReviewDiffAsync(SampleDiff, "Add order sync", TestContext.Current.CancellationToken);

        review.Comments.Select(c => (c.Line, c.Category)).Should().Contain([(13, "security"), (17, "security"), (23, "concurrency"), (3, "concurrency")]);
        review.Comments[0].Severity.Should().Be("critical", "comments are sorted by severity");
        review.Skipped.Should().ContainSingle(s => s.Path == "package-lock.json");
    }

    [Fact]
    public async Task Comments_on_lines_outside_the_diff_or_unknown_files_are_discarded()
    {
        var reviewer = new StubReviewer(new ReviewResult("x",
        [
            new("src/Orders/OrderService.cs", 17, "critical", "security", "SQL injection", null),
            new("src/Orders/OrderService.cs", 999, "major", "bug", "hallucinated line", null),
            new("src/Other.cs", 1, "major", "bug", "file not in diff", null),
            new("src/Orders/OrderService.cs", 17, "critical", "security", "duplicate", null),
            new("src/Orders/Notifier.cs", 5, "weird", "maintainability", "unknown severity is normalised", null),
        ]));

        var review = await new ReviewService(reviewer).ReviewDiffAsync(SampleDiff, null, TestContext.Current.CancellationToken);

        review.Comments.Should().HaveCount(2);
        review.Discarded.Should().Be(3);
        review.Comments.Single(c => c.Path.EndsWith("Notifier.cs", StringComparison.Ordinal)).Severity.Should().Be("minor");
    }

    private sealed class StubReviewer(ReviewResult result) : IReviewer
    {
        public string Name => "stub";
        public Task<ReviewResult> ReviewAsync(IReadOnlyList<FileDiff> files, string? title, CancellationToken ct) => Task.FromResult(result);
    }
}
