using System.Text.RegularExpressions;
using ReviewPilot.Core.Diff;

namespace ReviewPilot.Core.Review;

/// <summary>Rule-based reviewer for demo mode and as a cheap first pass (secrets, blocking async, swallowed exceptions...).</summary>
public sealed partial class HeuristicReviewer : IReviewer
{
    private sealed record Rule(Regex Pattern, string Severity, string Category, string Comment, bool SkipTests = false);

    private static readonly Rule[] Rules =
    [
        new(SecretRegex(), "critical", "security", "Possible hard-coded secret. Move it to configuration/secret storage and rotate the exposed value."),
        new(BlockingRegex(), "major", "concurrency", "Blocking on a Task (.Result/.Wait()) can deadlock and exhausts the thread pool under load. Use await."),
        new(EmptyCatchRegex(), "major", "error-handling", "Exception is swallowed silently. Log it, handle a specific exception type, or let it propagate."),
        new(AsyncVoidRegex(), "major", "concurrency", "async void methods cannot be awaited and crash the process on exceptions. Return Task instead (except event handlers)."),
        new(SqlConcatRegex(), "critical", "security", "SQL built with string concatenation/interpolation is vulnerable to injection. Use parameters."),
        new(ConsoleRegex(), "minor", "maintainability", "Console output in application code; use ILogger so logs are structured and filterable.", SkipTests: true),
        new(TodoRegex(), "nit", "maintainability", "TODO/FIXME added in this change; consider tracking it in an issue."),
    ];

    public string Name => "heuristic";

    public Task<ReviewResult> ReviewAsync(IReadOnlyList<FileDiff> files, string? title, CancellationToken ct)
    {
        var comments = new List<ReviewComment>();
        foreach (var f in files)
        {
            var isTest = f.Path.Contains("test", StringComparison.OrdinalIgnoreCase);
            foreach (var line in f.AddedLines)
            {
                var rule = Rules.FirstOrDefault(r => !(r.SkipTests && isTest) && r.Pattern.IsMatch(line.Content));
                if (rule is not null) comments.Add(new ReviewComment(f.Path, line.NewLine, rule.Severity, rule.Category, rule.Comment, null));
            }
        }
        var summary = comments.Count == 0
            ? $"Reviewed {files.Count} file(s): no issues found by the heuristic rules."
            : $"Reviewed {files.Count} file(s): {comments.Count} issue(s), {comments.Count(c => c.Severity == "critical")} critical.";
        return Task.FromResult(new ReviewResult(summary, comments));
    }

    [GeneratedRegex(@"(?i)(sk-ant-[a-z0-9_-]{10,}|sk-(proj-)?[a-z0-9]{20,}|AKIA[0-9A-Z]{16}|(password|passwd|secret|api[_-]?key)\s*[=:]\s*[""'][^""']{6,}[""'])")]
    private static partial Regex SecretRegex();

    [GeneratedRegex(@"\.(Result\b|Wait\(\)|GetAwaiter\(\)\.GetResult\(\))")]
    private static partial Regex BlockingRegex();

    [GeneratedRegex(@"catch\s*(\([^)]*\))?\s*\{\s*\}")]
    private static partial Regex EmptyCatchRegex();

    [GeneratedRegex(@"\basync\s+void\s+\w+\s*\((?![^)]*EventArgs)")]
    private static partial Regex AsyncVoidRegex();

    [GeneratedRegex(@"(?i)(""\s*(select|insert|update|delete)\b[^""]*""\s*\+|\$""\s*(select|insert|update|delete)\b[^""]*\{)")]
    private static partial Regex SqlConcatRegex();

    [GeneratedRegex(@"\bConsole\.Write(Line)?\(")]
    private static partial Regex ConsoleRegex();

    [GeneratedRegex(@"//\s*(TODO|FIXME|HACK)\b")]
    private static partial Regex TodoRegex();
}
