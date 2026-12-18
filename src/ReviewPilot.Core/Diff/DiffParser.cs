using System.Text.RegularExpressions;

namespace ReviewPilot.Core.Diff;

public sealed record DiffLine(int NewLine, string Content, bool Added);

/// <summary>A file in a unified diff. Only lines on the new (RIGHT) side can receive review comments.</summary>
public sealed record FileDiff(string Path, bool Deleted, bool Binary, IReadOnlyList<DiffLine> Lines)
{
    public IEnumerable<DiffLine> AddedLines => Lines.Where(l => l.Added);
    public bool IsCommentable(int line) => Lines.Any(l => l.NewLine == line);
}

public static partial class DiffParser
{
    public static IReadOnlyList<FileDiff> Parse(string diff)
    {
        var files = new List<FileDiff>();
        string? path = null;
        bool deleted = false, binary = false;
        var lines = new List<DiffLine>();
        var newLine = 0;

        void Flush()
        {
            if (path is not null) files.Add(new FileDiff(path, deleted, binary, lines.ToList()));
            lines.Clear();
            deleted = binary = false;
        }

        foreach (var raw in diff.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (raw.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                Flush();
                var m = GitHeader().Match(raw);
                path = m.Success ? m.Groups["b"].Value : null;
                continue;
            }
            if (raw.StartsWith("+++ ", StringComparison.Ordinal))
            {
                if (raw == "+++ /dev/null") deleted = true;
                else path = raw[4..].StartsWith("b/", StringComparison.Ordinal) ? raw[6..] : raw[4..];
                continue;
            }
            if (raw.StartsWith("--- ", StringComparison.Ordinal) || raw.StartsWith("index ", StringComparison.Ordinal)) continue;
            if (raw.StartsWith("Binary files", StringComparison.Ordinal)) { binary = true; continue; }

            var hunk = HunkHeader().Match(raw);
            if (hunk.Success) { newLine = int.Parse(hunk.Groups["start"].Value, System.Globalization.CultureInfo.InvariantCulture); continue; }
            if (path is null || newLine == 0) continue;

            if (raw.StartsWith('+')) lines.Add(new DiffLine(newLine++, raw[1..], true));
            else if (raw.StartsWith(' ')) lines.Add(new DiffLine(newLine++, raw[1..], false));
            // '-' lines exist only on the old side; "\ No newline" is metadata
        }
        Flush();
        return files;
    }

    [GeneratedRegex(@"^diff --git a/(?<a>.+?) b/(?<b>.+)$")]
    private static partial Regex GitHeader();

    [GeneratedRegex(@"^@@ -\d+(?:,\d+)? \+(?<start>\d+)(?:,\d+)? @@")]
    private static partial Regex HunkHeader();
}

/// <summary>Skips files that are noise for a reviewer (and expensive for the model).</summary>
public static class FileFilter
{
    private static readonly string[] SkippedSuffixes = [".lock", ".min.js", ".min.css", ".map", ".svg", ".png", ".jpg", ".snap", ".Designer.cs", ".g.cs"];
    private static readonly string[] SkippedNames = ["package-lock.json", "yarn.lock", "pnpm-lock.yaml", "packages.lock.json", "go.sum"];
    private static readonly string[] SkippedDirs = ["node_modules/", "vendor/", "dist/", "bin/", "obj/", "Migrations/"];
    public const int MaxAddedLines = 800;

    public static (bool Review, string? Reason) Check(FileDiff file)
    {
        if (file.Deleted) return (false, "deleted");
        if (file.Binary) return (false, "binary");
        var name = Path.GetFileName(file.Path);
        if (SkippedNames.Contains(name, StringComparer.OrdinalIgnoreCase) || SkippedSuffixes.Any(s => file.Path.EndsWith(s, StringComparison.OrdinalIgnoreCase)))
            return (false, "generated or lock file");
        if (SkippedDirs.Any(d => file.Path.Contains(d, StringComparison.OrdinalIgnoreCase))) return (false, "vendored or generated directory");
        if (!file.AddedLines.Any()) return (false, "no added lines");
        if (file.AddedLines.Count() > MaxAddedLines) return (false, $"too large (> {MaxAddedLines} added lines)");
        return (true, null);
    }
}
