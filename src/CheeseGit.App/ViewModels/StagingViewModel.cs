using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CheeseGit.Core.Diff;
using CheeseGit.Core.Git;
using CheeseGit.Core.Repository;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CheeseGit.App.ViewModels;

/// <summary>One file in the staged or unstaged list.</summary>
public sealed partial class FileRow(FileChange change, DiffArea area) : ObservableObject
{
    public FileChange Change { get; } = change;

    public GitPath Path => Change.Path;

    public DiffArea Area { get; } = area;

    public string DisplayPath { get; } = DisplayText.Path(change.Path);

    /// <summary>"old → new" for renames, shown as the tooltip.</summary>
    public string ToolTip { get; } = change.OriginalPath is { } from ? $"{DisplayText.Path(from)} → {DisplayText.Path(change.Path)}" : DisplayText.Path(change.Path);

    public string Letter => Change.Status switch
    {
        FileStatus.Added => "A",
        FileStatus.Deleted => "D",
        FileStatus.Renamed => "R",
        FileStatus.Copied => "C",
        FileStatus.TypeChanged => "T",
        FileStatus.Untracked => "U",
        FileStatus.Conflicted => "!",
        _ => "M",
    };

    public string StatusName => Change.Status.ToString();

    // The real path, not the display text: control characters are escaped for display only.
    internal Task CopyPathAsync(IAppShell shell) => shell.SetClipboardTextAsync(Path.ToString());

    internal Task CopyNameAsync(IAppShell shell) => shell.SetClipboardTextAsync(Path.Name);

    /// <summary>Stored in Git LFS: the row shows an "LFS" tag.</summary>
    public bool IsLfs => Change.IsLfs;

    // Badge colours of the old app's FileStatusBadge.
    public bool IsGreen => Change.Status is FileStatus.Added or FileStatus.Untracked;

    public bool IsAccent => Change.Status is FileStatus.Modified or FileStatus.TypeChanged;

    public bool IsRed => Change.Status is FileStatus.Deleted or FileStatus.Conflicted;

    public bool IsMuted => Change.Status is FileStatus.Renamed or FileStatus.Copied;

    /// <summary>Part of the multi-selection.</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>The file whose diff is shown.</summary>
    [ObservableProperty]
    public partial bool IsCurrent { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AdditionsText), nameof(DeletionsText))]
    public partial FileStats? Stats { get; set; }

    public string AdditionsText => Stats is { Additions: > 0 } s ? "+" + DisplayText.Count(s.Additions) : "";

    public string DeletionsText => Stats is { Deletions: > 0 } s ? "−" + DisplayText.Count(s.Deletions) : "";

    /// <summary>Same file with the same kind of change: the row can be kept (and its selection with it).</summary>
    internal bool SameAs(FileChange other) => Change == other;
}

/// <summary>A list that can be replaced in one notification; one per 1,000 inserts would freeze on huge worktrees.</summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        Items.Clear();
        foreach (var item in items) Items.Add(item);
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

/// <summary>One of the two file lists (unstaged or staged) with its filter, selection and stats.</summary>
public sealed partial class FileListViewModel(StagingViewModel owner, DiffArea area) : ObservableObject
{
    // Above this, small edits are applied as one reset instead of item by item.
    private const int IncrementalLimit = 200;

    private List<FileRow> _all = [];
    private Dictionary<GitPath, FileStats> _stats = [];
    private FileRow? _anchor;

    public DiffArea Area { get; } = area;

    public bool IsStaged => Area == DiffArea.Staged;

    public string Title => IsStaged ? "Staged Changes" : "Unstaged Changes";

    /// <summary>The rows that pass the filter, in path order.</summary>
    public BulkObservableCollection<FileRow> Rows { get; } = [];

    public IReadOnlyList<FileRow> All => _all;

    public int TotalCount => _all.Count;

    public bool IsEmpty => _all.Count == 0;

    public bool HasRows => Rows.Count > 0;

    public bool NothingMatches => _all.Count > 0 && Rows.Count == 0;

