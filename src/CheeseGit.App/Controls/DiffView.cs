using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using CheeseGit.App.Syntax;
using CheeseGit.App.Theming;
using CheeseGit.App.ViewModels;
using CheeseGit.Core.Diagnostics;
using CheeseGit.Core.Diff;
using CheeseSolutions.Avalonia;

namespace CheeseGit.App.Controls;

/// <summary>Raised when a gutter action is clicked.</summary>
public sealed class LinesActivatedEventArgs(IReadOnlyList<LineSelection> selections, bool discard) : EventArgs
{
    public IReadOnlyList<LineSelection> Selections { get; } = selections;

    public bool Discard { get; } = discard;
}

/// <summary>
/// A custom-drawn, virtualized diff (docs/architecture.md, Diff view): only the visible rows are
/// drawn, so a 50k-line diff scrolls like a 50-line one. Unified and split
/// layouts, word highlights, and the old app's staging gutters: hunk, block
/// and line actions, which become discard actions while Shift is held.
/// Hosted in a ScrollViewer as an <see cref="ILogicalScrollable"/>.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "Each highlighting run disposes its own CancellationTokenSource when it ends; the fields only let the next run cancel it.")]
public sealed class DiffView : Control, ILogicalScrollable
{
    public static readonly StyledProperty<FileDiff?> DiffProperty = AvaloniaProperty.Register<DiffView, FileDiff?>(nameof(Diff));

    public static readonly StyledProperty<bool> SplitProperty = AvaloniaProperty.Register<DiffView, bool>(nameof(Split));

    /// <summary>Show the staging gutters.</summary>
    public static readonly StyledProperty<bool> InteractiveProperty = AvaloniaProperty.Register<DiffView, bool>(nameof(Interactive));

    /// <summary>The diff shows staged changes: actions unstage instead of stage.</summary>
    public static readonly StyledProperty<bool> StagedProperty = AvaloniaProperty.Register<DiffView, bool>(nameof(Staged));

    public static readonly StyledProperty<bool> DiscardModeProperty = AvaloniaProperty.Register<DiffView, bool>(nameof(DiscardMode));

    public static readonly StyledProperty<string?> SearchQueryProperty = AvaloniaProperty.Register<DiffView, string?>(nameof(SearchQuery));

    public static readonly StyledProperty<int> CurrentMatchProperty = AvaloniaProperty.Register<DiffView, int>(nameof(CurrentMatch));

    /// <summary>While set, the text is drawn scrambled (problem-report screenshots, see <see cref="Services.ReportCapture"/>).</summary>
    public static readonly StyledProperty<Anonymizer?> AnonymizerProperty = AvaloniaProperty.Register<DiffView, Anonymizer?>(nameof(Anonymizer));

    /// <summary>
    /// The old side of <see cref="Diff"/>, which lets the lines between hunks be shown. Ignored unless it is
    /// the diff's old blob; null hides the expand buttons.
    /// </summary>
    public static readonly StyledProperty<ContextSource?> ContextProperty = AvaloniaProperty.Register<DiffView, ContextSource?>(nameof(Context));

    public static readonly DirectProperty<DiffView, int> MatchCountProperty =
        AvaloniaProperty.RegisterDirect<DiffView, int>(nameof(MatchCount), o => o.MatchCount, (o, v) => o.MatchCount = v);

    public const double RowHeight = 20;
    private const double ActionCellWidth = 16;
    private const double FontSize = 12.5;

    private static readonly Typeface Mono = new(Fonts.Mono);
    private static readonly Typeface UiFont = new("Inter");

    private readonly Dictionary<(int Row, int Side), FormattedText> _textCache = [];
    private List<DiffRow> _rows = [];
    private List<(int Row, int Side, int Start, int Length)> _matches = [];
    private double _charWidth = 7.5;
    private int _maxChars;
    private int _maxLineNumber;
    private Size _extent;
    private Size _viewport;
    private Vector _offset;
    private Hover _hover;
    private int _matchCount;
    private (int Side, TextSpot Anchor, TextSpot End)? _selection;
    private bool _selecting;
    private Point _dragPoint;
    private DispatcherTimer? _dragScroll;
    private CheeseTheme? _themes;
    private SyntaxSpan[][][]? _syntax;
    private CancellationTokenSource? _syntaxCancel;
    private readonly LineRanges _revealed = new();
    private DiffExpansion? _expansion;
    private (ContextSource Source, SyntaxSpan[]?[] Tokens)? _contextSyntax;
    private CancellationTokenSource? _contextSyntaxCancel;

    static DiffView()
    {
        AffectsRender<DiffView>(InteractiveProperty, StagedProperty, DiscardModeProperty, CurrentMatchProperty);
        FocusableProperty.OverrideDefaultValue<DiffView>(true);
        ClipToBoundsProperty.OverrideDefaultValue<DiffView>(true);
    }

    public event EventHandler<LinesActivatedEventArgs>? LinesActivated;

    public event EventHandler? ScrollInvalidated;

    public FileDiff? Diff
    {
        get => GetValue(DiffProperty);
        set => SetValue(DiffProperty, value);
    }

    public bool Split
    {
        get => GetValue(SplitProperty);
        set => SetValue(SplitProperty, value);
    }

    public ContextSource? Context
    {
        get => GetValue(ContextProperty);
        set => SetValue(ContextProperty, value);
    }

    public bool Interactive
    {
        get => GetValue(InteractiveProperty);
        set => SetValue(InteractiveProperty, value);
    }

    public bool Staged
    {
        get => GetValue(StagedProperty);
        set => SetValue(StagedProperty, value);
    }

