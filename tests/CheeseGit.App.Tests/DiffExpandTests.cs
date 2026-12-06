using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using CheeseGit.App.Controls;
using CheeseGit.Core.Diff;
using CheeseGit.Core.Git;

namespace CheeseGit.App.Tests;

/// <summary>Showing the lines a diff leaves out, from the hunk headers' buttons and the row after the last hunk.</summary>
public class DiffExpandTests
{
    private static readonly Oid Blob = Oid.ParseHex(new string('a', 40));

    private static DiffLine Line(DiffLineKind kind, string text, int old, int @new) => new(kind, Encoding.UTF8.GetBytes(text), old, @new);

    // A 100-line file: hunk 0 covers lines 1-3, hunk 1 lines 50-51, so 46 lines hide between them and 49 after.
    private static FileDiff Sample(Oid? blob = null) => new(GitPath.FromString("a.txt"), GitPath.FromString("a.txt"), DiffChange.Modified, false, null, null,
    [
        new DiffHunk(1, 3, 1, 3, "", [
            Line(DiffLineKind.Context, "L1", 1, 1),
            Line(DiffLineKind.Deletion, "L2", 2, 0),
            Line(DiffLineKind.Addition, "new 2", 0, 2),
            Line(DiffLineKind.Context, "L3", 3, 3),
        ]),
        new DiffHunk(50, 2, 50, 2, "", [
            Line(DiffLineKind.Context, "L50", 50, 50),
            Line(DiffLineKind.Deletion, "L51", 51, 0),
            Line(DiffLineKind.Addition, "new 51", 0, 51),
        ]),
    ])
    { OldBlob = blob ?? Blob };

    private static ContextSource Source(int lines = 100, bool finalNewline = true, Oid? blob = null)
    {
        var text = string.Join("\n", Enumerable.Range(1, lines).Select(i => $"L{i}")) + (finalNewline ? "\n" : "");
        return ContextSource.Parse(blob ?? Blob, Encoding.UTF8.GetBytes(text));
    }

    private static (Window Window, DiffView View) Show(FileDiff diff, ContextSource? context, bool split = false, bool interactive = false)
    {
        var view = new DiffView { Diff = diff, Context = context, Split = split, Interactive = interactive };
        var window = new Window { Width = 900, Height = 1400, Content = view };
        window.Show();
        window.UpdateLayout();
        return (window, view);
    }

    private static void Click(Window window, Point at)
    {
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
    }

    private static int RowOf(DiffView view, Func<DiffCell, bool> match) => view.Rows.ToList().FindIndex(r => match(r.Left));

    private static int HeaderRow(DiffView view, int hunk) => RowOf(view, c => c.Kind == CellKind.Hunk && c.Hunk == hunk);

    // The buttons sit in the line number gutter, which ends 8 px before the text.
    private static Point Down(DiffView view, int row, bool interactive = false) => new(interactive ? 36 : 4, view.PointAt(row, 0).Y);

    private static Point Up(DiffView view, int row) => new(view.PointAt(row, 0).X - 12, view.PointAt(row, 0).Y);

    private static Point Label(DiffView view, int row) => new(view.PointAt(row, 0).X + 20, view.PointAt(row, 0).Y);

    private static List<(int Old, int New)> Revealed(DiffView view) =>
        view.Rows.Where(r => r.Left.Revealed).Select(r => (r.Left.OldNumber, r.Left.NewNumber)).ToList();

    [AvaloniaFact]
    public void Without_the_old_side_nothing_changes()
    {
        var (window, view) = Show(Sample(), null);
        Assert.Equal(9, view.Rows.Count);
        Assert.All(view.Rows, r => Assert.Null(r.Left.Gap));
        window.Close();
    }

