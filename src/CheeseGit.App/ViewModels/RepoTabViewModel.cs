using Avalonia.Threading;
using CheeseGit.Core.Git;
using CheeseGit.Core.Repository;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CheeseGit.App.ViewModels;

public enum LeftPanelTab
{
    Staging,
    History,
    Stash,
}

/// <summary>
/// One open repository. Owns its <see cref="RepositorySession"/> and projects
/// the session's snapshots onto the UI thread; it never keeps a second copy of
/// the state to patch (docs/architecture.md, State and refresh), and every mutation goes through
/// <see cref="RunAsync"/>, which queues it on the session.
/// </summary>
public sealed partial class RepoTabViewModel : ObservableObject, IDisposable
{
    private readonly MainViewModel _shell;
    private bool _disposed;

    public RepoTabViewModel(string path, MainViewModel shell)
    {
        Path = path;
        _shell = shell;
        Name = NameOf(path);
        Diff = new DiffViewModel(this, shell.Settings.DiffViewMode);
        Staging = new StagingViewModel(this);
        History = new HistoryViewModel(this, shell.Settings.DiffViewMode);
        BranchList = new BranchListViewModel(this);
        Remote = new RemoteViewModel(this);
        Stash = new StashViewModel(this, shell.Settings.DiffViewMode);
        History.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HistoryViewModel.Branches)) BranchList.OnGraphBranchesChanged();
        };
    }

    /// <summary>The working tree's root; a folder inside it becomes the root once the repository is open.</summary>
    [ObservableProperty]
    public partial string Path { get; private set; }

    [ObservableProperty]
    public partial string Name { get; private set; }

    private static string NameOf(string path) =>
        System.IO.Path.GetFileName(path.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));

    public IAppShell Shell => _shell;

    /// <summary>The window's view model, for settings and the merge-tool registry.</summary>
    internal MainViewModel MainShell => _shell;

    /// <summary>Records that this repository was offered a commit-graph; false if it already was.</summary>
    internal bool MarkCommitGraphOffered()
    {
        var offered = _shell.Settings.CommitGraphOffered;
        if (offered.Contains(Path)) return false;
        offered.Add(Path);
        _shell.Store.Save();
        return true;
    }

    public StagingViewModel Staging { get; }

    public DiffViewModel Diff { get; }

    public HistoryViewModel History { get; }

    /// <summary>The branch dropdown.</summary>
    public BranchListViewModel BranchList { get; }

    /// <summary>The remote button and the chosen remote.</summary>
    public RemoteViewModel Remote { get; }

    /// <summary>The diff the toolbar and Ctrl+F act on: the staging diff or the history's.</summary>
    public DiffViewModel ActiveDiff => IsHistoryTab ? History.Diff : IsStashTab ? Stash.Diff : Diff;

    /// <summary>The Stash tab: entries, and the selected one's files and diffs.</summary>
    public StashViewModel Stash { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial RepositorySession? Session { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoaded), nameof(BranchText), nameof(BrowsingHistory), nameof(HeadDetail),
        nameof(OperationBanner), nameof(HasOperation), nameof(CanResolveOperation), nameof(IsRebasing), nameof(OperationName), nameof(StashCount), nameof(HasStashes), nameof(StashTabLabel))]
    public partial RepoSnapshot? Snapshot { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpening), nameof(StatusText))]
    public partial string? OpenError { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStagingTab), nameof(IsHistoryTab), nameof(IsStashTab), nameof(ActiveDiff))]
    public partial LeftPanelTab LeftTab { get; set; } = LeftPanelTab.Staging;

    partial void OnLeftTabChanged(LeftPanelTab value)
    {
        if (value == LeftPanelTab.History) this.History.EnsureLoaded();
    }

    /// <summary>Label of the mutation that is running, for the status bar.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string? CurrentOperation { get; private set; }

    public string StatusText =>
        CurrentOperation is { } op ? op + "…"
        : OpenError is not null ? "Could not open the repository"
        : Session is not { } session ? "Opening…"
        : $"Ready · {(session.IsWatching ? "watching for changes" : "polling for changes")} · git {session.Repository.Version}";

    /// <summary>
    /// The operation that rewrites the working tree and refs (a switch, a merge, …) while it runs and until the
    /// views have caught up with it. On a large repository that takes seconds, and clicks meanwhile hit a stale
    /// graph and branch list, so the view takes no input until it is null again.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBlocked), nameof(BlockingText))]
    public partial string? BlockingOperation { get; private set; }

    public bool IsBlocked => BlockingOperation is not null;

    public string BlockingText => BlockingOperation is { } op ? op + "…" : "";

    /// <summary>
    /// Whether the dimming and the spinner show. Input is refused at once, but they wait
    /// <see cref="BlockingOverlayDelay"/>, so a switch in a small repository does not flash.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowBlockingOverlay { get; private set; }

    internal static TimeSpan BlockingOverlayDelay { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Snapshot mode: the overlay as a long switch shows it.</summary>
    internal void ShowSampleBlocking()
    {
        BlockingOperation = "Switch to feature/large-refactor";
        ShowBlockingOverlay = true;
    }

    private int _blockers;
    private DispatcherTimer? _blockingTimer;

    [ObservableProperty]
    public partial bool IsActive { get; set; }

    /// <summary>Shift turns stage and unstage actions into discard actions (old app behaviour).</summary>
    [ObservableProperty]
    public partial bool ShiftHeld { get; set; }

    [ObservableProperty]
    public partial bool BranchNameCopied { get; private set; }

    public bool IsLoaded => Snapshot is not null;

    public bool IsOpening => Snapshot is null && OpenError is null;

    public bool IsStagingTab => LeftTab == LeftPanelTab.Staging;

    public bool IsHistoryTab => LeftTab == LeftPanelTab.History;

    public bool IsStashTab => LeftTab == LeftPanelTab.Stash;

    public bool BrowsingHistory => Snapshot?.Head.BrowsingHistory ?? false;

    public bool IsUnborn => Snapshot?.Head.IsUnborn ?? false;

    /// <summary>The branch name, or what HEAD is when there is no branch.</summary>
    public string BranchText => Snapshot?.Head switch
    {
        null => "…",
        // A rebase detaches HEAD; the branch being rebased is what the user is on.
        _ when Snapshot.Operation is { Kind: OperationKind.Rebase, Incoming.Length: > 0 } rebase => rebase.Incoming,
        { Branch: { } branch } => branch,
        { Commit: { } commit } => commit.ToShortHex(),
        _ => "HEAD",
    };

    public string? HeadDetail => Snapshot?.Head switch
    {
        _ when IsRebasing => "(rebasing)",
        { BrowsingHistory: true } => "(history)",
        { IsUnborn: true } => "(no commits yet)",
        _ => null,
    };


    public int StashCount => Snapshot?.Stashes.Count ?? 0;

    public bool HasStashes => StashCount > 0;

    public string StashTabLabel => $"Stash ({StashCount})";

    /// <summary>A paused merge, revert, cherry-pick, rebase or switch (old app's merge-in-progress banner).</summary>
    public string? OperationBanner => Snapshot?.Operation switch
    {
        null or { Kind: OperationKind.None } => null,
        { Kind: OperationKind.Switch } op => $"Switch from {op.Incoming} in progress: "
            + (op.ConflictCount > 0 ? $"your changes conflict with this branch in {op.ConflictCount} {(op.ConflictCount == 1 ? "file" : "files")}" : "no conflicts left"),
        // Ends by itself once no conflicts are left (GitRepository.PausedStashAsync).
        { Kind: OperationKind.StashApply } op => $"Stash \"{StashViewModel.FormatMessage(op.Incoming).Title}\" applied with {op.ConflictCount} conflicted {(op.ConflictCount == 1 ? "file" : "files")}",
        var op => $"{NameOf(op.Kind)} in progress" + (op.Incoming.Length > 0 ? $" ({op.Incoming})" : "")
            + (op.ConflictCount > 0 ? $": {op.ConflictCount} conflicted {(op.ConflictCount == 1 ? "file" : "files")}"
                : op.Kind == OperationKind.Rebase ? "" : ": no conflicts left"),
    };

    public bool HasOperation => OperationBanner is not null;

    /// <summary>The conflict dialog handles merges, reverts, cherry-picks, switches and stash applies; a rebase only gets the banner.</summary>
    public bool CanResolveOperation => Snapshot?.Operation.Kind is OperationKind.Merge or OperationKind.Revert or OperationKind.CherryPick or OperationKind.Switch or OperationKind.StashApply;

    /// <summary>A paused rebase (a pull with pull.rebase, or one started in a terminal): the banner continues or aborts it.</summary>
    public bool IsRebasing => Snapshot?.Operation.Kind == OperationKind.Rebase;

    [RelayCommand]
    private async Task ContinueRebase()
    {
        if (Snapshot?.Operation is not { Kind: OperationKind.Rebase } op) return;
        if (op.ConflictCount > 0)
        {
            _shell.ShowError($"{op.ConflictCount} conflicted {(op.ConflictCount == 1 ? "file needs" : "files need")} resolving first: edit {(op.ConflictCount == 1 ? "it" : "them")} and stage the result, then continue.");
            return;
        }
        await RunAsync("Continue rebase", (repo, ct) => repo.RebaseContinueAsync(ct), blocking: true);
    }

    [RelayCommand]
    private async Task AbortRebase()
    {
        if (!IsRebasing) return;
        var branch = Snapshot?.Operation.Incoming is { Length: > 0 } b ? b : "the branch";
        if (!await _shell.ConfirmAsync($"Abort the rebase? {branch} goes back to where it was before the rebase started.", "Abort rebase")) return;
        await RunAsync("Abort rebase", (repo, ct) => repo.RebaseAbortAsync(ct), blocking: true);
    }

    /// <summary>"Merge", "Revert", "Cherry-pick", "Rebase" or "Switch" for the paused operation; empty when there is none.</summary>
    public string OperationName => Snapshot?.Operation is { Kind: not OperationKind.None } op ? NameOf(op.Kind) : "";

    private static string NameOf(OperationKind kind) => kind switch
    {
        OperationKind.CherryPick => "Cherry-pick",
        OperationKind.StashApply => "Stash apply",
        _ => kind.ToString(),
    };

    private ConflictDialogViewModel? _conflicts;

    /// <summary>Opens the conflict dialog for the paused operation (the banner's button, or after a merge or revert stops).</summary>
    [RelayCommand]
    public async Task ResolveConflicts()
    {
        if (_conflicts is not null || Snapshot?.Operation is not { } op || !CanResolveOperation) return;
        var dialog = _conflicts = new ConflictDialogViewModel(this, op);
        try
        {
            var shown = _shell.ShowDialogAsync(dialog);
            await dialog.LoadAsync();
            await shown;
        }
        finally
        {
            _conflicts = null;
        }
    }

    /// <summary>Merges <paramref name="branch"/> into the current branch; conflicts open the conflict dialog.</summary>
    public async Task MergeAsync(string branch)
    {
        var result = await RunAsync($"Merge {branch}", (repo, ct) => repo.MergeAsync(branch, ct), blocking: true);
        switch (result)
        {
            case MergeResult.Success { CommitsMerged: var n }:
                _shell.ShowInfo($"Merged {n} {(n == 1 ? "commit" : "commits")} from {branch}");
                break;
            case MergeResult.AlreadyUpToDate:
                _shell.ShowInfo($"Already up to date: nothing to merge from {branch}");
                break;
            case MergeResult.Conflict:
                await OpenConflictsAfterAsync();
                break;
        }
    }

    /// <summary>Reverts a commit on the current branch; conflicts open the conflict dialog.</summary>
    public async Task RevertAsync(Oid commit)
    {
        var result = await RunAsync($"Revert {commit.ToShortHex()}", (repo, ct) => repo.RevertAsync(commit, ct), blocking: true);
        if (result is RevertResult.Conflict) await OpenConflictsAfterAsync();
    }

    /// <summary>
    /// Asks for the target branch, switches to it (or creates it at HEAD) and picks
    /// <paramref name="commits"/> (oldest first); conflicts open the conflict dialog. True once the
    /// picks ran (paused on conflicts included), so the history drops its selection.
    /// </summary>
    public async Task<bool> CherryPickAsync(IReadOnlyList<Oid> commits)
    {
        var picker = new CherryPickDialogViewModel(commits);
        var shown = MainShell.ShowDialogAsync(picker);
        await picker.LoadAsync(this);
        if (!await shown || picker.Choice is not { } choice) return false;
        var count = commits.Count == 1 ? "1 commit" : $"{commits.Count} commits";
        var result = await RunAsync($"Cherry-pick {count} to {choice.Branch}", (repo, ct) => repo.CherryPickAsync(commits, choice.Branch, choice.Create, ct), blocking: true);
        switch (result)
        {
            case CherryPickResult.Success { Picked: var picked }:
                var skipped = commits.Count - picked;
                MainShell.ShowInfo($"Cherry-picked {count} to {choice.Branch}" + (skipped > 0 ? $" ({skipped} already there)" : ""));
                return true;
            case CherryPickResult.Conflict:
                await OpenConflictsAfterAsync();
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// The session refreshed before the mutation returned, but its snapshot event is still on its
    /// way to this thread: take the snapshot now so the dialog sees the paused operation.
    /// </summary>
    internal async Task OpenConflictsAfterAsync()
    {
        if (Session is not { } session) return;
        Apply(session.Snapshot);
        await ResolveConflicts();
    }

    public async Task OpenAsync()
    {
        try
        {
            var session = await Task.Run(async () =>
            {
                using var scope = GitRunner.BeginOperation("Open repository", background: true);
                try
                {
                    return await RepositorySession.OpenAsync(Path, git: _shell.Git);
                }
                catch (Exception e)
                {
                    scope.Fail(e);
                    throw;
                }
            });
            if (_disposed)
            {
                session.Dispose();
                return;
            }
            Session = session;
            // Opened from a folder inside the working tree: the tab is the repository, named after its root.
            if (session.Repository.Root.TrimEnd(System.IO.Path.DirectorySeparatorChar) is var root && root != Path.TrimEnd(System.IO.Path.DirectorySeparatorChar))
            {
                Path = root;
                Name = NameOf(root);
            }
            // Events arrive on background threads in publication order, and
            // posts keep that order.
            session.SnapshotChanged += change => Dispatcher.UIThread.Post(() => Apply(change.Snapshot));
            session.Refreshed += parts => Dispatcher.UIThread.Post(() => OnRefreshed(parts));
            session.CurrentOperationChanged += label => Dispatcher.UIThread.Post(() => CurrentOperation = label);
            session.RefreshFailed += (parts, e) => Dispatcher.UIThread.Post(() => OnRefreshFailed(parts, e));
            Apply(session.Snapshot);
            OnRefreshed(SnapshotParts.All);
            await CheckLfsAsync();
        }
        catch (Exception e) when (e is GitException or IOException or UnauthorizedAccessException)
        {
            OpenError = e is GitNotFoundException ? "Git was not found. Install git 2.34 or newer and make sure it is on PATH." : e.Message;
        }
    }

    private void Apply(RepoSnapshot snapshot)
    {
        if (_disposed || (Snapshot is { } current && snapshot.Version < current.Version)) return;
        var previous = Snapshot;
        Snapshot = snapshot;
        Staging.Apply(snapshot, previous);
        var changed = previous is null ? SnapshotParts.All : snapshot.DifferencesFrom(previous);
        Remote.OnSnapshot(changed); // First: the history reads the chosen remote.
        History.OnSnapshot(changed);
        BranchList.OnSnapshot(changed);
        Stash.OnSnapshot(changed);
        if (!HasStashes && LeftTab == LeftPanelTab.Stash) LeftTab = LeftPanelTab.Staging;
        // Finished or aborted elsewhere (a terminal): the dialog has nothing left to do.
        if (_conflicts is { Busy: false } dialog && !CanResolveOperation) dialog.Cancel();
    }

    // ── Failed refreshes ──────────────────────────────────────────────

    /// <summary>The parts whose last refresh failed: what the tab shows of them is old.</summary>
    private SnapshotParts _failedParts;

    private string _refreshError = "";

    private AlertViewModel? _refreshAlert;

    /// <summary>The user closed the alert (or the LFS banner) about the current failure: quiet until a refresh works again.</summary>
    private bool _refreshAlertDismissed;

    private void OnRefreshFailed(SnapshotParts parts, Exception e)
    {
        if (_disposed) return;
        var isNew = _failedParts == SnapshotParts.None;
        _failedParts |= parts;
        _refreshError = $"{Name}: {e.Message}";
        UpdateRefreshAlert();
        // git-lfs may have been removed since the tab opened; the banner then explains the failure.
        if (isNew && LfsSetup is LfsSetup.Ready) _ = CheckLfsAsync();
    }

    private void OnRefreshRecovered(SnapshotParts parts)
    {
        if (_failedParts == SnapshotParts.None) return;
        _failedParts &= ~parts;
        // The rest failed along with these and nothing else would re-read it.
        if (_failedParts != SnapshotParts.None) Session?.Invalidate(_failedParts);
        else _refreshAlertDismissed = false;
        UpdateRefreshAlert();
    }

    /// <summary>
    /// One alert per tab, however often the refresh fails and whatever git says each time: a missing
    /// git-lfs failed 619 refreshes in four hours, and its message names whichever file came first,
    /// so telling failures apart by message stacked up alerts and brought dismissed ones back.
    /// </summary>
    private void UpdateRefreshAlert()
    {
        LfsBlocksStatus = LfsNotInstalled && (_failedParts & SnapshotParts.Status) != 0;
        var show = !_disposed && _failedParts != SnapshotParts.None && !LfsBlocksStatus && !_refreshAlertDismissed;
        if (!show)
        {
            if (_refreshAlert is not null) _shell.Alerts.Remove(_refreshAlert);
            _refreshAlert = null;
        }
        else if (_refreshAlert is not null && _shell.Alerts.Contains(_refreshAlert))
        {
            _refreshAlert.Message = _refreshError;
        }
        else
        {
            _refreshAlert = new AlertViewModel(_shell, _refreshError, isError: true, null, null) { OnDismissed = () => _refreshAlertDismissed = true };
            _shell.Alerts.Add(_refreshAlert);
        }
    }

    private void OnRefreshed(SnapshotParts parts)
    {
        if (_disposed) return;
        OnRefreshRecovered(parts);
        if ((parts & SnapshotParts.Status) != 0)
        {
            Staging.ReloadStats();
            Diff.Reload();
            // Editing a conflicted file does not change its status line, so the dialog re-reads its markers on every refresh.
            if (_conflicts is { } dialog) _ = dialog.RefreshAsync();
        }
    }

    /// <summary>Re-reads the status (window focus: changes made while away when watching is off).</summary>
    public void RefreshOnFocus()
    {
        Session?.Invalidate(SnapshotParts.Status);
        // Git LFS may have been installed or set up in a terminal meanwhile.
        if (HasLfsBanner || LfsBlocksStatus) _ = CheckLfsAsync();
    }

    // ── Git LFS ───────────────────────────────────────────────────────

    /// <summary>Whether the repository uses LFS and git-lfs is ready for it; read when the tab opens.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LfsBanner), nameof(HasLfsBanner), nameof(LfsNotInstalled), nameof(LfsCanGet), nameof(LfsCanSetUp))]
    public partial LfsSetup LfsSetup { get; internal set; } = LfsSetup.NotUsed;

    /// <summary>"Not now" on the banner: hidden until the tab is opened again.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LfsBanner), nameof(HasLfsBanner))]
    public partial bool LfsBannerDismissed { get; private set; }

    /// <summary>git-lfs runs, so files can be tracked with it (the diff panel's offer).</summary>
    internal bool LfsInstalled { get; private set; }

    internal bool CanTrackWithLfs => LfsInstalled && LfsSetup is LfsSetup.Ready or LfsSetup.NotUsed;

    /// <summary>
    /// The status cannot be read while git-lfs is missing: git runs the LFS filter on changed files, and
    /// <c>filter.lfs.required</c> (which <c>git lfs install</c> sets) makes its failure fatal. The
    /// banner says so instead of an alert with git's message, even after "Not now" on its milder text.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LfsBanner), nameof(HasLfsBanner))]
    public partial bool LfsBlocksStatus { get; private set; }

    /// <summary>
    /// The Flatpak brings its own git-lfs and cannot run the system's, so getting it from the website
    /// does not help there.
    /// </summary>
    internal static bool InFlatpak { get; set; } = File.Exists("/.flatpak-info");

    public bool LfsCanGet => LfsNotInstalled && !InFlatpak;

    public string? LfsBanner => (LfsBlocksStatus ? _refreshAlertDismissed : LfsBannerDismissed) ? null : LfsSetup switch
    {
        LfsSetup.NotInstalled when InFlatpak => (LfsBlocksStatus ? "The list of changes is out of date. " : "") +
            "This repository uses Git LFS, which is missing from this Flatpak. A git-lfs installed on the system cannot be used from inside it; update or reinstall CheeseGit.",
        LfsSetup.NotInstalled when LfsBlocksStatus => "The list of changes is out of date: this repository uses Git LFS, which is not installed, and git could not read the changed files.",
        LfsSetup.NotInstalled => "This repository uses Git LFS, which is not installed. Images and other large files show as small pointer files, and new ones would be committed without LFS.",
        LfsSetup.NotConfigured => "Git LFS is not set up for this repository. Checkouts leave pointer files in place of large files, and pushes can leave the large files behind.",
        _ => null,
    };

    public bool HasLfsBanner => LfsBanner is not null;

    public bool LfsNotInstalled => LfsSetup == LfsSetup.NotInstalled;

    public bool LfsCanSetUp => LfsSetup == LfsSetup.NotConfigured;

    internal long LfsAutoDownloadBytes => (long)Math.Max(0, _shell.Settings.LfsAutoDownloadMegabytes) << 20;

    /// <summary>
    /// Downloads that failed, by object id, with git-lfs's message. The diff reloads on every refresh;
    /// without this an unreachable server would be asked again each time. Download retries.
    /// </summary>
    private readonly Dictionary<string, string> _lfsFailures = new(StringComparer.Ordinal);

    internal string? LfsDownloadFailure(string oid) => _lfsFailures.GetValueOrDefault(oid);

    internal void ForgetLfsDownloadFailure(string oid) => _lfsFailures.Remove(oid);

    /// <summary>Downloads an LFS object; null (and the failure remembered) when it cannot be.</summary>
    internal async Task<FileContent?> DownloadLfsAsync(LfsPointer pointer, long maxBytes, bool background)
    {
        if (Session is not { } session) return null;
        var started = DateTimeOffset.Now;
        try
        {
            return await Task.Run(async () =>
            {
                using var scope = GitRunner.BeginOperation($"Download {ImageDiff.FormatSize(pointer.Size):public} from Git LFS", background);
                try
                {
                    return await session.Repository.DownloadLfsObjectAsync(pointer, maxBytes);
                }
                catch (Exception e)
                {
                    scope.Fail(e);
                    throw;
                }
            });
        }
        catch (Exception e) when (e is GitException or IOException or UnauthorizedAccessException)
        {
            _shell.ForgetAnswersUsedSince(started);
            _lfsFailures[pointer.Oid] = e is GitCommandException { Result.StderrText: { Length: > 0 } stderr } ? stderr.Split('\n')[0] : e.Message;
            return null;
        }
        catch (ObjectDisposedException)
        {
            return null; // The tab was closed.
        }
    }

    /// <summary>Reads <see cref="LfsSetup"/> (on open, after setting up, and on focus while the banner shows).</summary>
    public async Task CheckLfsAsync()
    {
        if (Session is not { } session) return;
        try
        {
            var (setup, installed) = await Task.Run(async () =>
            {
                using var _ = GitRunner.BeginOperation("Check Git LFS", background: true);
                var setup = await session.Repository.LfsSetupAsync();
                return (setup, setup is not LfsSetup.NotInstalled && await session.Repository.LfsInstalledAsync());
            });
            if (_disposed) return;
            LfsInstalled = installed;
            var wasMissing = LfsNotInstalled;
            LfsSetup = setup;
            if (_failedParts == SnapshotParts.None) return;
            // Installed meanwhile: read again what failed without it, and let the result decide about the alert.
            if (wasMissing && !LfsNotInstalled) session.Invalidate(_failedParts);
            else UpdateRefreshAlert();
        }
        catch (Exception e) when (e is GitException or IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // Leave the last answer: a failed check says nothing about LFS.
        }
    }

    [RelayCommand]
    private async Task SetUpLfs()
    {
        if (await RunAsync("Set up Git LFS", (repo, ct) => repo.SetUpLfsAsync(ct)))
        {
            await CheckLfsAsync();
            if (LfsSetup == LfsSetup.Ready) _shell.ShowInfo("Git LFS is set up: large files are checked out, and pushes upload them.");
        }
    }

    [RelayCommand]
    private Task CheckLfsAgain() => CheckLfsAsync();

    [RelayCommand]
    private Task GetLfs() => _shell.OpenUrlAsync("https://git-lfs.com");

    [RelayCommand]
    private void DismissLfsBanner()
    {
        if (LfsBlocksStatus) _refreshAlertDismissed = true;
        LfsBannerDismissed = true;
        // Already dismissed once with the milder text: the property above did not change.
        OnPropertyChanged(nameof(LfsBanner));
        OnPropertyChanged(nameof(HasLfsBanner));
    }

    /// <summary>
    /// Runs a mutation on the session's queue. Failures become an error
    /// banner; the session refreshes either way. Returns false on failure.
    /// </summary>
    public async Task<bool> RunAsync(OperationLabel label, Func<GitRepository, CancellationToken, Task> operation, SnapshotParts invalidates = SnapshotParts.All, bool blocking = false, CancellationToken ct = default)
    {
        if (Session is not { } session) return false;
        if (blocking) return await BlockWhileAsync(label, () => RunAsync(label, operation, invalidates, ct: ct));
        var started = DateTimeOffset.Now;
        try
        {
            await session.RunAsync(label, operation, invalidates, ct);
            return true;
        }
        catch (Exception e) when (e is GitException or IOException or UnauthorizedAccessException)
        {
            _shell.ForgetAnswersUsedSince(started);
            _shell.ShowError(e.Message);
            return false;
        }
    }

    public async Task<T?> RunAsync<T>(OperationLabel label, Func<GitRepository, CancellationToken, Task<T>> operation, SnapshotParts invalidates = SnapshotParts.All, bool blocking = false)
        where T : class
    {
        if (Session is not { } session) return null;
        if (blocking) return await BlockWhileAsync(label, () => RunAsync(label, operation, invalidates));
        var started = DateTimeOffset.Now;
        try
        {
            return await session.RunAsync(label, operation, invalidates);
        }
        catch (Exception e) when (e is GitException or IOException or UnauthorizedAccessException)
        {
            _shell.ForgetAnswersUsedSince(started);
            _shell.ShowError(e.Message);
            return null;
        }
    }

    /// <summary>
    /// Refuses input to the view while <paramref name="run"/> runs and until the views show its result: the
    /// session publishes the snapshot before the mutation returns, but the history lays out the new graph after
    /// that, and on a large repository that is the slow part.
    /// </summary>
    private async Task<T> BlockWhileAsync<T>(OperationLabel label, Func<Task<T>> run)
    {
        _blockers++;
        BlockingOperation = label.Text;
        if (_blockingTimer is null)
        {
            _blockingTimer = new DispatcherTimer { Interval = BlockingOverlayDelay };
            _blockingTimer.Tick += (_, _) =>
            {
                _blockingTimer!.Stop();
                ShowBlockingOverlay = IsBlocked;
            };
        }
        if (!ShowBlockingOverlay)
        {
            _blockingTimer.Interval = BlockingOverlayDelay;
            _blockingTimer.Start();
        }
        try
        {
            return await run();
        }
        finally
        {
            // The snapshot's Apply was posted before this continuation; let it run, then wait for the history it started.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await History.WhenIdleAsync();
            if (--_blockers == 0)
            {
                _blockingTimer.Stop();
                BlockingOperation = null;
                ShowBlockingOverlay = false;
            }
        }
    }

    /// <summary>
    /// Switches to <paramref name="target"/> with <paramref name="operation"/> (a plain switch, a
    /// new branch, a remote branch), handling local changes as the user chose (#52): brought along
    /// as git does, or left on the old branch. Changes left on the target come back.
    /// </summary>
    public async Task<bool> SwitchAsync(OperationLabel label, string target, Func<GitRepository, CancellationToken, Task> operation, bool askAboutChanges = true)
    {
        var leave = false;
        var from = Snapshot?.Head is { BrowsingHistory: false, Branch: { } branch } ? branch : null;
        var dirty = Snapshot?.Status.Entries.Any(e => e.Kind != EntryKind.Ignored) == true;
        if (askAboutChanges && dirty && from is not null && from != target)
        {
            var settings = _shell.Settings;
            var choice = settings.SwitchChanges;
            if (choice == Services.SwitchChanges.Ask)
            {
                var dialog = new SwitchChangesDialogViewModel(from, target);
                if (!await _shell.ShowDialogAsync(dialog) || dialog.Choice is not { } answer) return false;
                choice = answer;
                if (dialog.Remember)
                {
                    settings.SwitchChanges = answer;
                    _shell.Store.Save();
                }
            }
            leave = choice == Services.SwitchChanges.Leave;
        }

        var outcome = await RunAsync(label, (repo, ct) => repo.SwitchKeepingChangesAsync(leave, c => operation(repo, c), ct), blocking: true);
        if (outcome is null) return false;
        switch (outcome.Brought)
        {
            case BringOutcome.MergedUnstaged:
                _shell.ShowInfo($"Your changes were merged into {target}, but the staged ones did not apply as staged: they are all unstaged now.");
                break;
            case BringOutcome.Conflicts:
                // The switch is paused (the banner says so): resolve, or abort back to the branch left.
                await OpenConflictsAfterAsync();
                break;
            case BringOutcome.Kept:
                _shell.ShowError($"Some of your changes could not be brought to {target}. They are kept in the stash.");
                break;
        }
        if (outcome.RestoreFailed)
        {
            _shell.ShowError($"The changes left on {target} could not be put back. They are kept in the stash.");
        }
        else if (outcome.WaitingChanges)
        {
            _shell.ShowInfo($"Changes you left on {target} are kept in the stash: the working tree had other changes.");
        }
        return true;
    }

    /// <summary>A read outside the snapshot (diffs, stats), labelled as background work for the command log.</summary>
    public async Task<T?> ReadAsync<T>(OperationLabel label, Func<GitRepository, Task<T>> read)
        where T : class
    {
        if (Session is not { } session) return null;
        try
        {
            return await Task.Run(async () =>
            {
                using var _ = GitRunner.BeginOperation(label, background: true);
                return await read(session.Repository);
            });
        }
        catch (Exception e) when (e is GitException or IOException or UnauthorizedAccessException)
        {
            // The file changed or vanished under us; the next refresh catches up.
            return null;
        }
        catch (ObjectDisposedException)
        {
            return null; // The tab was closed.
        }
    }

    [RelayCommand]
    private void ShowTab(LeftPanelTab tab) => LeftTab = tab;

    [RelayCommand]
    private async Task CopyBranchName()
    {
        if (Snapshot?.Head.Branch is not { } branch) return;
        await _shell.SetClipboardTextAsync(branch);
        BranchNameCopied = true;
        DispatcherTimer.RunOnce(() => BranchNameCopied = false, TimeSpan.FromSeconds(1.5));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UpdateRefreshAlert(); // Its alert would outlive the tab.
        History.Dispose();
        // Dispose waits for a running mutation; do it off the UI thread.
        var session = Session;
        if (session is not null) Task.Run(session.Dispose);
    }
}
