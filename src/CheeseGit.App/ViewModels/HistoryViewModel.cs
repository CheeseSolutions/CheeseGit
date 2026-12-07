using System.Collections.Concurrent;
using System.Globalization;
using Avalonia.Threading;
using CheeseGit.Core.Diff;
using CheeseGit.Core.Git;
using CheeseGit.Core.Repository;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CheeseGit.App.ViewModels;

/// <summary>
/// One history row. Text arrives asynchronously: the row is drawn at once with
/// its graph and fills in when the background reader delivers its metadata.
/// Reading a text property is what requests it, so only realized (visible)
/// rows are ever read.
/// </summary>
public sealed partial class CommitRow(HistoryViewModel owner, int row, Oid oid) : ObservableObject
{
    private CommitInfo? _info;
    private bool _requested;

    public HistoryViewModel Owner { get; } = owner;

    public int Row { get; } = row;

    public Oid Oid { get; } = oid;

    public string ShortHash { get; } = oid.ToShortHex();

    public bool IsHead => Owner.HeadOid == Oid;

    public bool IsLocalOnly => Owner.IsLocalOnly(Oid);

    private static readonly System.ComponentModel.PropertyChangedEventArgs IsLocalOnlyChanged = new(nameof(IsLocalOnly));

    internal void NotifyLocalOnly() => OnPropertyChanged(IsLocalOnlyChanged);

    /// <summary>Undo is offered on the commit HEAD's branch points to (not while browsing history).</summary>
    public bool CanUndo => IsHead && !Owner.BrowsingHistory;

    public string Summary => Info?.Summary ?? "";

    private static readonly System.ComponentModel.PropertyChangedEventArgs TextOpacityChanged = new(nameof(TextOpacity));

    /// <summary>While a dot is hovered, rows outside its lane chain fade (old app: to 30%).</summary>
    public double TextOpacity =>
        Owner.GraphFade > 0 && Owner.View is { } view && Row < view.Count && view.Layout.NodeColor(Row) != Owner.HighlightColor ? 0.3 : 1;

    internal void NotifyTextOpacity() => OnPropertyChanged(TextOpacityChanged);

    public string Author => Info?.Author.Name ?? "";

    public string Date => Info is { } i ? RelativeDate(i.Author.When) : "";

    public string ToolTip => Info is { } i ? $"{i.Summary}\n{i.Author.Name} <{i.Author.Email}>\n{i.Author.When.LocalDateTime:yyyy-MM-dd HH:mm}" : "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AdditionsText), nameof(DeletionsText), nameof(HasStats))]
    public partial CommitStats? Stats { get; private set; }

    public string AdditionsText => Stats is { Insertions: > 0 } s ? "+" + DisplayText.Count(s.Insertions) : "";

    public string DeletionsText => Stats is { Deletions: > 0 } s ? "−" + DisplayText.Count(s.Deletions) : "";

    public bool HasStats => Stats is { } s && (s.Insertions > 0 || s.Deletions > 0);

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    public partial bool HashCopied { get; private set; }

    internal CommitInfo? Info
    {
        get
        {
            if (_info is null && MarkRequested()) Owner.Request(this);
            return _info;
        }
    }

    /// <summary>True the first time: the row's metadata has not been asked for yet.</summary>
    internal bool MarkRequested()
    {
        if (_info is not null || _requested) return false;
        _requested = true;
        return true;
    }

    /// <summary>The read failed: the row asks again the next time it is drawn. UI thread only.</summary>
    internal void RequestFailed() => _requested = false;

    internal bool IsRequested => _requested;

    internal void Deliver(CommitInfo info, CommitStats? stats)
    {
        _info = info;
        Stats = stats;
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Author));
        OnPropertyChanged(nameof(Date));
        OnPropertyChanged(nameof(ToolTip));
    }

    internal void DeliverStats(CommitStats stats) => Stats = stats;

    internal void RefreshHead()
    {
        OnPropertyChanged(nameof(IsHead));
        OnPropertyChanged(nameof(CanUndo));
    }

    [RelayCommand]
    private async Task CopyHash()
    {
        await Owner.Tab.Shell.SetClipboardTextAsync(Oid.ToHex());
        HashCopied = true;
        DispatcherTimer.RunOnce(() => HashCopied = false, TimeSpan.FromSeconds(1.5));
    }

    /// <summary>The old app's <c>formatRelativeDate</c>.</summary>
    public static string RelativeDate(DateTimeOffset when, DateTimeOffset? now = null)
    {
        var elapsed = (now ?? DateTimeOffset.Now) - when;
        var minutes = (int)Math.Floor(elapsed.TotalMinutes);
        if (minutes < 1) return "just now";
        if (minutes < 60) return $"{minutes}m ago";
        var hours = minutes / 60;
        if (hours < 24) return $"{hours}h ago";
        var days = hours / 24;
        if (days == 1) return "yesterday";
        if (days < 30) return $"{days} days ago";
        // The app runs with invariant globalization, where "d" is the US month/day/year whatever
        // the user's locale: ISO dates read the same everywhere.
        return when.LocalDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}