    [AvaloniaFact]
    public void An_old_side_of_another_blob_is_ignored()
    {
        var (window, view) = Show(Sample(), Source(blob: Oid.ParseHex(new string('b', 40))));
        Assert.Equal(9, view.Rows.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void Headers_offer_their_gap_and_a_row_offers_the_rest_of_the_file()
    {
        var (window, view) = Show(Sample(), Source());
        Assert.Null(view.Rows[0].Left.Gap); // Hunk 0 starts at line 1.
        var header = view.Rows[HeaderRow(view, 1)].Left;
        Assert.Equal(46, header.Hidden);
        var end = view.Rows[^1].Left;
        Assert.Equal(CellKind.Expander, end.Kind);
        Assert.Equal("49 more lines", end.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void Step_buttons_show_lines_down_from_the_previous_hunk_and_up_from_the_next()
    {
        var (window, view) = Show(Sample(), Source());
        Click(window, Down(view, HeaderRow(view, 1)));
        Assert.Equal(Enumerable.Range(4, 20).Select(n => (n, n)), Revealed(view));
        // Shown above the header, which still marks the hidden lines.
        Assert.True(RowOf(view, c => c.OldNumber == 23 && c.Revealed) < HeaderRow(view, 1));
        Assert.Equal(26, view.Rows[HeaderRow(view, 1)].Left.Hidden);

        Click(window, Up(view, HeaderRow(view, 1)));
        Assert.Equal(40, Revealed(view).Count);
        Assert.Equal((30, 30), Revealed(view)[20]);
        Assert.Equal(HeaderRow(view, 1) + 1, RowOf(view, c => c.OldNumber == 30 && c.Revealed));
        Assert.Equal(6, view.Rows[HeaderRow(view, 1)].Left.Hidden);

        // Six lines left: one button shows them all.
        Click(window, Down(view, HeaderRow(view, 1)));
        Assert.Equal(Enumerable.Range(4, 46).Select(n => (n, n)), Revealed(view));
        Assert.Null(view.Rows[HeaderRow(view, 1)].Left.Gap);
        window.Close();
    }

    [AvaloniaFact]
    public void Clicking_the_header_shows_the_whole_gap()
    {
        var (window, view) = Show(Sample(), Source());
        Click(window, Label(view, HeaderRow(view, 1)));
        Assert.Equal(46, Revealed(view).Count);
        Assert.Null(view.SelectedText());
        window.Close();
    }

    [AvaloniaFact]
    public void The_end_row_shows_the_rest_of_the_file_and_goes_away()
    {
        var (window, view) = Show(Sample(), Source(finalNewline: false));
        var last = view.Rows.Count - 1;
        Click(window, Down(view, last));
        // New numbers follow the new side: hunk 1 has as many lines on both sides here.
        Assert.Equal(Enumerable.Range(52, 20).Select(n => (n, n)), Revealed(view));
        Assert.Equal("29 more lines", view.Rows[^1].Left.Text);

        Click(window, Label(view, view.Rows.Count - 1));
        Assert.NotEqual(CellKind.Expander, view.Rows[^1].Left.Kind);
        Assert.Equal(100, view.Rows[^1].Left.OldNumber);
        Assert.True(view.Rows[^1].Left.NoNewlineAtEnd);
        window.Close();
    }

    [AvaloniaFact]
    public void Scrolled_to_the_end_the_end_row_clears_the_bottom_edge()
    {
        var view = new DiffView { Diff = Sample(), Context = Source() };
        var window = new Window { Width = 900, Height = 120, Content = new ScrollViewer { Content = view } };
        window.Show();
        window.UpdateLayout();
        view.Offset = new Vector(0, double.MaxValue);
        window.UpdateLayout();
        var endBottom = view.Rows.Count * DiffView.RowHeight - view.Offset.Y;
        Assert.True(view.Bounds.Height - endBottom >= DiffView.RowHeight, $"the end row ends {view.Bounds.Height - endBottom} px above the bottom");
        window.Close();
    }

    [AvaloniaFact]
    public void Line_actions_stage_the_same_lines_after_expanding()
    {
        var (window, view) = Show(Sample(), Source(), interactive: true);
        IReadOnlyList<LineSelection>? activated = null;
        view.LinesActivated += (_, e) => activated = e.Selections;
        Click(window, Down(view, HeaderRow(view, 1), interactive: true));
        Click(window, Down(view, HeaderRow(view, 1), interactive: true));
        Assert.Equal(40, Revealed(view).Count);

        var deletion = RowOf(view, c => c.Kind == CellKind.Deletion && c.Hunk == 1);
        Click(window, new Point(24, view.PointAt(deletion, 0).Y));
        Assert.Equal([new LineSelection(1, 1)], activated);

        Click(window, new Point(10, view.PointAt(HeaderRow(view, 1), 0).Y));
        Assert.Equal([new LineSelection(1, 1), new LineSelection(1, 2)], activated);

        // Revealed lines have no actions.
        activated = null;
        Click(window, new Point(24, view.PointAt(RowOf(view, c => c.Revealed), 0).Y));
        Assert.Null(activated);
        window.Close();
    }

    [AvaloniaFact]
    public void Split_rows_show_revealed_lines_on_both_sides()
    {
        var (window, view) = Show(Sample(), Source(), split: true);
        Click(window, Up(view, HeaderRow(view, 1)));
        var revealed = view.Rows.Where(r => r.Left.Revealed).ToList();
        Assert.Equal(20, revealed.Count);
        Assert.All(revealed, r => Assert.Same(r.Left, r.Right));
        Assert.Equal(30, revealed[0].Left.OldNumber);
        window.Close();
    }

    [AvaloniaFact]
    public void A_new_diff_of_the_same_old_side_keeps_what_was_shown()
    {
        var (window, view) = Show(Sample(), Source());
        view.ExpandAll();
        Assert.Equal(95, Revealed(view).Count);

        view.Diff = Sample() with { Hunks = [Sample().Hunks[1]] }; // The first change was undone.
        window.UpdateLayout();
        Assert.Equal(95, Revealed(view).Count(r => r.Old is not (1 or 2 or 3)));

        var other = Oid.ParseHex(new string('c', 40));
        view.Diff = Sample(other);
        view.Context = Source(blob: other);
        window.UpdateLayout();
        Assert.Empty(Revealed(view));
        window.Close();
    }

    [AvaloniaFact]
    public void Revealed_lines_can_be_searched_and_copied()
    {
        var (window, view) = Show(Sample(), Source());
        view.SearchQuery = "L10";
        Assert.Equal(0, view.MatchCount);
        view.ExpandAll();
        Assert.Equal(2, view.MatchCount); // L10 and L100.

        var from = RowOf(view, c => c.OldNumber == 4 && c.Revealed);
        window.MouseMove(view.PointAt(from, 0));
        window.MouseDown(view.PointAt(from, 0), MouseButton.Left);
        window.MouseMove(view.PointAt(from + 2, 2));
        window.MouseUp(view.PointAt(from + 2, 2), MouseButton.Left);
        Assert.Equal("L4\nL5\nL6", view.SelectedText());
        window.Close();
    }
}

/// <summary>The panels read the old side of a text diff after showing it, so its gaps can be expanded.</summary>
public class DiffContextLoadingTests
{
    [AvaloniaFact]
    public async Task Staging_and_history_diffs_get_their_old_side_and_new_files_none()
    {
        using var repo = Core.Tests.TempRepo.Init();
        repo.Write("a.txt", string.Concat(Enumerable.Range(1, 30).Select(i => $"line {i}\n")));
        repo.CommitAll("initial");
        repo.Write("a.txt", repo.ReadNormalized("a.txt").Replace("line 15\n", "fifteen\n"));
        repo.CommitAll("edit");
        repo.Write("a.txt", repo.ReadNormalized("a.txt").Replace("line 3\n", "three\n"));
        repo.Write("new.txt", "new\n");
        using var app = await AppHarness.OpenAsync(repo);

        await app.ShowAsync(app.Unstaged("a.txt"));
        await AppHarness.Until(() => app.Diff.Context is not null, "the old side of a.txt");
        Assert.Equal(app.Diff.Diff!.OldBlob, app.Diff.Context!.Blob);
        Assert.Equal(30, app.Diff.Context.Lines.Count);

        await app.ShowAsync(app.Unstaged("new.txt"));
        await Task.Delay(200);
        Assert.Null(app.Diff.Context);

        app.Tab.LeftTab = ViewModels.LeftPanelTab.History;
        var history = app.Tab.History;
        await AppHarness.Until(() => history.Rows.Any(r => r.Summary == "edit"), "the history to load");
        history.Select(history.Rows.First(r => r.Summary == "edit"));
        await AppHarness.Until(() => history.Details.Files.Count == 1, "the commit's files");
        history.Details.SelectFile(history.Details.Files[0]);
        await AppHarness.Until(() => history.Diff.Context is not null, "the old side in the history");
        Assert.Equal("line 15", Encoding.UTF8.GetString(history.Diff.Context!.Lines[14]).TrimEnd('\r'));
    }
}