    public string EmptyText => IsStaged ? "No staged changes." : "No unstaged changes.";

    /// <summary>Old app: an empty staged list offers an empty commit, as the clean working tree does.</summary>
    public bool ShowEmptyCommitLink => IsStaged && IsEmpty && owner.ShowEmptyCommitLink;

    public IRelayCommand EnableEmptyCommitCommand => owner.EnableEmptyCommitCommand;

    public string NoMatchText => IsStaged ? "No staged files match your filter." : "No unstaged files match your filter.";

    public IEnumerable<FileRow> Selected => Rows.Where(r => r.IsSelected);

    public int SelectedCount => Rows.Count(r => r.IsSelected);

    [ObservableProperty]
    public partial string TotalAdditions { get; private set; } = "";

    [ObservableProperty]
    public partial string TotalDeletions { get; private set; } = "";

    /// <summary>Width of the per-row stats columns so numbers line up (old app: computeStatWidths).</summary>
    [ObservableProperty]
    public partial double AdditionsWidth { get; private set; }

    [ObservableProperty]
    public partial double DeletionsWidth { get; private set; }

    public bool ShiftHeld => owner.ShiftHeld;

    /// <summary>"Stage All ↓", "Stage 3 Selected ↓", or the discard variants while Shift is held.</summary>
    public string BulkActionText
    {
        get
        {
            var n = SelectedCount;
            if (ShiftHeld) return n > 1 ? $"Discard {n} Selected ✕" : "Discard All ✕";
            if (IsStaged) return n > 1 ? $"↑ Unstage {n} Selected" : "↑ Unstage All";
            return n > 1 ? $"Stage {n} Selected ↓" : "Stage All ↓";
        }
    }

    public string BulkActionToolTip
    {
        get
        {
            var n = SelectedCount;
            var what = IsStaged ? "staged" : "unstaged";
            if (ShiftHeld) return n > 1 ? $"Discard {n} selected {what} changes" : $"Discard all {what} changes";
            var verb = IsStaged ? "Unstage" : "Stage";
            return n > 1 ? $"{verb} {n} selected files" : $"{verb} all changes";
        }
    }

    internal void NotifyEmptyCommitLink() => OnPropertyChanged(nameof(ShowEmptyCommitLink));

