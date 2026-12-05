using CheeseGit.Core.Git;

namespace CheeseGit.Core.Diff;

/// <summary>
/// The old side of a diff, split into lines, for showing the unchanged lines a diff leaves out.
/// Lines between hunks are the same on both sides, so the old blob serves for both; it is in the
/// object database for every kind of diff, unlike a working-tree file (which would also skip the
/// clean filter and autocrlf that git applied before diffing).
/// </summary>
public sealed class ContextSource
{
    private ContextSource(Oid blob, List<byte[]> lines, bool lastLineHasNoNewline)
    {
        this.Blob = blob;
        this.Lines = lines;
        this.LastLineHasNoNewline = lastLineHasNoNewline;
    }

    public Oid Blob { get; }

    /// <summary>Line content as <see cref="DiffLine.Content"/> holds it: without '\n', a '\r' kept.</summary>
    public IReadOnlyList<byte[]> Lines { get; }

    /// <summary>The file does not end with a newline, so its last line is shown with the "no newline" marker.</summary>
    public bool LastLineHasNoNewline { get; }

    public static ContextSource Parse(Oid blob, ReadOnlySpan<byte> content)
    {
        var lines = new List<byte[]>();
        while (!content.IsEmpty)
        {
            var end = content.IndexOf((byte)'\n');
            if (end < 0)
            {
                lines.Add(content.ToArray());
                return new ContextSource(blob, lines, true);
            }
            lines.Add(content[..end].ToArray());
            content = content[(end + 1)..];
        }
        return new ContextSource(blob, lines, false);
    }
}

/// <summary>
/// Unchanged lines a diff leaves out: old lines <see cref="OldStart"/>..<see cref="OldEnd"/>
/// (inclusive, 1-based), which are new lines from <see cref="NewStart"/>. <see cref="Before"/> is
/// the index of the hunk that follows, or the hunk count for the lines after the last hunk.
/// </summary>
public readonly record struct DiffGap(int Before, int OldStart, int OldEnd, int NewStart)
{
    public int Count => this.OldEnd - this.OldStart + 1;

    /// <summary>The new line number of old line <paramref name="oldLine"/> inside this gap.</summary>
    public int NewLine(int oldLine) => this.NewStart + (oldLine - this.OldStart);
}

public static class DiffGaps
{
    /// <summary>The non-empty gaps around the hunks of <paramref name="diff"/>, in order.</summary>
    public static IReadOnlyList<DiffGap> Compute(FileDiff diff, int oldLineCount)
    {
        var gaps = new List<DiffGap>();
        // The last old and new line covered so far.
        int oldDone = 0, newDone = 0;
        for (var h = 0; h < diff.Hunks.Count; h++)
        {
            var hunk = diff.Hunks[h];
            // An empty side's start is the line before the hunk (0 at the top of the file).
            var oldFirst = hunk.OldCount == 0 ? hunk.OldStart + 1 : hunk.OldStart;
            if (oldFirst - 1 > oldDone) gaps.Add(new DiffGap(h, oldDone + 1, oldFirst - 1, newDone + 1));
            oldDone = hunk.OldCount == 0 ? hunk.OldStart : hunk.OldStart + hunk.OldCount - 1;
            newDone = hunk.NewCount == 0 ? hunk.NewStart : hunk.NewStart + hunk.NewCount - 1;
        }
        if (oldLineCount > oldDone) gaps.Add(new DiffGap(diff.Hunks.Count, oldDone + 1, oldLineCount, newDone + 1));
        return gaps;
    }
}