    public bool DiscardMode
    {
        get => GetValue(DiscardModeProperty);
        set => SetValue(DiscardModeProperty, value);
    }

    public string? SearchQuery
    {
        get => GetValue(SearchQueryProperty);
        set => SetValue(SearchQueryProperty, value);
    }

    public int CurrentMatch
    {
        get => GetValue(CurrentMatchProperty);
        set => SetValue(CurrentMatchProperty, value);
    }

    public int MatchCount
    {
        get => _matchCount;
        private set => SetAndRaise(MatchCountProperty, ref _matchCount, value);
    }

    /// <summary>Rows as laid out now (for tests).</summary>
    public IReadOnlyList<DiffRow> Rows => _rows;

    // ── ILogicalScrollable ────────────────────────────────────────────

    public Size Extent => _extent;

    public Size Viewport => _viewport;

    public Vector Offset
    {
        get => _offset;
        set
        {
            var clamped = Clamp(value);
            if (clamped == _offset) return;
            _offset = clamped;
            InvalidateVisual();
        }
    }

    public bool CanHorizontallyScroll { get; set; }

    public bool CanVerticallyScroll { get; set; }

    public bool IsLogicalScrollEnabled => true;

    public Size ScrollSize => new(_charWidth * 4, RowHeight);

    public Size PageScrollSize => new(_viewport.Width, Math.Max(RowHeight, _viewport.Height - RowHeight));

    public bool BringIntoView(Control target, Rect targetRect) => false;

    public Control? GetControlInDirection(NavigationDirection direction, Control? from) => null;

    public void RaiseScrollInvalidated(EventArgs e) => ScrollInvalidated?.Invoke(this, e);

    private Vector Clamp(Vector v) => new(
        Math.Clamp(v.X, 0, Math.Max(0, _extent.Width - _viewport.Width)),
        Math.Clamp(v.Y, 0, Math.Max(0, _extent.Height - _viewport.Height)));