    internal void NotifyShift()
    {
        OnPropertyChanged(nameof(ShiftHeld));
        NotifySelection();
    }

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(BulkActionText));
        OnPropertyChanged(nameof(BulkActionToolTip));
    }

    /// <summary>Takes the new list of changes, keeping row objects (and their selection) for unchanged files.</summary>
    internal void SetChanges(IReadOnlyList<FileChange> changes, string filter)
    {
        var old = _all.ToDictionary(r => r.Path);
        _all = changes.Select(c => old.TryGetValue(c.Path, out var row) && row.SameAs(c) ? row : new FileRow(c, Area)).ToList();
        foreach (var row in _all) row.Stats = _stats.GetValueOrDefault(row.Path);
        if (_anchor is not null && !_all.Contains(_anchor)) _anchor = null;
        ApplyFilter(filter);
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ShowEmptyCommitLink));
    }

    internal void ApplyFilter(string filter)
    {
        var visible = filter.Length == 0
            ? _all
            : _all.Where(r => r.DisplayPath.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var row in Rows.Except(visible)) row.IsSelected = false;
        UpdateRows(Rows, visible);
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(NothingMatches));
        NotifySelection();
    }

    /// <summary>
    /// Brings <paramref name="rows"/> to <paramref name="target"/> (both in path
    /// order) with item-level changes when there are few, so the list keeps its
    /// scroll position; a reset otherwise.
    /// </summary>
    private static void UpdateRows(BulkObservableCollection<FileRow> rows, IReadOnlyList<FileRow> target)
    {
        var keep = target.ToHashSet();
        var removals = rows.Count(r => !keep.Contains(r));
        if (removals + Math.Max(0, target.Count - (rows.Count - removals)) > IncrementalLimit)
        {
            rows.ReplaceAll(target);
            return;
        }
        for (var i = rows.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(rows[i])) rows.RemoveAt(i);
        }
        for (var i = 0; i < target.Count; i++)
        {
            if (i < rows.Count && ReferenceEquals(rows[i], target[i])) continue;
            rows.Insert(i, target[i]);
        }
    }

    internal void SetStats(IReadOnlyList<FileStats> list)
    {
        _stats = list.GroupBy(s => s.Path).ToDictionary(g => g.Key, g => g.Last());
        int adds = 0, dels = 0, addChars = 0, delChars = 0;
        foreach (var row in _all)
        {
            // An LFS file's counts are its pointer's lines (+3 −3), which say nothing about the file.
            row.Stats = row.IsLfs ? null : _stats.GetValueOrDefault(row.Path);
            if (row.Stats is not { } s) continue;
            adds += s.Additions;
            dels += s.Deletions;
            addChars = Math.Max(addChars, row.AdditionsText.Length);
            delChars = Math.Max(delChars, row.DeletionsText.Length);
        }
        TotalAdditions = adds > 0 ? "+" + DisplayText.Count(adds) : "";
        TotalDeletions = dels > 0 ? "−" + DisplayText.Count(dels) : "";
        // About one digit width of the 11 px UI font.
        AdditionsWidth = addChars * 7;
        DeletionsWidth = delChars * 7;
    }

    /// <summary>Click semantics of the old app: plain click selects and shows the diff, Ctrl toggles, Shift selects a range.</summary>
    public void Click(FileRow row, bool ctrl, bool shift)
    {
        owner.ClearSelection(except: this);
        if (shift)
        {
            var from = _anchor is not null ? Rows.IndexOf(_anchor) : -1;
            var to = Rows.IndexOf(row);
            if (from < 0) from = to;
            if (!ctrl)
            {
                foreach (var r in Rows) r.IsSelected = false;
            }
            for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++) Rows[i].IsSelected = true;
        }
        else if (ctrl)
        {
            row.IsSelected = !row.IsSelected;
            _anchor = row;
        }
        else
        {
            foreach (var r in Rows) r.IsSelected = r == row;
            _anchor = row;
            owner.ShowDiff(row);
        }
        NotifySelection();
    }

    /// <summary>Arrow keys: move the current file up or down.</summary>
    public void Move(int delta)
    {
        if (Rows.Count == 0) return;
        var current = Rows.FirstOrDefault(r => r.IsCurrent);
        var index = current is null ? (delta > 0 ? 0 : Rows.Count - 1) : Math.Clamp(Rows.IndexOf(current) + delta, 0, Rows.Count - 1);
        Click(Rows[index], ctrl: false, shift: false);
    }

    internal void ClearSelection()
    {
        foreach (var r in Rows) r.IsSelected = false;
        _anchor = null;
        NotifySelection();
    }

    internal FileRow? Find(GitPath path) => _all.FirstOrDefault(r => r.Path == path);

    [RelayCommand]
    private Task BulkAction() => owner.BulkActionAsync(this);

    // Concurrent: the command is shared by every row, and an AsyncRelayCommand refuses clicks while
    // it runs, so arrows clicked before the previous stage had refreshed were dropped. The session
    // serializes the git calls; a discard's confirmation is modal.
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task RowAction(FileRow row) => owner.RowActionAsync(row);

    [RelayCommand]
    private Task CopyPath(FileRow row) => row.CopyPathAsync(owner.Shell);

    [RelayCommand]
    private Task CopyName(FileRow row) => row.CopyNameAsync(owner.Shell);
}

/// <summary>The staging tab: both file lists, the filter and the commit form.</summary>
public sealed partial class StagingViewModel : ObservableObject
{
    // Counting lines reads every untracked file; past this many, untracked files show no counts.
    private const int MaxUntrackedStats = 2000;

    private readonly RepoTabViewModel _tab;
    private int _statsVersion;

    internal IAppShell Shell => _tab.Shell;

