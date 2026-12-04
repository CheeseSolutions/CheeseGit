using CheeseGit.Core.Diff;

namespace CheeseGit.App.Controls;

/// <summary>
/// Which of the lines a diff leaves out are shown: ranges of old line numbers. Kept by line number
/// rather than per gap, so a refresh that moves the hunks (the file was saved) keeps what is still
/// hidden-and-revealed, as long as the old side is the same blob.
/// </summary>
public sealed class LineRanges
{
    private readonly List<(int From, int To)> ranges = [];

    public bool IsEmpty => this.ranges.Count == 0;

    public void Clear() => this.ranges.Clear();

    /// <summary>Adds lines <paramref name="from"/>..<paramref name="to"/> (inclusive), merging with touching ranges.</summary>
    public void Add(int from, int to)
    {
        if (to < from) return;
        var merged = new List<(int From, int To)>(this.ranges.Count + 1);
        foreach (var r in this.ranges)
        {
            if (r.To < from - 1 || r.From > to + 1)
            {
                merged.Add(r);
                continue;
            }
            from = Math.Min(from, r.From);
            to = Math.Max(to, r.To);
        }
        merged.Add((from, to));
        merged.Sort();
        this.ranges.Clear();
        this.ranges.AddRange(merged);
    }

    /// <summary>How many lines from <paramref name="from"/> on are shown without a break, at most <paramref name="max"/>.</summary>
    public int RunFrom(int from, int max)
    {
        foreach (var r in this.ranges)
        {
            if (r.From <= from && from <= r.To) return Math.Min(max, r.To - from + 1);
        }
        return 0;
    }

    /// <summary>How many lines up to <paramref name="to"/> are shown without a break, at most <paramref name="max"/>.</summary>
    public int RunTo(int to, int max)
    {
        foreach (var r in this.ranges)
        {
            if (r.From <= to && to <= r.To) return Math.Min(max, to - r.From + 1);
        }
        return 0;
    }
}

/// <summary>What expanding a diff needs: the old side's lines, the gaps between hunks, and what is shown of them.</summary>
public sealed class DiffExpansion
{
    /// <summary>Lines one click of a step button shows.</summary>
    public const int Step = 20;

    public DiffExpansion(FileDiff diff, ContextSource source, LineRanges revealed)
    {
        this.Source = source;
        this.Revealed = revealed;
        this.Gaps = DiffGaps.Compute(diff, source.Lines.Count);
        this.before = new DiffGap?[diff.Hunks.Count + 1];
        foreach (var gap in this.Gaps) this.before[gap.Before] = gap;
    }

    private readonly DiffGap?[] before;

    /// <summary>The gap before hunk <paramref name="hunk"/>, or (for the hunk count) after the last hunk.</summary>
    public DiffGap? GapBefore(int hunk) => this.before[hunk];

    public ContextSource Source { get; }

    public IReadOnlyList<DiffGap> Gaps { get; }

    public LineRanges Revealed { get; }

    /// <summary>Lines shown at the top of a gap (below the previous hunk) and at its bottom (above the next).</summary>
    public (int Top, int Bottom) Shown(DiffGap gap)
    {
        var top = this.Revealed.RunFrom(gap.OldStart, gap.Count);
        var bottom = top == gap.Count ? 0 : this.Revealed.RunTo(gap.OldEnd, gap.Count - top);
        return (top, bottom);
    }

    public int Hidden(DiffGap gap)
    {
        var (top, bottom) = this.Shown(gap);
        return gap.Count - top - bottom;
    }
}

/// <summary>A step button on a gap's row; see <see cref="DiffExpansion"/>.</summary>
public enum ExpandDirection : byte
{
    /// <summary>Show the next lines below the previous hunk.</summary>
    Down,

    /// <summary>Show the next lines above the following hunk.</summary>
    Up,

    /// <summary>Show the whole gap.</summary>
    All,
}