/// <summary>A section header in the branch dropdown.</summary>
public sealed record BranchListHeader(string Text)
{
    public static readonly BranchListHeader Remote = new("Remote");
}

/// <summary>A branch in the graph's visibility list.</summary>
public sealed partial class GraphBranch(HistoryViewModel owner, string fullName, bool isRequired) : ObservableObject
{
    private const string Heads = "refs/heads/";
    private const string Remotes = "refs/remotes/";

    public string FullName { get; } = fullName;

    public bool IsRemote { get; } = fullName.StartsWith(Remotes, StringComparison.Ordinal);

    /// <summary>The branch name; for a remote branch, without the remote (shown beside it, as in the old app).</summary>
    public string Name { get; } = fullName.StartsWith(Heads, StringComparison.Ordinal) ? fullName[Heads.Length..]
        : RemoteParts(fullName) is { } parts ? parts.Branch
        : fullName;

    public string? Remote { get; } = RemoteParts(fullName)?.Remote;

    /// <summary>
    /// "origin/feature/x" splits at the first slash, like the old app: git allows slashes in
    /// remote names too, but the refs alone cannot tell where such a name ends.
    /// </summary>
    internal static (string Remote, string Branch)? RemoteParts(string fullName)
    {
        if (!fullName.StartsWith(Remotes, StringComparison.Ordinal)) return null;
        var rest = fullName[Remotes.Length..];
        var slash = rest.IndexOf('/');
        return slash > 0 ? (rest[..slash], rest[(slash + 1)..]) : null;
    }

    /// <summary>The current branch and the branches it was built on cannot be hidden: hiding them would hide nothing.</summary>
    public bool IsRequired { get; } = isRequired;

    [ObservableProperty]
    public partial bool IsVisible { get; set; }

    public string ToolTip => IsRequired ? "Required branch (always visible)" : IsVisible ? "Hide from graph" : "Show in graph";

    partial void OnIsVisibleChanged(bool value) => this.OnPropertyChanged(nameof(this.ToolTip));

    [RelayCommand]
    private void Toggle()
    {
        if (!IsRequired) owner.SetVisible(this, !IsVisible);
    }
}

/// <summary>
/// The history tab: the commit graph of the visible branches and the selected
/// commit's files and diff. The topology is loaded once and again when refs or
/// HEAD change; hiding and showing branches lays out the loaded DAG again
/// without asking git (docs/architecture.md, Graph).
/// </summary>
public sealed partial class HistoryViewModel : ObservableObject, IDisposable
{
    /// <summary>Commits whose metadata is read ahead of a requested row, so scrolling finds them ready.</summary>
    private const int Prefetch = 32;

    private readonly ConcurrentDictionary<Oid, CommitInfo> _infoCache = new();
    private readonly ConcurrentDictionary<Oid, CommitStats> _statsCache = new();
    // Most recent request first: while scrolling fast, what is on screen now
    // matters more than rows that have already scrolled past.
    private readonly ConcurrentStack<CommitRow> _requests = new();
    private readonly SemaphoreSlim _pending = new(0);
    private readonly CancellationTokenSource _stop = new();
    private readonly HashSet<string> _userVisible = new(StringComparer.Ordinal);
    private Thread? _reader;
    private HistoryGraph? _graph;
    private bool _loadQueued;
    private bool _loading;
    private bool _userChoseVisibility;
    private bool _commitGraphChecked;
    private Oid? _selectedOid;

    public HistoryViewModel(RepoTabViewModel tab, Services.DiffViewMode viewMode)
    {
        Tab = tab;
        Diff = new DiffViewModel(tab, viewMode);
        Details = new ChangeDetailsViewModel(tab, Diff, "Select a commit to view its changes.");
    }

    public RepoTabViewModel Tab { get; }

    /// <summary>The diff of the file selected in the commit's file list.</summary>
    public DiffViewModel Diff { get; }