    // ── Layout ────────────────────────────────────────────────────────

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _themes = (Application.Current as App)?.Themes;
        if (_themes is not null) _themes.Tick += OnThemeTick;
        var probe = Format(new string('M', 20), Brushes.Black, Mono, FontSize);
        _charWidth = probe.WidthIncludingTrailingWhitespace / 20;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_themes is not null) _themes.Tick -= OnThemeTick;
        EndSelecting();
    }

    private void OnThemeTick()
    {
        _textCache.Clear();
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DiffProperty || change.Property == SplitProperty)
        {
            var oldDiff = change.Property == DiffProperty ? change.OldValue as FileDiff : Diff;
            if (change.Property == DiffProperty)
            {
                // What was expanded stays while the old side is the same file: saving it moves the hunks, not the lines.
                if (oldDiff?.Path != Diff?.Path || oldDiff?.OldBlob != Diff?.OldBlob) _revealed.Clear();
                Highlight();
            }
            Rebuild(keepScroll: change.Property == DiffProperty && oldDiff?.Path is { } p && Diff is { } d && p == d.Path);
        }
        else if (change.Property == ContextProperty)
        {
            Rebuild(keepScroll: true);
            if (Program.SnapshotPath is not null && Program.SnapshotExpand) ExpandAll();
        }
        else if (change.Property == SearchQueryProperty)
        {
            FindMatches();
            ScrollToMatch();
        }
        else if (change.Property == CurrentMatchProperty)
        {
            ScrollToMatch();
        }
        else if (change.Property == AnonymizerProperty)
        {
            _textCache.Clear();
            InvalidateVisual();
        }
    }

    public Anonymizer? Anonymizer
    {
        get => GetValue(AnonymizerProperty);
        set => SetValue(AnonymizerProperty, value);
    }

    /// <summary>
    /// The text as drawn. Scrambling keeps the length, so syntax and search spans
    /// computed on the real text still fit. A hunk header keeps its line numbers.
    /// </summary>
    internal string Shown(DiffCell cell)
    {
        if (Anonymizer is not { } anonymizer || cell.Kind == CellKind.Expander) return cell.Text;
        if (cell.Kind == CellKind.Hunk && cell.Text.StartsWith("@@", StringComparison.Ordinal))
        {
            var end = cell.Text.IndexOf("@@", 2, StringComparison.Ordinal);
            if (end > 0) return cell.Text[..(end + 2)] + anonymizer.Text(cell.Text[(end + 2)..]);
        }
        return anonymizer.Text(cell.Text);
    }

    private void Rebuild(bool keepScroll)
    {
        _textCache.Clear();
        _hover = default;
        var diff = Diff;
        var oldRows = _rows;
        _expansion = diff is { IsBinary: false } && Context is { } context && context.Blob == diff.OldBlob ? new DiffExpansion(diff, context, _revealed) : null;
        _rows = diff is null ? [] : Split ? DiffRows.Split(diff, _expansion) : DiffRows.Unified(diff, _expansion);
        if (_expansion is { } shown && !_revealed.IsEmpty) HighlightContext(shown.Source);
        // Every repository refresh re-reads the diff, so any file saved in the repository would drop the selection, even mid-drag.
        if (!keepScroll || !SelectionUnchanged(oldRows)) _selection = null;
        _maxChars = 0;
        _maxLineNumber = 0;
        foreach (var row in _rows)
        {
            Measure(row.Left);
            if (row.Right is { } right) Measure(right);
        }
        if (!keepScroll) _offset = default;
        UpdateExtent();
        FindMatches();
        InvalidateVisual();

        void Measure(DiffCell cell)
        {
            if (!cell.IsLabel) _maxChars = Math.Max(_maxChars, cell.Text.Length + (cell.NoNewlineAtEnd ? 2 : 0) + (cell.LineEnding is { } eol ? eol.Length + 1 : 0));
            _maxLineNumber = Math.Max(_maxLineNumber, Math.Max(cell.OldNumber, cell.NewNumber));
        }
    }

    // Tokenizing costs ~0.2-0.4 ms a line, so it runs in the background and
    // fills the token slots line by line; the view repaints what has landed
    // every 50 ms, so a 10k-line diff colours from the top instead of all at
    // once seconds later. Tokens are per (hunk, line), so switching between
    // unified and split keeps them.
    private async void Highlight()
    {
        _syntaxCancel?.Cancel();
        _syntax = null;
        if (Diff is not { Hunks.Count: > 0 } diff) return;
        var cancel = _syntaxCancel = new CancellationTokenSource();
        var tokens = _syntax = SyntaxHighlighter.AllocateDiff(diff);
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) => SyntaxProgress(tokens));
        timer.Start();
        try
        {
            await Task.Run(() => SyntaxHighlighter.Shared.TokenizeDiff(diff, tokens, cancel.Token), cancel.Token);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            timer.Stop();
            if (_syntaxCancel == cancel)
            {
                _syntaxCancel = null;
            }
            cancel.Dispose();
        }
        SyntaxProgress(tokens);
    }

    private void SyntaxProgress(object tokens)
    {
        if (!ReferenceEquals(tokens, _syntax) && !(_contextSyntax is var (_, context) && ReferenceEquals(tokens, context))) return;
        _textCache.Clear();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width, double.IsInfinity(availableSize.Height) ? 400 : availableSize.Height);

    protected override Size ArrangeOverride(Size finalSize)
    {
        _viewport = finalSize;
        UpdateExtent();
        return finalSize;
    }

    private void UpdateExtent()
    {
        // A row of space after the last one: the horizontal scrollbar overlays the bottom edge and grows as the
        // pointer nears it, which made the "N more lines" row there hard to click.
        var height = _rows.Count == 0 ? 0 : (_rows.Count + 1) * RowHeight;
        var contentWidth = _maxChars * _charWidth + 24;
        var available = Split ? _viewport.Width / 2 - GutterWidth : _viewport.Width - GutterWidth;
        var width = _viewport.Width + Math.Max(0, contentWidth - available);
        var newExtent = new Size(width, height);
        var newOffset = Clamp(_offset);
        if (newExtent == _extent && newOffset == _offset) return;
        _extent = newExtent;
        _offset = Clamp(_offset);
        RaiseScrollInvalidated(EventArgs.Empty);
    }

    private double ActionsWidth => Interactive ? ActionCellWidth * 2 : 0;

    private double NumberWidth => Math.Max(3, _maxLineNumber.ToString(CultureInfo.InvariantCulture).Length) * _charWidth + 12;

    /// <summary>Width before the text on one side: actions, then one (split) or two (unified) line number columns.</summary>
    private double GutterWidth => ActionsWidth + NumberWidth * (Split ? 1 : 2);

    // ── Search ────────────────────────────────────────────────────────

    private void FindMatches()
    {
        _matches = [];
        var query = SearchQuery;
        if (!string.IsNullOrEmpty(query))
        {
            for (var r = 0; r < _rows.Count; r++)
            {
                var row = _rows[r];
                Find(r, 0, row.Left);
                if (row.Right is { } right && !ReferenceEquals(right, row.Left)) Find(r, 1, right);
            }
        }
        MatchCount = _matches.Count;
        InvalidateVisual();

        void Find(int row, int side, DiffCell cell)
        {
            if (cell.IsLabel || cell.Kind == CellKind.Empty) return;
            var at = 0;
            while ((at = cell.Text.IndexOf(query, at, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                _matches.Add((row, side, at, query.Length));
                at += Math.Max(1, query.Length);
            }
        }
    }

    private void ScrollToMatch()
    {
        if (_matches.Count == 0) return;
        var m = _matches[Math.Clamp(CurrentMatch, 0, _matches.Count - 1)];
        var y = m.Row * RowHeight;
        var x = _offset.X;
        var textX = m.Start * _charWidth;
        var visibleText = (Split ? _viewport.Width / 2 : _viewport.Width) - GutterWidth - 16;
        if (textX < x || textX > x + visibleText) x = Math.Max(0, textX - visibleText / 3);
        if (y < _offset.Y || y + RowHeight > _offset.Y + _viewport.Height) Offset = new Vector(x, y - _viewport.Height / 2);
        else Offset = new Vector(x, _offset.Y);
        RaiseScrollInvalidated(EventArgs.Empty);
        InvalidateVisual();
    }

    // ── Rendering ─────────────────────────────────────────────────────

    private IBrush Res(string key) =>
        _themes is not null ? _themes.Brush(key) : this.TryFindResource(key, out var value) && value is IBrush b ? b : Brushes.Gray;

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Res("Background"), bounds);
        if (_rows.Count == 0) return;

        var first = Math.Max(0, (int)(_offset.Y / RowHeight));
        var last = Math.Min(_rows.Count - 1, (int)((_offset.Y + bounds.Height) / RowHeight));
        if (Split)
        {
            var half = Math.Floor(bounds.Width / 2);
            RenderSide(context, first, last, 0, 0, half);
            RenderSide(context, first, last, 1, half + 1, bounds.Width - half - 1);
            context.FillRectangle(Res("Border"), new Rect(half, 0, 1, bounds.Height));
        }
        else
        {
            RenderSide(context, first, last, 0, 0, bounds.Width);
        }
    }

    // One clip per side for the scrolled text column. Pushing a clip per row
    // (two per row, popped with using) left every row after the first without
    // text in Avalonia 12.1.4, and it was also more work per frame.
    private void RenderSide(DrawingContext context, int first, int last, int side, double x0, double width)
    {
        for (var r = first; r <= last; r++) RenderRow(context, r, side, x0, width);
        var contentX = x0 + GutterWidth;
        using (context.PushClip(new Rect(contentX, 0, Math.Max(0, x0 + width - contentX), Bounds.Height)))
        {
            for (var r = first; r <= last; r++) RenderText(context, r, side, contentX);
        }
    }

    private void RenderRow(DrawingContext context, int r, int side, double x0, double width)
    {
        var row = _rows[r];
        var cell = side == 0 ? row.Left : row.Right!;
        var y = r * RowHeight - _offset.Y;
        var rowRect = new Rect(x0, y, width, RowHeight);
        var discard = DiscardMode;

        // Background: hunk header, addition, deletion, or the hovered action target.
        var background = cell.Kind switch
        {
            CellKind.Hunk or CellKind.Expander => Res("AccentSoft"),
            CellKind.Addition => Res("SuccessSoft"),
            CellKind.Deletion => Res("DangerSoft"),
            CellKind.Empty => Res("Surface"),
            _ => null,
        };
        if (cell.Kind == CellKind.Hunk && _hover.Target == HoverTarget.Hunk && _hover.Row >= 0 && _rows[_hover.Row].Left.Hunk == cell.Hunk)
        {
            background = Res("AccentMedium");
        }
        else if (IsHighlighted(r, side, cell))
        {
            background = discard ? Res("DangerStrong") : Res("AccentMedium");
        }
        if (background is not null) context.FillRectangle(background, rowRect);

        var textY = y + (RowHeight - FontSize * 1.3) / 2;

        if (cell.IsLabel)
        {
            if (side == 1) return; // The header spans both sides; drawn once.
            if (Interactive && cell.Kind == CellKind.Hunk)
            {
                DrawGlyph(context, discard ? "✕" : Staged ? "↑" : "↓", x0, y, ActionCellWidth * 2, _hover.Target == HoverTarget.Hunk && _hover.Row == r, discard);
            }
            foreach (var (direction, button) in ExpandButtons(cell))
            {
                var hovered = _hover.Row == r && _hover.Target == HoverTarget.Expand && _hover.Side == (int)direction;
                DrawExpand(context, direction, button.Translate(new Vector(x0, y)), hovered);
            }
            var headerX = x0 + (_expansion is null ? ActionsWidth : ExpandRight) + 8;
            context.DrawText(Format(Shown(cell), Res("TextMuted"), UiFont, 11.5), new Point(headerX, y + (RowHeight - 11.5 * 1.3) / 2));
            return;
        }

        // Gutter actions (only on the side where the change lives).
        if (Interactive && cell.IsChange)
        {
            var groupSize = cell.GroupEnd - cell.GroupStart + 1;
            var groupHovered = _hover.Target == HoverTarget.Group && _hover.Side == side && _hover.Row >= cell.GroupStart && _hover.Row <= cell.GroupEnd;
            if (groupSize > 1 && groupHovered && r == (cell.GroupStart + cell.GroupEnd) / 2)
            {
                DrawGlyph(context, discard ? "✕" : Staged ? "‹" : "›", x0, y, ActionCellWidth, true, discard);
            }
            if (_hover.Target == HoverTarget.Line && _hover.Row == r && _hover.Side == side)
            {
                DrawGlyph(context, discard ? "✕" : Staged ? "−" : "+", x0 + ActionCellWidth, y, ActionCellWidth, true, discard);
            }
        }

        // Line numbers.
        var numberBrush = Res("TextFaint");
        var nx = x0 + ActionsWidth;
        if (Split)
        {
            var n = side == 0 ? cell.OldNumber : cell.NewNumber;
            if (cell.Kind != CellKind.Empty) DrawNumber(context, n, nx, textY, numberBrush);
        }
        else
        {
            if (cell.Kind != CellKind.Addition) DrawNumber(context, cell.OldNumber, nx, textY, numberBrush);
            if (cell.Kind != CellKind.Deletion) DrawNumber(context, cell.NewNumber, nx + NumberWidth, textY, numberBrush);
        }
    }

    private void RenderText(DrawingContext context, int r, int side, double contentX)
    {
        var row = _rows[r];
        var cell = side == 0 ? row.Left : row.Right!;
        if (cell.IsLabel || cell.Kind == CellKind.Empty) return;
        var textY = r * RowHeight - _offset.Y + (RowHeight - FontSize * 1.3) / 2;
        var origin = new Point(contentX + 8 - _offset.X, textY);
        var text = CachedText(r, side, cell);
        if (cell.Highlights.Length > 0)
        {
            var hlBrush = cell.Kind == CellKind.Addition ? Res("SuccessStrong") : Res("DangerStrong");
            foreach (var (start, length) in cell.Highlights)
            {
                if (length <= 0) continue;
                context.DrawGeometry(hlBrush, null, text.BuildHighlightGeometry(origin, start, length)!);
            }
        }
        for (var i = 0; i < _matches.Count; i++)
        {
            var m = _matches[i];
            if (m.Row != r || m.Side != side) continue;
            var current = i == Math.Clamp(CurrentMatch, 0, _matches.Count - 1);
            context.DrawGeometry(current ? Res("Warning") : Res("AccentStrong"), null, text.BuildHighlightGeometry(origin, m.Start, m.Length)!);
        }
        DrawSelection(context, text, r, side, cell, origin);
        context.DrawText(text, origin);
        if (cell.NoNewlineAtEnd)
        {
            context.DrawText(Format("⊘", Res("Danger"), Mono, FontSize - 1), new Point(origin.X + text.WidthIncludingTrailingWhitespace + _charWidth, origin.Y));
        }
        else if (cell.LineEnding is { } eol)
        {
            context.DrawText(Format(eol, Res("TextMuted"), Mono, FontSize - 2), new Point(origin.X + text.WidthIncludingTrailingWhitespace + _charWidth, origin.Y + 1));
        }
    }

    // Full row height, so the rows of a multi-line selection join up, and a sliver past
    // the end of a line whose line break is selected, as in an editor (empty lines stay visible too).
    private void DrawSelection(DrawingContext context, FormattedText text, int r, int side, DiffCell cell, Point origin)
    {
        if (SelectedColumns(r, side, cell) is not { } range) return;
        var left = origin.X + text.WidthIncludingTrailingWhitespace;
        var right = left;
        if (range.To > range.From && text.BuildHighlightGeometry(origin, range.From, range.To - range.From) is { } geometry)
        {
            left = geometry.Bounds.Left;
            right = geometry.Bounds.Right;
        }
        if (range.Continues) right += _charWidth / 2;
        if (right > left) context.FillRectangle(Res("AccentStrong"), new Rect(left, r * RowHeight - _offset.Y, right - left, RowHeight));
    }

    private bool IsHighlighted(int r, int side, DiffCell cell)
    {
        if (!Interactive || !cell.IsChange || _hover.Row < 0) return false;
        return _hover.Target switch
        {
            HoverTarget.Hunk => _rows[_hover.Row].Left.Hunk == cell.Hunk,
            HoverTarget.Group => _hover.Side == side && _hover.Row >= cell.GroupStart && _hover.Row <= cell.GroupEnd,
            HoverTarget.Line => _hover.Side == side && _hover.Row == r,
            _ => false,
        };
    }

    private void DrawGlyph(DrawingContext context, string glyph, double x, double y, double width, bool hovered, bool discard)
    {
        var brush = discard ? Res("Danger") : hovered ? Res("Text") : Res("TextMuted");
        var text = Format(glyph, brush, UiFont, 12);
        context.DrawText(text, new Point(x + (width - text.WidthIncludingTrailingWhitespace) / 2, y + (RowHeight - text.Height) / 2));
    }

    /// <summary>Where the expand buttons end: past the line number gutter, so the label after them lines up with the text.</summary>
    private double ExpandRight => GutterWidth;

    /// <summary>
    /// The expand buttons of a hunk header or the expander row, relative to the row, in the line number
    /// gutter: ⌄ (down from the previous hunk) on the left, ⌃ (up from this hunk) on the right, or one
    /// button over both when a single step would show the whole gap.
    /// </summary>
    private IEnumerable<(ExpandDirection Direction, Rect Bounds)> ExpandButtons(DiffCell cell)
    {
        if (cell.Gap is not { } gap) yield break;
        var left = ActionsWidth;
        var width = ExpandRight - left;
        var half = width / 2;
        var first = gap.Before == 0;
        var last = cell.Kind == CellKind.Expander;
        if (!first && !last && cell.Hidden <= DiffExpansion.Step)
        {
            yield return (ExpandDirection.All, new Rect(left, 0, width, RowHeight));
            yield break;
        }
        if (!first) yield return (ExpandDirection.Down, new Rect(left, 0, half, RowHeight));
        if (!last) yield return (ExpandDirection.Up, new Rect(left + half, 0, width - half, RowHeight));
    }

    private void DrawExpand(DrawingContext context, ExpandDirection direction, Rect bounds, bool hovered)
    {
        if (hovered) context.FillRectangle(Res("AccentMedium"), bounds);
        var pen = new Pen(hovered ? Res("Text") : Res("TextMuted"), 1.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var c = bounds.Center;
        // Drawn rather than typed: the UI font has no chevrons, and ↑/↓ already mean unstage/stage on this row.
        if (direction != ExpandDirection.Up) Chevron(c.Y + (direction == ExpandDirection.All ? 4.5 : 0), down: true);
        if (direction != ExpandDirection.Down) Chevron(c.Y - (direction == ExpandDirection.All ? 4.5 : 0), down: false);

        void Chevron(double y, bool down)
        {
            var d = down ? 2 : -2;
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(new Point(c.X - 4, y - d), false);
                g.LineTo(new Point(c.X, y + d));
                g.LineTo(new Point(c.X + 4, y - d));
                g.EndFigure(false);
            }
            context.DrawGeometry(null, pen, geometry);
        }
    }

    private void DrawNumber(DrawingContext context, int n, double x, double y, IBrush brush)
    {
        if (n <= 0) return;
        var text = Format(n.ToString(CultureInfo.InvariantCulture), brush, Mono, FontSize);
        context.DrawText(text, new Point(x + NumberWidth - 6 - text.WidthIncludingTrailingWhitespace, y));
    }

    private FormattedText CachedText(int row, int side, DiffCell cell)
    {
        if (_textCache.TryGetValue((row, side), out var text)) return text;
        // Bounded: the visible rows of a few screens.
        if (_textCache.Count > 4000) _textCache.Clear();
        text = Format(Shown(cell), Res("Text"), Mono, FontSize);
        var spans = cell.Revealed
            ? _contextSyntax is var (source, tokens) && ReferenceEquals(source, _expansion?.Source) && cell.OldNumber <= tokens.Length ? tokens[cell.OldNumber - 1] : null
            : _syntax is { } syntax && cell.Hunk >= 0 && cell.Hunk < syntax.Length && cell.Line >= 0 && cell.Line < syntax[cell.Hunk].Length ? syntax[cell.Hunk][cell.Line] : null;
        foreach (var span in spans ?? [])
        {
            if (span.Category == SyntaxCategory.Plain || span.Start + span.Length > cell.Text.Length) continue;
            text.SetForegroundBrush(Res(SyntaxColors.Key(span.Category)), span.Start, span.Length);
        }
        _textCache[(row, side)] = text;
        return text;
    }

    private static FormattedText Format(string text, IBrush brush, Typeface typeface, double size) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, brush);

    // ── Input ─────────────────────────────────────────────────────────

    private enum HoverTarget
    {
        None,
        Hunk,
        Group,
        Line,
        Text,

        /// <summary>An expand button or a gap's label; <see cref="Hover.Side"/> holds the <see cref="ExpandDirection"/>.</summary>
        Expand,
    }

    private readonly record struct Hover(HoverTarget Target, int Row, int Side)
    {
        public static readonly Hover Nothing = new(HoverTarget.None, -1, 0);
    }

    /// <summary>A place between two characters of a row's text.</summary>
    private readonly record struct TextSpot(int Row, int Column);

    private static (TextSpot Start, TextSpot End) Ordered(TextSpot a, TextSpot b) =>
        (a.Row, a.Column).CompareTo((b.Row, b.Column)) <= 0 ? (a, b) : (b, a);

    /// <summary>Hunk headers and the blank cells of split rows are not text: a selection passes over them.</summary>
    private static string SelectableText(DiffCell cell) => cell.IsLabel || cell.Kind == CellKind.Empty ? "" : cell.Text;

    private DiffCell CellAt(int row, int side) => side == 0 ? _rows[row].Left : _rows[row].Right!;

    /// <summary>Every cell's text as it would be drawn (for tests).</summary>
    internal IEnumerable<string> ShownTexts()
    {
        for (var r = 0; r < _rows.Count; r++)
        {
            yield return Shown(_rows[r].Left);
            if (_rows[r].Right is { } right) yield return Shown(right);
        }
    }

    private (int From, int To, bool Continues)? SelectedColumns(int r, int side, DiffCell cell)
    {
        if (_selection is not { } sel || sel.Side != side || sel.Anchor == sel.End) return null;
        var (start, end) = Ordered(sel.Anchor, sel.End);
        if (r < start.Row || r > end.Row) return null;
        var length = SelectableText(cell).Length;
        return (r == start.Row ? Math.Min(start.Column, length) : 0, r == end.Row ? Math.Min(end.Column, length) : length, r < end.Row);
    }

    private bool SelectionUnchanged(List<DiffRow> oldRows)
    {
        if (_selection is not { } sel) return true;
        var (start, end) = Ordered(sel.Anchor, sel.End);
        if (end.Row >= oldRows.Count || end.Row >= _rows.Count) return false;
        for (var r = start.Row; r <= end.Row; r++)
        {
            var before = sel.Side == 0 ? oldRows[r].Left : oldRows[r].Right!;
            var after = CellAt(r, sel.Side);
            if (before.Kind != after.Kind || before.Text != after.Text) return false;
        }
        return true;
    }

    /// <summary>Where a side's text starts on screen, scrolled.</summary>
    private double TextLeft(int side) => SideLeft(side) + GutterWidth + 8 - _offset.X;

    private double SideLeft(int side) => side == 1 ? Math.Floor(Bounds.Width / 2) + 1 : 0;

    /// <summary>The on-screen point of a column in a row (for tests).</summary>
    public Point PointAt(int row, int column, int side = 0)
    {
        using var layout = new TextLayout(CellAt(row, side).Text, Mono, FontSize, Brushes.Black);
        return new Point(TextLeft(side) + layout.HitTestTextPosition(column).X, row * RowHeight - _offset.Y + RowHeight / 2);
    }

    // Past either end of the rows the selection reaches the end of the text, like any editor.
    private TextSpot SpotAt(Point p, int side)
    {
        if (_rows.Count == 0) return default;
        var row = (int)Math.Floor((p.Y + _offset.Y) / RowHeight);
        if (row < 0) return new TextSpot(0, 0);
        if (row >= _rows.Count)
        {
            var last = _rows.Count - 1;
            return new TextSpot(last, SelectableText(CellAt(last, side)).Length);
        }
        var text = SelectableText(CellAt(row, side));
        var x = p.X - TextLeft(side);
        if (text.Length == 0 || x <= 0) return new TextSpot(row, 0);
        // Laid out rather than divided by charWidth: wide characters and emoji are not one cell of a mono font.
        using var layout = new TextLayout(text, Mono, FontSize, Brushes.Black);
        return new TextSpot(row, Math.Clamp(layout.HitTestPoint(new Point(x, 0)).TextPosition, 0, text.Length));
    }

    private static (int Start, int End) WordAround(string text, int column)
    {
        if (text.Length == 0) return (0, 0);
        // The right half of a word's last character hits the column after it: that is still the word.
        var at = Math.Min(column, text.Length - 1);
        if (at > 0 && at == column && CharClass(text[at]) != 0 && CharClass(text[at - 1]) == 0) at--;
        var kind = CharClass(text[at]);
        var start = at;
        var end = at + 1;
        while (start > 0 && CharClass(text[start - 1]) == kind) start--;
        while (end < text.Length && CharClass(text[end]) == kind) end++;
        return (start, end);

        static int CharClass(char c) => char.IsLetterOrDigit(c) || c == '_' ? 0 : char.IsWhiteSpace(c) ? 1 : 2;
    }

    private Hover HitTest(Point p)
    {
        var r = (int)((p.Y + _offset.Y) / RowHeight);
        if (r < 0 || r >= _rows.Count) return Hover.Nothing;
        var half = Math.Floor(Bounds.Width / 2);
        var side = Split && p.X > half ? 1 : 0;
        var x = side == 1 ? p.X - half - 1 : p.X;
        var row = _rows[r];
        var cell = side == 0 ? row.Left : row.Right!;
        if (cell.IsLabel && cell.Gap is not null && p.X >= ActionsWidth)
        {
            // Spanning both sides, so the buttons are on the left whichever half the pointer is in.
            foreach (var (direction, bounds) in ExpandButtons(cell))
            {
                if (p.X >= bounds.Left && p.X < bounds.Right) return new Hover(HoverTarget.Expand, r, (int)direction);
            }
            // The label itself shows the whole gap.
            if (p.X >= ExpandRight) return new Hover(HoverTarget.Expand, r, (int)ExpandDirection.All);
            return new Hover(HoverTarget.None, r, 0);
        }
        if (cell.Kind == CellKind.Expander) return new Hover(HoverTarget.None, r, 0);
        if (Interactive && x < ActionsWidth)
        {
            if (cell.Kind == CellKind.Hunk) return new Hover(HoverTarget.Hunk, r, 0);
            if (!cell.IsChange) return new Hover(HoverTarget.None, r, side);
            var groupSize = cell.GroupEnd - cell.GroupStart + 1;
            if (x < ActionCellWidth && groupSize > 1) return new Hover(HoverTarget.Group, r, side);
            return new Hover(HoverTarget.Line, r, side);
        }
        return new Hover(HoverTarget.Text, r, side);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (_selecting && _selection is { } sel)
        {
            _dragPoint = p;
            _selection = sel with { End = SpotAt(p, sel.Side) };
            InvalidateVisual();
            if (DragOvershoot(sel.Side) != default) StartDragScroll();
            return;
        }
        SetHover(HitTest(p));
        DiscardModeFromModifiers(e.KeyModifiers);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetHover(Hover.Nothing);
    }

    private void SetHover(Hover value)
    {
        if (value == _hover) return;
        _hover = value;
        Cursor = value.Target is HoverTarget.Hunk or HoverTarget.Group or HoverTarget.Line or HoverTarget.Expand ? new Cursor(StandardCursorType.Hand)
            : value.Target == HoverTarget.Text ? new Cursor(StandardCursorType.Ibeam) : Cursor.Default;
        ToolTip.SetTip(this, value.Target == HoverTarget.Expand ? ExpandTip(_rows[value.Row].Left, (ExpandDirection)value.Side) : null);
        InvalidateVisual();
    }

    private void DiscardModeFromModifiers(KeyModifiers modifiers)
    {
        // The window keeps DiscardMode in sync with Shift; pointer events also carry it, which covers a missed key event.
        var shift = (modifiers & KeyModifiers.Shift) != 0;
        if (shift != DiscardMode) SetCurrentValue(DiscardModeProperty, shift);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed) return;
        Focus();
        var hit = HitTest(point.Position);
        var discard = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        if (hit.Target == HoverTarget.Expand)
        {
            Expand(hit.Row, (ExpandDirection)hit.Side);
            e.Handled = true;
            return;
        }
        if (hit.Target is HoverTarget.Hunk or HoverTarget.Group or HoverTarget.Line && Diff is { } diff)
        {
            var selections = SelectionsFor(hit, diff);
            if (selections.Count > 0) LinesActivated?.Invoke(this, new LinesActivatedEventArgs(selections, discard));
            e.Handled = true;
            return;
        }
        if (hit.Target == HoverTarget.Text)
        {
            // Text selection for copying; one side at a time in split view.
            var at = SpotAt(point.Position, hit.Side);
            var text = SelectableText(CellAt(at.Row, hit.Side));
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _selection is { } s && s.Side == hit.Side)
            {
                _selection = s with { End = at };
            }
            else if (e.ClickCount >= 2)
            {
                // No drag from here: a pixel of hand movement on release would collapse the word or line.
                var (start, end) = e.ClickCount == 2 ? WordAround(text, at.Column) : (0, text.Length);
                _selection = (hit.Side, new TextSpot(at.Row, start), new TextSpot(at.Row, end));
                InvalidateVisual();
                e.Handled = true;
                return;
            }
            else
            {
                _selection = (hit.Side, at, at);
            }
            _dragPoint = point.Position;
            _selecting = true;
            e.Pointer.Capture(this);
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_selecting) return;
        EndSelecting();
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndSelecting();
    }

    private void EndSelecting()
    {
        _selecting = false;
        _dragScroll?.Stop();
    }

    // A timer, because the pointer sits still while the view scrolls under it.
    private void StartDragScroll()
    {
        if (_dragScroll is null)
        {
            _dragScroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            _dragScroll.Tick += (_, _) => DragScrollTick();
        }
        _dragScroll.Start();
    }

    private void DragScrollTick()
    {
        if (!_selecting || _selection is not { } sel || DragOvershoot(sel.Side) is var overshoot && overshoot == default)
        {
            _dragScroll?.Stop();
            return;
        }
        Offset += overshoot;
        _selection = sel with { End = SpotAt(_dragPoint, sel.Side) };
        RaiseScrollInvalidated(EventArgs.Empty);
        InvalidateVisual();
    }

    /// <summary>How far the drag is past the selected side's text, capped: pixels to scroll per tick.</summary>
    private Vector DragOvershoot(int side)
    {
        var p = _dragPoint;
        var left = SideLeft(side) + GutterWidth;
        var right = Split && side == 0 ? Math.Floor(Bounds.Width / 2) : Bounds.Width;
        var x = p.X < left ? p.X - left : p.X > right ? p.X - right : 0;
        var y = p.Y < 0 ? p.Y : p.Y > Bounds.Height ? p.Y - Bounds.Height : 0;
        var scroll = new Vector(Math.Clamp(x, -60, 60), Math.Clamp(y, -60, 60));
        return Clamp(_offset + scroll) == _offset ? default : scroll;
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var copy = e.Key == Key.C && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        if (copy && SelectedText() is { } text && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            e.Handled = true;
            await clipboard.SetTextAsync(text);
        }
        else if (e.Key == Key.Escape && _selection is { } sel && sel.Anchor != sel.End)
        {
            _selection = null;
            InvalidateVisual();
            e.Handled = true;
        }
    }

    /// <summary>The selected text (without +/- markers), or null.</summary>
    public string? SelectedText()
    {
        if (_selection is not { } sel) return null;
        var (start, end) = Ordered(sel.Anchor, sel.End);
        var sb = new StringBuilder();
        for (var r = start.Row; r <= end.Row && r < _rows.Count; r++)
        {
            var cell = CellAt(r, sel.Side);
            if (cell.IsLabel || cell.Kind == CellKind.Empty || SelectedColumns(r, sel.Side, cell) is not { } range) continue;
            sb.Append(cell.Text, range.From, range.To - range.From);
            if (range.Continues) sb.Append('\n');
        }
        return sb.Length == 0 ? null : sb.ToString();
    }

    private static string ExpandTip(DiffCell cell, ExpandDirection direction)
    {
        var lines = direction == ExpandDirection.All ? cell.Hidden : Math.Min(cell.Hidden, DiffExpansion.Step);
        var count = lines == 1 ? "1 line" : $"{lines} lines";
        return direction switch
        {
            ExpandDirection.Down => $"Show {count} below",
            ExpandDirection.Up => $"Show {count} above",
            _ => cell.Kind == CellKind.Expander ? $"Show the remaining {count}" : $"Show the {count} hidden here",
        };
    }

    /// <summary>Shows hidden lines of the gap on row <paramref name="row"/>'s header or expander.</summary>
    public void Expand(int row, ExpandDirection direction)
    {
        if (_expansion is not { } expansion || _rows[row].Left.Gap is not { } gap) return;
        var (top, bottom) = expansion.Shown(gap);
        var from = gap.OldStart + top;
        var to = gap.OldEnd - bottom;
        switch (direction)
        {
            case ExpandDirection.Down:
                _revealed.Add(from, Math.Min(to, from + DiffExpansion.Step - 1));
                break;
            case ExpandDirection.Up:
                _revealed.Add(Math.Max(from, to - DiffExpansion.Step + 1), to);
                break;
            default:
                _revealed.Add(from, to);
                break;
        }
        Rebuild(keepScroll: true);
    }

    /// <summary>Shows every hidden line (<c>CHEESEGIT_SNAPSHOT_EXPAND</c>, tests).</summary>
    public void ExpandAll()
    {
        if (_expansion is not { } expansion) return;
        foreach (var gap in expansion.Gaps) _revealed.Add(gap.OldStart, gap.OldEnd);
        Rebuild(keepScroll: true);
    }

    // Revealed lines are coloured from the whole old file, tokenized once on the first expansion: unlike a
    // hunk, a revealed block knows whether it starts inside a comment.
    private async void HighlightContext(ContextSource source)
    {
        if (_contextSyntax is var (current, _) && ReferenceEquals(current, source) || Diff is not { } diff) return;
        _contextSyntaxCancel?.Cancel();
        var cancel = _contextSyntaxCancel = new CancellationTokenSource();
        var tokens = new SyntaxSpan[]?[source.Lines.Count];
        _contextSyntax = (source, tokens);
        var name = DisplayText.Name(diff.Path);
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) => SyntaxProgress(tokens));
        timer.Start();
        try
        {
            await Task.Run(() => SyntaxHighlighter.Shared.Tokenize(name, [.. source.Lines.Select(l => DiffRows.ToDisplay(l).Text)], tokens, cancel.Token), cancel.Token);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            timer.Stop();
            if (_contextSyntaxCancel == cancel)
            {
                _contextSyntaxCancel = null;
            }
            cancel.Dispose();
        }
        SyntaxProgress(tokens);
    }

    private List<LineSelection> SelectionsFor(Hover hit, FileDiff diff)
    {
        var row = _rows[hit.Row];
        var cell = hit.Side == 0 ? row.Left : row.Right!;
        switch (hit.Target)
        {
            case HoverTarget.Hunk:
                return DiffRows.HunkSelections(diff, cell.Hunk);
            case HoverTarget.Group:
                var result = new List<LineSelection>();
                for (var r = cell.GroupStart; r <= cell.GroupEnd; r++)
                {
                    // In unified rows the block holds both sides' changes; in split rows only this side's.
                    var c = hit.Side == 0 ? _rows[r].Left : _rows[r].Right!;
                    if (c.IsChange) result.Add(new LineSelection(c.Hunk, c.Line));
                }
                return result;
            case HoverTarget.Line:
                return cell.IsChange ? [new LineSelection(cell.Hunk, cell.Line)] : [];
            default:
                return [];
        }
    }
}