    public StagingViewModel(RepoTabViewModel tab)
    {
        _tab = tab;
        Unstaged = new FileListViewModel(this, DiffArea.Unstaged);
        Staged = new FileListViewModel(this, DiffArea.Staged);
        tab.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RepoTabViewModel.ShiftHeld))
            {
                Unstaged.NotifyShift();
                Staged.NotifyShift();
            }
            else if (e.PropertyName == nameof(RepoTabViewModel.Snapshot))
            {
                NotifyCommitState();
            }
        };
    }

    public FileListViewModel Unstaged { get; }

    public FileListViewModel Staged { get; }

    public bool ShiftHeld => _tab.ShiftHeld;

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsClean), nameof(HasChanges))]
    public partial bool Loaded { get; private set; }

    public bool IsClean => Loaded && Unstaged.IsEmpty && Staged.IsEmpty;

    public bool HasChanges => Loaded && !IsClean;

    // ── Commit form ───────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCommit), nameof(CanStash))]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand), nameof(StashStagedCommand))]
    public partial string Summary { get; set; } = "";

    [ObservableProperty]
    public partial string Description { get; set; } = "";

    /// <summary>Suggested summary when exactly one file is staged ("Update README.md"), used when Summary is empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryPlaceholder), nameof(CanCommit), nameof(CanStash))]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand), nameof(StashStagedCommand))]
    public partial string DefaultSummary { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCommit), nameof(CommitButtonText), nameof(ShowEmptyCommitLink))]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand))]
    public partial bool EmptyCommitMode { get; set; }

    partial void OnEmptyCommitModeChanged(bool value) => this.Staged.NotifyEmptyCommitLink();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCommit), nameof(CanStash), nameof(CommitButtonText))]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand), nameof(StashStagedCommand))]
    public partial bool Committing { get; private set; }

    public string SummaryPlaceholder => DefaultSummary.Length > 0 ? DefaultSummary : "Summary (required)";

    private string EffectiveSummary => Summary.Trim().Length > 0 ? Summary.Trim() : DefaultSummary;

    /// <summary>
    /// A paused merge, revert or cherry-pick: a plain commit would finish it with this form's
    /// message (or fail on unmerged files). The conflict dialog finishes it with git's message.
    /// </summary>
    private bool InOperation => _tab.HasOperation;

    public bool CanCommit => !_tab.BrowsingHistory && !InOperation && _tab.IsLoaded && (EmptyCommitMode || !Staged.IsEmpty)
        && EffectiveSummary.Length > 0 && !Committing;

    public bool CanStash => !_tab.BrowsingHistory && !InOperation && !Staged.IsEmpty && EffectiveSummary.Length > 0 && !Committing;

    public bool ShowMoreActions => !_tab.BrowsingHistory && !InOperation && !Staged.IsEmpty;

    public bool ShowEmptyCommitLink => !EmptyCommitMode && !_tab.BrowsingHistory && !InOperation;

    public string CommitButtonText =>
        Committing ? "Committing…"
        : InOperation ? $"{_tab.OperationName} in progress"
        : _tab.BrowsingHistory ? "Viewing history"
        : EmptyCommitMode ? $"Make empty commit to {_tab.BranchText}"
        : $"Commit to {_tab.BranchText}";

    public string? CommitToolTip =>
        _tab.IsRebasing ? "Stage the resolved files, then continue the rebase in the banner"
        : InOperation ? $"Finish or abort the {_tab.OperationName.ToLowerInvariant()} with Resolve conflicts in the banner"
        : _tab.BrowsingHistory ? "Cannot commit while viewing history — jump back to present or create a new branch"
        : !EmptyCommitMode && Staged.IsEmpty ? "No staged files to commit"
        : EffectiveSummary.Length == 0 ? "A commit summary is required"
        : "Commit (Ctrl+Enter)";

    private void NotifyCommitState()
    {
        OnPropertyChanged(nameof(CanCommit));
        OnPropertyChanged(nameof(CanStash));
        OnPropertyChanged(nameof(ShowMoreActions));
        OnPropertyChanged(nameof(ShowEmptyCommitLink));
        Staged.NotifyEmptyCommitLink();
        OnPropertyChanged(nameof(CommitButtonText));
        OnPropertyChanged(nameof(CommitToolTip));
        CommitCommand.NotifyCanExecuteChanged();
        StashStagedCommand.NotifyCanExecuteChanged();
    }

    partial void OnFilterChanged(string value)
    {
        var filter = value.Trim();
        this.Unstaged.ApplyFilter(filter);
        this.Staged.ApplyFilter(filter);
        this.Unstaged.ClearSelection();
        this.Staged.ClearSelection();
    }

    [RelayCommand]
    private void ClearFilter() => Filter = "";

    /// <summary>Projects a new snapshot onto the lists. Nothing here is a second source of truth: it is rebuilt from the snapshot every time.</summary>
    internal void Apply(RepoSnapshot snapshot, RepoSnapshot? previous)
    {
        var filter = Filter.Trim();
        var statusChanged = previous is null || !ReferenceEquals(previous.Status, snapshot.Status);
        if (statusChanged)
        {
            Unstaged.SetChanges(snapshot.Status.Unstaged.ToList(), filter);
            Staged.SetChanges(snapshot.Status.Staged.ToList(), filter);
            // The old app: a status change cancels empty-commit mode.
            if (previous is not null && EmptyCommitMode && !snapshot.Status.Entries.SequenceEqual(previous.Status.Entries)) EmptyCommitMode = false;
        }
        Loaded = true;
        OnPropertyChanged(nameof(IsClean));
        OnPropertyChanged(nameof(HasChanges));
        DefaultSummary = SuggestSummary(Staged.All);
        NotifyCommitState();
        SyncCurrentFile();
    }

    internal static string SuggestSummary(IReadOnlyList<FileRow> staged)
    {
        if (staged.Count != 1) return "";
        var c = staged[0].Change;
        var name = DisplayText.Name(c.Path);
        return c.Status switch
        {
            FileStatus.Added or FileStatus.Untracked => $"Add {name}",
            FileStatus.Deleted => $"Delete {name}",
            FileStatus.Renamed => $"Rename {name}",
            FileStatus.Copied => $"Copy {name}",
            _ => $"Update {name}",
        };
    }

    /// <summary>
    /// Keeps the diff on a file that still exists in its list. When it left
    /// the list (staged, discarded, committed), the old app moved on to the
    /// first remaining file of that list.
    /// </summary>
    private void SyncCurrentFile()
    {
        var diff = _tab.Diff;
        if (diff.Path is not { } path) return;
        var list = diff.Area == DiffArea.Staged ? Staged : Unstaged;
        var row = list.Find(path);
        if (row is null)
        {
            var next = list.Rows.FirstOrDefault();
            if (next is null) diff.Clear();
            else ShowDiff(next);
        }
        MarkCurrent();
    }

    private void MarkCurrent()
    {
        var diff = _tab.Diff;
        foreach (var list in new[] { Unstaged, Staged })
        {
            foreach (var r in list.All) r.IsCurrent = diff.Path is { } p && list.Area == diff.Area && r.Path == p;
        }
    }

    internal void ShowDiff(FileRow row)
    {
        _tab.Diff.Show(row.Path, row.Area, row.DisplayPath);
        MarkCurrent();
    }

    internal void ClearSelection(FileListViewModel except)
    {
        if (except != Unstaged) Unstaged.ClearSelection();
        if (except != Staged) Staged.ClearSelection();
    }

    internal async void ReloadStats()
    {
        if (_tab.Snapshot is not { } snapshot) return;
        var version = ++_statsVersion;
        var untracked = snapshot.Status.Entries.Where(e => e.Kind == EntryKind.Untracked).Select(e => e.Path).ToList();
        if (untracked.Count > MaxUntrackedStats) untracked = [];
        var unstaged = _tab.ReadAsync("Read diff stats", repo => repo.DiffStatsAsync(DiffArea.Unstaged, untracked));
        var staged = _tab.ReadAsync("Read diff stats", repo => repo.DiffStatsAsync(DiffArea.Staged));
        var (u, s) = (await unstaged, await staged);
        if (version != _statsVersion) return; // A newer refresh is on its way.
        if (u is not null) Unstaged.SetStats(u);
        if (s is not null) Staged.SetStats(s);
    }

    // ── File actions ──────────────────────────────────────────────────

    /// <summary>The arrow (or ✕ with Shift) on a row.</summary>
    internal async Task RowActionAsync(FileRow row)
    {
        if (ShiftHeld)
        {
            await DiscardAsync([row], row.Area, $"Discard changes to \"{DisplayText.Name(row.Path)}\"? This cannot be undone.");
            return;
        }
        if (row.Area == DiffArea.Unstaged && !await ConfirmStagingConflictsAsync([row])) return;
        MoveCurrentAwayFrom([row]);
        var name = DisplayText.Name(row.Path);
        if (row.Area == DiffArea.Unstaged) await _tab.RunAsync($"Stage {name}", (repo, ct) => repo.StageAsync([row.Path], ct), SnapshotParts.Status);
        else await _tab.RunAsync($"Unstage {name}", (repo, ct) => repo.UnstageAsync([row.Path], ct), SnapshotParts.Status);
    }

    /// <summary>The list header's button: all files, or the multi-selection when more than one row is selected.</summary>
    internal async Task BulkActionAsync(FileListViewModel list)
    {
        var selected = list.Selected.ToList();
        var rows = selected.Count > 1 ? selected : list.All.ToList();
        if (rows.Count == 0) return;
        var what = list.IsStaged ? "staged" : "unstaged";
        if (ShiftHeld)
        {
            var message = selected.Count > 1
                ? $"Discard {rows.Count} selected {what} change{(rows.Count == 1 ? "" : "s")}? This cannot be undone."
                : $"Discard all {rows.Count} {what} change{(rows.Count == 1 ? "" : "s")}? This cannot be undone.";
            await DiscardAsync(rows, list.Area, message);
            return;
        }
        if (!list.IsStaged && !await ConfirmStagingConflictsAsync(rows)) return;
        MoveCurrentAwayFrom(rows);
        list.ClearSelection();
        var paths = rows.Select(r => r.Path).ToList();
        OperationLabel label = $"{(list.IsStaged ? "Unstage" : "Stage"):public} {paths.Count} file{(paths.Count == 1 ? "" : "s"):public}";
        if (list.IsStaged) await _tab.RunAsync(label, (repo, ct) => repo.UnstageAsync(paths, ct), SnapshotParts.Status);
        else await _tab.RunAsync(label, (repo, ct) => repo.StageAsync(paths, ct), SnapshotParts.Status);
    }

    /// <summary>
    /// Staging a conflicted file marks it resolved, markers and all, and the next commit takes it
    /// as it is. Asks first when a file to stage still has conflict markers.
    /// </summary>
    private async Task<bool> ConfirmStagingConflictsAsync(IReadOnlyList<FileRow> rows)
    {
        var conflicted = rows.Where(r => r.Change.Status == FileStatus.Conflicted).Select(r => r.Path).ToHashSet();
        if (conflicted.Count == 0) return true;
        var counts = await _tab.ReadAsync("Read conflict markers", repo => repo.ConflictCountsAsync());
        var marked = counts?.Where(c => c.ConflictCount > 0 && conflicted.Contains(c.Path)).Select(c => DisplayText.Name(c.Path)).ToList() ?? [];
        if (marked.Count == 0) return true;
        var what = marked.Count == 1 ? $"\"{marked[0]}\" still has" : $"{marked.Count} files still have";
        return await _tab.Shell.ConfirmAsync(
            $"{what} conflict markers. Staging marks the conflict resolved with the markers left in the file. Stage anyway?",
            "Stage anyway");
    }

    private async Task DiscardAsync(IReadOnlyList<FileRow> rows, DiffArea area, string message)
    {
        if (!await _tab.Shell.ConfirmAsync(message, "Discard")) return;
        var paths = rows.Select(r => r.Path).ToList();
        if (_tab.Diff.Path is { } current && _tab.Diff.Area == area && paths.Contains(current)) _tab.Diff.Clear();
        Unstaged.ClearSelection();
        Staged.ClearSelection();
        // Not a conditional expression: with two interpolated strings it has the natural type string, which drops the subjects.
        OperationLabel label;
        if (paths.Count == 1) label = $"Discard {DisplayText.Name(paths[0])}";
        else label = $"Discard {paths.Count} files";
        if (area == DiffArea.Unstaged) await _tab.RunAsync(label, (repo, ct) => repo.DiscardUnstagedAsync(paths, ct), SnapshotParts.Status);
        else await _tab.RunAsync(label, (repo, ct) => repo.DiscardStagedAsync(paths, ct), SnapshotParts.Status);
    }

    /// <summary>
    /// When the shown file is about to leave its list, show its neighbour
    /// instead (previous, else next), as the old app did for single-file
    /// actions; bulk actions clear the diff.
    /// </summary>
    private void MoveCurrentAwayFrom(IReadOnlyList<FileRow> rows)
    {
        var diff = _tab.Diff;
        if (diff.Path is not { } current || rows.Count == 0 || rows[0].Area != diff.Area || !rows.Any(r => r.Path == current)) return;
        var list = diff.Area == DiffArea.Staged ? Staged : Unstaged;
        if (rows.Count > 1)
        {
            diff.Clear();
            MarkCurrent();
            return;
        }
        var index = list.Rows.IndexOf(rows[0]);
        var neighbour = index > 0 ? list.Rows[index - 1] : index + 1 < list.Rows.Count ? list.Rows[index + 1] : null;
        if (neighbour is null) diff.Clear();
        else ShowDiff(neighbour);
        MarkCurrent();
    }

    // ── Commit ────────────────────────────────────────────────────────

    [RelayCommand]
    private void EnableEmptyCommit() => EmptyCommitMode = true;

    [RelayCommand(CanExecute = nameof(CanCommit))]
    private async Task Commit()
    {
        var summary = EffectiveSummary;
        var description = Description.Trim();
        var allowEmpty = EmptyCommitMode;
        Committing = true;
        try
        {
            var oid = await _tab.RunAsync("Commit", async (repo, ct) => (object)await repo.CommitAsync(summary, description, allowEmpty, ct));
            if (oid is not Oid commit) return;
            Summary = "";
            Description = "";
            EmptyCommitMode = false;
            _tab.Diff.Clear();
            MarkCurrent();
            _tab.Shell.ShowInfo($"Committed {commit.ToShortHex()} “{summary}” to {_tab.BranchText}", "Undo", async () =>
            {
                // Undo moves the branch back one commit: only right while this commit is still the tip.
                if (_tab.Snapshot?.Head is { BrowsingHistory: false, Commit: { } head } && head == commit) await UndoLastCommitAsync();
                else _tab.Shell.ShowError($"Cannot undo {commit.ToShortHex()}: it is no longer the latest commit on the branch.");
            });
        }
        finally
        {
            Committing = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanStash))]
    private async Task StashStaged()
    {
        var message = EffectiveSummary;
        Committing = true;
        try
        {
            if (!await _tab.RunAsync("Stash staged changes", (repo, ct) => repo.StashStagedAsync(message, ct))) return;
            Summary = "";
            Description = "";
            _tab.Diff.Clear();
            MarkCurrent();
        }
        finally
        {
            Committing = false;
        }
    }

    /// <summary>Moves the branch back one commit, keeping its changes staged and its message in the form.</summary>
    public async Task UndoLastCommitAsync()
    {
        var restored = await _tab.RunAsync("Undo last commit", (repo, ct) => repo.UndoLastCommitAsync(ct), blocking: true);
        if (restored is null) return;
        Summary = restored.Summary;
        Description = restored.Description;
        _tab.LeftTab = LeftPanelTab.Staging;
    }
}