    /// <summary>The selected commit's files and the selected file's diff.</summary>
    public ChangeDetailsViewModel Details { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(HasRows))]
    public partial HistoryView? View { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(HasRows))]
    public partial IReadOnlyList<CommitRow> Rows { get; private set; } = [];

    /// <summary>What the list shows: every row, or the search's matches.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoMatches))]
    public partial IReadOnlyList<CommitRow> DisplayRows { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearching), nameof(NoMatches), nameof(TextMargin))]
    public partial string SearchQuery { get; set; } = "";

    /// <summary>The query <see cref="DisplayRows"/> answers ("" for every row); it lags <see cref="SearchQuery"/> while a search runs.</summary>
    public string ShownQuery { get; private set; } = "";

    /// <summary>The search index is being read (one git log over the loaded history).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoMatches))]
    public partial bool SearchPending { get; private set; }

    /// <summary>While searching, rows are not adjacent, so the graph is hidden (old app).</summary>
    public bool IsSearching => SearchQuery.Trim().Length > 0;

    public bool NoMatches => IsSearching && !SearchPending && DisplayRows.Count == 0;

    /// <summary>The text column's margin: the graph's column provides the left gap, except while searching.</summary>
    // 6 px after the graph: the HEAD ring (radius 7) on the last lane touched the summary.
    public Avalonia.Thickness TextMargin => IsSearching ? new(12, 0, 12, 0) : new(6, 0, 12, 0);

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    /// <summary>Lanes the graph column reserves: the widest of the rows on screen (Phase 0).</summary>
    [ObservableProperty]
    public partial int GraphLanes { get; private set; } = 1;

    /// <summary>
    /// The dropdown's branches: local ones, then remote branches with no local branch of the same
    /// name (old app). A remote branch that has a local one (origin/main beside main) gets no row of
    /// its own; "Show all" still draws it, as the old app drew the remote's default branch.
    /// </summary>
    public IReadOnlyList<GraphBranch> Branches { get; private set; } = [];

    /// <summary><see cref="Branches"/> as the dropdown lists them, with a "Remote" header before the remote ones.</summary>
    public IReadOnlyList<object> BranchItems { get; private set; } = [];

    /// <summary>Remote branches left out of <see cref="Branches"/> because a local branch has their name.</summary>
    private IReadOnlyList<string> _trackedRemotes = [];

    public bool AllBranchesVisible => Branches.All(b => b.IsVisible);

    public string ToggleAllText => AllBranchesVisible ? "Hide all" : "Show all";

    public bool IsEmpty => View is not null && Rows.Count == 0;

    public bool HasRows => Rows.Count > 0;

    public Oid? HeadOid => Tab.Snapshot?.Head.Commit;

    public bool BrowsingHistory => Tab.BrowsingHistory;

    // A rebase detaches HEAD, so it looks like browsing history; switching back would leave the rebase stranded.
    public bool ShowJumpToPresent => BrowsingHistory && !Tab.IsRebasing;

    /// <summary>
    /// The branch whose history is being browsed: the one that was current when
    /// a commit was checked out from here. Without it (history browsing started
    /// elsewhere), the engine's guess from <see cref="HeadState.Branch"/>.
    /// </summary>
    public string? Anchor { get; private set; }

    /// <summary>The branch that keeps lane 0 and cannot be hidden.</summary>
    public string? MainBranch =>
        Tab.Snapshot?.Head is { } head && (head.BrowsingHistory ? Anchor ?? head.Branch : head.Branch) is { } name ? "refs/heads/" + name : null;

    // ── Selected commit ───────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(ContextLabel))]
    public partial CommitRow? Selected { get; private set; }

    public bool HasSelection => Selected is not null;

    /// <summary>"abc1234 - summary" above the diff, as in the old app.</summary>
    public string? ContextLabel => Selected is { } row ? $"{row.ShortHash} - {row.Summary}" : null;

    // ── Loading ───────────────────────────────────────────────────────

    /// <summary>Loads the history the first time the tab is shown.</summary>
    public void EnsureLoaded()
    {
        if (_graph is null && !_loading) Reload();
    }

    /// <summary>Called with every published snapshot; reloads when refs, HEAD or remotes changed.</summary>
    /// <summary>Another remote was chosen: local-only markers and the remote's default branch change.</summary>
    internal void OnRemoteChanged()
    {
        if (_graph is not null || _loading) Reload();
    }

    internal void OnSnapshot(SnapshotParts changed)
    {
        OnPropertyChanged(nameof(BrowsingHistory));
        OnPropertyChanged(nameof(ShowJumpToPresent));
        if ((changed & SnapshotParts.Head) != 0)
        {
            if (Tab.Snapshot?.Head.BrowsingHistory == false) Anchor = null;
            foreach (var row in Rows) row.RefreshHead();
        }
        if (_graph is null && !_loading) return; // Never shown: load on demand.
        if ((changed & (SnapshotParts.Refs | SnapshotParts.Head | SnapshotParts.Remotes)) != 0) Reload();
    }

    /// <summary>Completes when no load is running (or queued): the rows, the branch list and the local-only markers match the snapshot.</summary>
    internal async Task WhenIdleAsync()
    {
        while (_idle?.Task is { } load || !_localOnlyTask.IsCompleted)
        {
            await (_idle?.Task ?? _localOnlyTask);
        }
    }

    private TaskCompletionSource? _idle;

    /// <summary>Commits not on <see cref="_localOnlyRemote"/>, drawn hollow; the previous load's set until the new one arrives.</summary>
    private HashSet<Oid> _localOnly = new HashSet<Oid>();
    private string? _localOnlyRemote;
    private CancellationTokenSource? _localOnlyCancel;
    private Task _localOnlyTask = Task.CompletedTask;

    internal bool IsLocalOnly(Oid oid) => _localOnly.Contains(oid);

    private async void Reload()
    {
        if (_loading)
        {
            _loadQueued = true;
            return;
        }
        _loading = true;
        _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IsLoading = _graph is null;
        try
        {
            do
            {
                _loadQueued = false;
                var remote = Tab.Remote.Active;
                // The local-only walk runs after the graph is shown (FindLocalOnly), not inside the load.
                var graph = await Tab.ReadAsync("Load history", repo => repo.LoadHistoryAsync(new HistoryRequest(Remote: remote, LocalOnly: false)));
                if (graph is null || _stop.IsCancellationRequested) return;
                _graph = graph;
                // Another remote's markers would be wrong, not just stale.
                if (remote != _localOnlyRemote) SetLocalOnly(new HashSet<Oid>(), remote);
                await LayoutAsync();
                FindLocalOnly(graph, remote);
                _ = OfferCommitGraphAsync(graph.Dag.Count);
            }
            while (_loadQueued && !_stop.IsCancellationRequested);
        }
        finally
        {
            _loading = false;
            IsLoading = false;
            _idle?.TrySetResult();
            _idle = null;
        }
    }

    /// <summary>
    /// Finds the local-only commits for <paramref name="graph"/> in the background. It does not hold up the
    /// next load: with thousands of remote branches it is the slowest read of a load (33-45 s on a busy
    /// Windows machine), and a later graph cancels it, since its answer would be for refs that moved.
    /// </summary>
    private void FindLocalOnly(HistoryGraph graph, string? remote)
    {
        _localOnlyCancel?.Cancel();
        _localOnlyCancel = null;
        if (remote is null)
        {
            SetLocalOnly(new HashSet<Oid>(), null);
            return;
        }
        var cancel = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _localOnlyCancel = cancel;
        _localOnlyTask = Run();

        async Task Run()
        {
            HashSet<Oid>? found;
            try
            {
                found = await Tab.ReadAsync("Find local-only commits", repo => repo.LocalOnlyCommitsAsync(graph, remote, cancel.Token));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                if (_localOnlyCancel == cancel) _localOnlyCancel = null;
                cancel.Dispose();
            }
            if (found is null || !ReferenceEquals(graph, _graph)) return;
            SetLocalOnly(found, remote);
        }
    }

    private void SetLocalOnly(HashSet<Oid> commits, string? remote)
    {
        _localOnlyRemote = remote;
        if (commits.Count == 0 && _localOnly.Count == 0) return;
        _localOnly = commits;
        // Every row, not just those on screen: a realized row off screen would keep its old dot.
        foreach (var row in Rows) row.NotifyLocalOnly();
    }

    /// <summary>
    /// From this many commits on, a commit-graph is offered. Without one, the topology of 100k
    /// commits loads in 850 ms, with one in 180 ms; at 20k the difference is still ~170 ms per load.
    /// </summary>
    internal int CommitGraphOfferCommits { get; set; } = 20_000;

    /// <summary>Offers to write a commit-graph (docs/architecture.md, Git engine) once per repository, ever, if it would help.</summary>
    private async Task OfferCommitGraphAsync(int commits)
    {
        if (_commitGraphChecked || commits < CommitGraphOfferCommits) return;
        _commitGraphChecked = true;
        // ReadAsync returns null on failure, so the answer travels boxed.
        var missing = await Tab.ReadAsync("Check commit-graph", async repo => (object)await repo.CommitGraphMissingAsync()) is true;
        if (!missing || _stop.IsCancellationRequested || !Tab.MarkCommitGraphOffered()) return;
        Tab.Shell.ShowInfo(
            $"This repository has {DisplayText.Count(commits)} commits and no commit-graph file. Writing one (git commit-graph write) makes loading the history about 4× faster.",
            "Write commit-graph",
            WriteCommitGraphAsync,
            sticky: true);
    }

    internal async Task WriteCommitGraphAsync()
    {
        if (await Tab.RunAsync("Write commit-graph", (repo, ct) => repo.WriteCommitGraphAsync(ct), SnapshotParts.None))
        {
            Tab.Shell.ShowInfo("Commit-graph written: the history now loads faster.");
        }
    }

    /// <summary>The default remote (old app): origin, else the first. The remote button can choose another.</summary>
    internal static string? PickRemote(IReadOnlyList<RemoteInfo> remotes) =>
        remotes.FirstOrDefault(r => r.Name == "origin")?.Name ?? (remotes.Count > 0 ? remotes[0].Name : null);

    /// <summary>Filters and lays out the loaded DAG for the visible branches, off the UI thread.</summary>
    private async Task LayoutAsync()
    {
        if (_graph is not { } graph) return;
        var main = MainBranch;
        var head = HeadOid;
        var required = HistoryView.RequiredBranches(graph, main);
        // First load shows only the required branches (old app); later loads keep the user's choices.
        var visible = _userChoseVisibility ? required.Concat(_userVisible.Where(graph.Tips.ContainsKey)).ToList() : [.. required];
        var view = await Task.Run(() => HistoryView.Create(graph, visible, main, head));
        if (_stop.IsCancellationRequested || !ReferenceEquals(graph, _graph)) return;

        var shown = view.VisibleBranches.ToHashSet(StringComparer.Ordinal);
        var all = graph.Branches.Select(b => new GraphBranch(this, b, required.Contains(b)) { IsVisible = shown.Contains(b) }).ToList();
        var localNames = all.Where(b => !b.IsRemote).Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        var tracked = all.Where(b => b.IsRemote && !b.IsRequired && (b.Name == "HEAD" || localNames.Contains(b.Name))).ToList();
        var locals = all.Where(b => !b.IsRemote)
            .OrderBy(b => !b.IsRequired)
            .ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase);
        var remotes = all.Where(b => b.IsRemote).Except(tracked)
            .OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(b => b.Remote, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Branches = [.. locals, .. remotes];
        _trackedRemotes = [.. tracked.Select(b => b.FullName)];
        BranchItems = remotes.Count == 0 ? [.. Branches] : [.. locals, BranchListHeader.Remote, .. remotes];
        OnPropertyChanged(nameof(Branches));
        OnPropertyChanged(nameof(BranchItems));
        OnPropertyChanged(nameof(AllBranchesVisible));
        OnPropertyChanged(nameof(ToggleAllText));
        Apply(view);
    }

    private void Apply(HistoryView view)
    {
        _requests.Clear();
        var rows = new CommitRow[view.Count];
        for (var i = 0; i < rows.Length; i++)
        {
            var oid = view.Dag.OidAt(i);
            var row = new CommitRow(this, i, oid);
            if (_infoCache.TryGetValue(oid, out var info)) row.Deliver(info, _statsCache.TryGetValue(oid, out var s) ? s : null);
            rows[i] = row;
        }
        GraphFade = 0; // The hovered chain's colour means nothing in the new layout.
        View = view;
        HighlightHoveredBranch();
        Rows = rows;
        if (IsSearching)
        {
            _ = SearchAsync(debounce: false);
        }
        else
        {
            ShownQuery = "";
            DisplayRows = rows;
        }
        GraphLanes = Math.Max(1, Math.Min(view.Layout.LaneCount, 4));

        // Keep the selected commits selected when they are still shown.
        _picked.RemoveWhere(oid => view.Dag.IndexOf(oid) < 0);
        foreach (var oid in _picked) rows[view.Dag.IndexOf(oid)].IsSelected = true;
        OnPropertyChanged(nameof(PickedCount));
        OnPropertyChanged(nameof(HasPicked));
        OnPropertyChanged(nameof(CherryPickLabel));
        var selected = _selectedOid is { } oid2 && view.Dag.IndexOf(oid2) is var index and >= 0 ? rows[index] : null;
        if (selected is not null)
        {
            selected.IsSelected = true;
            Selected = selected;
        }
        else if (Selected is not null)
        {
            ClearSelection();
        }
    }

    internal void SetVisible(GraphBranch branch, bool visible)
    {
        _userChoseVisibility = true;
        CaptureVisible();
        if (visible) _userVisible.Add(branch.FullName);
        else _userVisible.Remove(branch.FullName);
        branch.IsVisible = visible;
        _ = LayoutAsync();
    }

    [RelayCommand]
    private void ToggleAll()
    {
        _userChoseVisibility = true;
        var showAll = !AllBranchesVisible;
        _userVisible.Clear();
        if (showAll)
        {
            foreach (var b in Branches) _userVisible.Add(b.FullName);
            foreach (var name in _trackedRemotes) _userVisible.Add(name);
        }
        _ = LayoutAsync();
    }

    private void CaptureVisible()
    {
        if (_userVisible.Count > 0) return;
        foreach (var b in Branches.Where(b => b.IsVisible && !b.IsRequired)) _userVisible.Add(b.FullName);
        if (View is { } view) foreach (var name in _trackedRemotes.Where(view.VisibleBranches.Contains)) _userVisible.Add(name);
    }

    // ── Hover highlighting ────────────────────────────────────────────

    /// <summary>
    /// The lane chain (layout colour) of the dot under the pointer. It stays set after the pointer
    /// leaves, so the fade back animates from the right chain.
    /// </summary>
    [ObservableProperty]
    public partial int HighlightColor { get; private set; } = -1;

    /// <summary>
    /// 1 while a dot is hovered: the graph fades every other chain (to 10%) and the other rows'
    /// text (to 30%), as the old app faded every other branch. The old app found a commit's branch
    /// with the ownership walk the rewrite dropped (#59); a colour chain is what the eye follows
    /// as one line, and the layout knows it exactly.
    /// </summary>
    [ObservableProperty]
    public partial double GraphFade { get; private set; }

    private string? _hoveredBranch;
    private int _visibleFirst;
    private int _visibleLast = -1;

    /// <summary>The graph reports the dot under the pointer, or null when it leaves.</summary>
    public void HoverDot(CommitRow? row)
    {
        if (row is not null && !IsSearching && View is { } view && row.Row < view.Count)
        {
            HighlightColor = view.Layout.NodeColor(row.Row);
            GraphFade = 1;
        }
        else
        {
            GraphFade = 0;
        }
        NotifyTextOpacity();
    }

    /// <summary>
    /// A row of the branch dropdown reports its branch (full ref name), or null when the pointer leaves.
    /// It lights up the chain the branch's tip is on, as hovering that dot does. A hidden branch whose
    /// commits are not drawn has nothing to light up.
    /// </summary>
    public void HoverBranch(string? fullName)
    {
        if (fullName == _hoveredBranch) return;
        _hoveredBranch = fullName;
        HighlightHoveredBranch();
    }

    // Also after each layout: the eye toggle lays out again under the pointer, which enters nothing new.
    private void HighlightHoveredBranch()
    {
        if (_hoveredBranch is { } branch && !IsSearching && View is { } view
            && view.Graph.Tips.TryGetValue(branch, out var tip) && view.Dag.IndexOf(tip) is var row and >= 0)
        {
            HighlightColor = view.Layout.NodeColor(row);
            GraphFade = 1;
        }
        else
        {
            GraphFade = 0;
        }
        NotifyTextOpacity();
    }

    /// <summary>
    /// What a dot's tooltip says: the branches of its line, then what clicking does (a branch's tip
    /// switches to the branch, see <see cref="CheckoutCommand"/>). Null with nothing to say.
    /// </summary>
    public string? DotToolTip(CommitRow row)
    {
        if (View is not { } view || row.Row >= view.Count) return null;
        var (branches, merged) = view.BranchesOnLine(row.Row);
        const int MaxNames = 3;
        var line = branches.Count == 0 ? null
            : (merged ? "Merged into " : "") + string.Join(", ", branches.Take(MaxNames)) + (branches.Count > MaxNames ? $" and {branches.Count - MaxNames} more" : "");
        var action = row.IsHead ? null
            : view.Graph.RefsOf(row.Oid).FirstOrDefault(r => r.Kind == RefKind.LocalBranch) is { } local ? $"Switch to {local.ShortName}"
            : "Check out this commit";
        return line is null ? action : action is null ? line : $"{line}\n{action}";
    }

    /// <summary>Rows off screen read the opacity when they are realized, so only those on screen are told.</summary>
    private void NotifyTextOpacity()
    {
        var rows = DisplayRows;
        for (var i = Math.Max(0, _visibleFirst - 4); i <= Math.Min(rows.Count - 1, _visibleLast + 4); i++) rows[i].NotifyTextOpacity();
    }

    /// <summary>The view reports which rows are on screen; the graph column follows their widest lane.</summary>
    public void SetVisibleRange(int first, int last)
    {
        (_visibleFirst, _visibleLast) = (first, last);
        if (View is not { } view || view.Count == 0) return;
        first = Math.Clamp(first, 0, view.Count - 1);
        last = Math.Clamp(last, first, view.Count - 1);
        var lanes = 1;
        for (var row = first; row <= last; row++)
        {
            lanes = Math.Max(lanes, view.Layout.NodeLane(row) + 1);
            foreach (var s in view.Layout.SegmentsOf(row)) lanes = Math.Max(lanes, Math.Max(s.FromLane, s.ToLane) + 1);
        }
        GraphLanes = lanes;
    }

    // ── Metadata ──────────────────────────────────────────────────────

    /// <summary>Asks for a row's metadata (and the rows after it). Never blocks.</summary>
    internal void Request(CommitRow row)
    {
        var rows = Rows;
        var end = Math.Min(rows.Count, row.Row + Prefetch);
        // Pushed furthest first, so the requested row pops first.
        for (var r = end - 1; r > row.Row; r--)
        {
            if (ReferenceEquals(rows[r].Owner, this) && rows[r].MarkRequested()) Push(rows[r]);
        }
        Push(row);
    }

    private void Push(CommitRow row)
    {
        _requests.Push(row);
        _pending.Release();
        if (_reader is null)
        {
            _reader = new Thread(ReadLoop) { IsBackground = true, Name = "commit metadata" };
            _reader.Start();
        }
    }

    // The only thread that reads metadata for the list. Results are batched
    // into one UI-thread post per burst, not one per row (Phase 0: reading
    // metadata on the UI thread cost p95 18 → 32 ms frames).
    private void ReadLoop()
    {
        var batch = new List<(CommitRow Row, CommitInfo Info)>();
        try
        {
            while (true)
            {
                _pending.Wait(_stop.Token);
                if (Tab.Session?.Repository is not { } repo) continue;
                do
                {
                    if (!_requests.TryPop(out var row)) continue;
                    CommitInfo info;
                    try
                    {
                        info = _infoCache.GetOrAdd(row.Oid, oid => repo.GetCommit(oid) ?? Missing(oid));
                    }
                    catch (Exception e) when (e is IOException or GitException)
                    {
                        // cat-file died and could not restart (the repository was moved or deleted, the
                        // process was killed). Nothing is cached: the row asks again when it is next drawn.
                        Dispatcher.UIThread.Post(row.RequestFailed);
                        continue;
                    }
                    batch.Add((row, info));
                }
                while (batch.Count < 256 && _pending.Wait(0));

                // Text first: line totals take a git process per batch (and
                // long for big commits), so they follow in a second post.
                var delivered = batch.Select(b => (b.Row, b.Info, Stats: _statsCache.TryGetValue(b.Row.Oid, out var s) ? s : null)).ToArray();
                batch.Clear();
                // Nothing reaches the dispatcher once the tab is closed.
                _stop.Token.ThrowIfCancellationRequested();
                Dispatcher.UIThread.Post(() =>
                {
                    foreach (var (row, info, stats) in delivered) row.Deliver(info, stats);
                    if (Selected is { } selected && delivered.Any(d => d.Row == selected)) OnPropertyChanged(nameof(ContextLabel));
                });

                var needStats = delivered.Where(d => d.Stats is null).Select(d => d.Row).ToList();
                if (needStats.Count == 0) continue;
                try
                {
                    using var _ = GitRunner.BeginOperation("Read commit stats", background: true);
                    var oids = needStats.Select(r => r.Oid).Distinct().ToList();
                    foreach (var (oid, stats) in repo.CommitStatsAsync(oids, _stop.Token).GetAwaiter().GetResult()) _statsCache[oid] = stats;
                }
                catch (GitException)
                {
                    continue; // Stats are decoration; the rows still show their text.
                }
                _stop.Token.ThrowIfCancellationRequested();
                Dispatcher.UIThread.Post(() =>
                {
                    foreach (var row in needStats)
                    {
                        if (_statsCache.TryGetValue(row.Oid, out var stats)) row.DeliverStats(stats);
                    }
                });
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
            // The tab was closed.
        }
    }

    private static CommitInfo Missing(Oid oid)
    {
        var nobody = new Signature("?", "", DateTimeOffset.UnixEpoch);
        return new CommitInfo(oid, [], nobody, nobody, "(missing)");
    }

    // ── Search ────────────────────────────────────────────────────────

    private HistoryGraph? _indexGraph;
    private Dictionary<Oid, CommitSummary> _index = [];
    private int _searchVersion;

    partial void OnSearchQueryChanged(string value) => _ = this.SearchAsync(debounce: true);

    /// <summary>
    /// Filters the rows by id, subject, author and ref names. The old app
    /// searched only the 500 commits it had loaded; this searches the whole
    /// loaded history, through an index read once per history load.
    /// </summary>
    private async Task SearchAsync(bool debounce)
    {
        var version = ++_searchVersion;
        var query = SearchQuery.Trim();
        if (query.Length == 0)
        {
            SearchPending = false;
            ShownQuery = "";
            DisplayRows = Rows;
            return;
        }
        if (debounce) await Task.Delay(150);
        if (version != _searchVersion || _graph is not { } graph) return;

        if (!ReferenceEquals(_indexGraph, graph))
        {
            SearchPending = true;
            var revisions = graph.Tips.Keys.Concat(HeadOid is { } head ? [head.ToHex()] : []).ToList();
            var summaries = await Tab.ReadAsync("Search history", repo => repo.CommitSummariesAsync(revisions));
            if (summaries is not null && ReferenceEquals(graph, _graph))
            {
                _index = summaries.ToDictionary(c => c.Oid);
                _indexGraph = graph;
            }
            if (version != _searchVersion) return;
            SearchPending = false;
        }

        var rows = Rows;
        var index = _index;
        var matches = await Task.Run(() => rows.Where(r => Matches(r, query, index, graph)).ToArray());
        if (version != _searchVersion) return;
        ShownQuery = query;
        DisplayRows = matches;
    }

    private static bool Matches(CommitRow row, string query, Dictionary<Oid, CommitSummary> index, HistoryGraph graph)
    {
        if (row.Oid.ToHex().Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        if (index.TryGetValue(row.Oid, out var c)
            && (c.Summary.Contains(query, StringComparison.OrdinalIgnoreCase) || c.Author.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
        return graph.RefsOf(row.Oid).Any(r => r.ShortName.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private static int IndexOf(IReadOnlyList<CommitRow> rows, CommitRow row)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] == row) return i;
        }
        return -1;
    }

    [RelayCommand]
    private void ClearSearch() => SearchQuery = "";

    // ── Selection and commit details ──────────────────────────────────

    /// <summary>Selects only <paramref name="row"/> and shows its details.</summary>
    public void Select(CommitRow row)
    {
        SetPicked([row]);
        _anchorOid = row.Oid;
        ShowDetails(row);
    }

    /// <summary>
    /// A click on a row (old app's HistoryList): Ctrl (⌘) toggles it in the selection, Shift selects
    /// the range from the last clicked row (adding to the selection with Ctrl too). The details panel
    /// follows the clicked row. Several selected commits can be cherry-picked.
    /// </summary>
    public void Click(CommitRow row, bool ctrl, bool shift)
    {
        var rows = DisplayRows;
        if (shift && _anchorOid is { } anchorOid && rows.FirstOrDefault(r => r.Oid == anchorOid) is { } anchor)
        {
            var (from, to) = (IndexOf(rows, anchor), IndexOf(rows, row));
            var range = rows.Skip(Math.Min(from, to)).Take(Math.Abs(to - from) + 1);
            SetPicked(ctrl ? [.. PickedRows(), .. range] : range);
            ShowDetails(row);
            return;
        }
        if (ctrl)
        {
            _anchorOid = row.Oid;
            if (_picked.Contains(row.Oid))
            {
                SetPicked(PickedRows().Where(r => r != row));
                if (row == Selected)
                {
                    if (PickedRows().LastOrDefault() is { } other) ShowDetails(other);
                    else ClearSelection();
                }
                return;
            }
            SetPicked([.. PickedRows(), row]);
            ShowDetails(row);
            return;
        }
        Select(row);
    }

    private readonly HashSet<Oid> _picked = [];

    private Oid? _anchorOid;

    private IEnumerable<CommitRow> PickedRows() => Rows.Where(r => _picked.Contains(r.Oid));

    private void SetPicked(IEnumerable<CommitRow> rows)
    {
        var next = rows.ToList();
        foreach (var r in PickedRows()) r.IsSelected = false;
        _picked.Clear();
        foreach (var r in next)
        {
            _picked.Add(r.Oid);
            r.IsSelected = true;
        }
        OnPropertyChanged(nameof(PickedCount));
        OnPropertyChanged(nameof(HasPicked));
        OnPropertyChanged(nameof(CherryPickLabel));
    }

    private void ShowDetails(CommitRow row)
    {
        if (row == Selected) return;
        Selected = row;
        _selectedOid = row.Oid;
        LoadDetails(row.Oid);
    }

    /// <summary>The selected commits (old app: the cherry-pick button shows for any selection).</summary>
    public int PickedCount => _picked.Count;

    public bool HasPicked => _picked.Count > 0;

    public string CherryPickLabel => $"Cherry-pick {PickedCount} {(PickedCount == 1 ? "commit" : "commits")}";

    /// <summary>The selected commits oldest first (the list is newest first), the order git picks them in.</summary>
    public IReadOnlyList<Oid> PickedOldestFirst() => [.. Rows.Where(r => _picked.Contains(r.Oid)).Reverse().Select(r => r.Oid)];

    [RelayCommand]
    private async Task CherryPick()
    {
        var commits = PickedOldestFirst();
        if (commits.Count == 0) return;
        if (await Tab.CherryPickAsync(commits)) SetPicked([]);
    }

    /// <summary>Up/Down in the list.</summary>
    public CommitRow? Move(int delta)
    {
        var rows = DisplayRows;
        if (rows.Count == 0) return null;
        var current = Selected is { } s ? (IsSearching ? IndexOf(rows, s) : s.Row) : -1;
        var row = rows[current < 0 ? 0 : Math.Clamp(current + delta, 0, rows.Count - 1)];
        if (row != Selected) Select(row);
        return row;
    }

    private void ClearSelection()
    {
        if (Selected is { } previous) previous.IsSelected = false;
        SetPicked([]);
        Selected = null;
        _selectedOid = null;
        Details.Clear();
    }

    private void LoadDetails(Oid commit) =>
        Details.Load(commit, "List commit files",
            async repo => new CommitFileChanges(await repo.ListCommitFilesAsync(commit), await repo.CommitFileStatsAsync(commit)),
            (repo, path) => repo.DiffCommitFileAsync(commit, path));

    // ── Actions ───────────────────────────────────────────────────────

    /// <summary>
    /// Checks out a commit to browse history. A commit that is a local
    /// branch's tip switches to that branch instead, as in the old app.
    /// </summary>
    [RelayCommand]
    private async Task Checkout(CommitRow row)
    {
        if (row.IsHead || _graph is not { } graph) return;
        var branch = graph.RefsOf(row.Oid).FirstOrDefault(r => r.Kind == RefKind.LocalBranch);
        if (branch is not null)
        {
            await Tab.SwitchAsync($"Switch to {branch.ShortName}", branch.ShortName, (repo, ct) => repo.SwitchBranchAsync(branch.ShortName, ct));
            return;
        }
        var anchor = MainBranch is { } main ? main["refs/heads/".Length..] : null;
        // Set before: the history lays out the browsed commit (with the anchor in lane 0) before the run returns.
        var previous = Anchor;
        Anchor ??= anchor;
        if (!await Tab.RunAsync($"Check out {row.ShortHash}", (repo, ct) => repo.CheckoutCommitAsync(row.Oid, ct), blocking: true))
        {
            Anchor = previous;
        }
    }

    /// <summary>Leaves history browsing: back to the branch whose history was being explored.</summary>
    [RelayCommand]
    private async Task JumpToPresent()
    {
        var branch = MainBranch is { } main ? main["refs/heads/".Length..] : null;
        if (branch is null) return;
        await Tab.SwitchAsync($"Switch to {branch}", branch, (repo, ct) => repo.SwitchBranchAsync(branch, ct));
    }

    /// <summary>Reverts the row's commit on the current branch (old app: no confirmation; the revert is a new commit).</summary>
    [RelayCommand]
    private Task Revert(CommitRow row) => Tab.RevertAsync(row.Oid);

    [RelayCommand]
    private async Task UndoCommit(CommitRow row)
    {
        if (!row.CanUndo) return;
        await Tab.Staging.UndoLastCommitAsync();
        Tab.LeftTab = LeftPanelTab.Staging;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _pending.Release();
    }
}
