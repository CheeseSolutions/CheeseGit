using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using CheeseGit.Core.Git;
using CheeseGit.Core.Repository;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CheeseGit.App.ViewModels;

public enum RemoteAction
{
    Add,
    Publish,
    Push,
    Pull,
    Fetch,
}

/// <summary>A remote in the remote picker.</summary>
public sealed partial class RemoteRow(RemoteViewModel owner, RemoteInfo info, bool isActive) : ObservableObject
{
    public string Name => info.Name;

    public string Url => info.Url;

    public bool IsActive { get; } = isActive;

    /// <summary>The trash button was pressed once; it now asks to confirm in place (old app).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NotConfirming))]
    public partial bool ConfirmingRemove { get; set; }

    public bool NotConfirming => !ConfirmingRemove;

    [RelayCommand]
    private void Select() => owner.Select(Name);

    [RelayCommand]
    private void AskRemove()
    {
        foreach (var row in owner.Rows) row.ConfirmingRemove = false;
        ConfirmingRemove = true;
    }

    [RelayCommand]
    private void CancelRemove() => ConfirmingRemove = false;

    [RelayCommand]
    private Task Remove() => owner.RemoveAsync(Name);
}

/// <summary>
/// The remote button in the branch bar (old app's RemoteButton): one action that fits the current
/// branch's state against the chosen remote (publish, pull, push, else fetch), and a picker that
/// chooses the remote, removes remotes and adds new ones. The chosen remote also decides which
/// commits the history marks as local-only.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "Each operation disposes its CancellationTokenSource (using var cts); the field only lets Cancel reach the running one.")]
public sealed partial class RemoteViewModel(RepoTabViewModel tab) : ObservableObject
{
    private CancellationTokenSource? _running;
    private int _statusVersion;

    public RepoTabViewModel Tab { get; } = tab;

    /// <summary>The chosen remote's name, or null without remotes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(ToolTip))]
    public partial string? Active { get; private set; }

    /// <summary>The current branch against <see cref="Active"/>: null when it has no branch of that name there.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Action), nameof(Label), nameof(ToolTip), nameof(IsPublish), nameof(IsPush), nameof(IsPull), nameof(IsFetch), nameof(IsAdd))]
    public partial TrackingStatus? Tracking { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Action), nameof(Label), nameof(ToolTip), nameof(IsPublish), nameof(IsPush), nameof(IsPull), nameof(IsFetch), nameof(IsAdd))]
    public partial IReadOnlyList<RemoteRow> Rows { get; private set; } = [];

    /// <summary>A push, pull, fetch or publish is running; the button then cancels it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NotBusy), nameof(ToolTip), nameof(CanAct), nameof(Label), nameof(HasProgressValue))]
    public partial bool Busy { get; private set; }

    public bool NotBusy => !Busy;

    /// <summary>The running action's verb, for the label until git reports progress.</summary>
    private RemoteAction _runningAction;

    /// <summary>The latest progress meter of the running action; null until git prints one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(ToolTip), nameof(ProgressValue), nameof(HasProgressValue))]
    public partial GitProgress? Progress { get; private set; }

    /// <summary>The bar under the label: the current phase's percentage (phases restart it).</summary>
    public double ProgressValue => Progress?.Percent ?? 0;

    public bool HasProgressValue => Busy && Progress?.Percent is not null;

    public RemoteAction Action => Rows.Count == 0 ? RemoteAction.Add
        : Tracking is not { } t ? RemoteAction.Publish
        : t.Behind > 0 ? RemoteAction.Pull
        : t.Ahead > 0 ? RemoteAction.Push
        : RemoteAction.Fetch;

    public bool IsAdd => Action == RemoteAction.Add;

    public bool IsPublish => Action == RemoteAction.Publish;

    public bool IsPush => Action == RemoteAction.Push;

    public bool IsPull => Action == RemoteAction.Pull;

    public bool IsFetch => Action == RemoteAction.Fetch;

    public string Label => Busy ? BusyLabel : Action switch
    {
        RemoteAction.Add => "Add remote",
        RemoteAction.Publish => $"Publish to {Active}",
        RemoteAction.Push => $"Push {Tracking!.Ahead} to {Active}",
        RemoteAction.Pull => $"Pull {Tracking!.Behind} from {Active}",
        _ => $"Fetch {Active}",
    };

    private string BusyLabel => Progress switch
    {
        { Percent: { } percent } p => $"{p.Phase} {percent}%",
        { Done: { } done } p => $"{p.Phase} {done}",
        _ => _runningAction switch
        {
            RemoteAction.Publish => $"Publishing to {Active}…",
            RemoteAction.Push => $"Pushing to {Active}…",
            RemoteAction.Pull => $"Pulling from {Active}…",
            _ => $"Fetching {Active}…",
        },
    };

    /// <summary>Remote actions need a branch; adding a remote does not.</summary>
    public bool CanAct => Busy || IsAdd || !Tab.BrowsingHistory;

    public string ToolTip =>
        Busy ? (Progress is { } progress ? $"{progress.Line}\nClick to cancel" : "Click to cancel")
        : IsAdd ? "Add a remote"
        : Tab.BrowsingHistory ? "Sync disabled while viewing history"
        : Tracking is { } t ? $"{t.Ahead} ahead, {t.Behind} behind {t.Upstream}"
        : $"The branch is not on {Active} yet";

    internal void OnSnapshot(SnapshotParts changed)
    {
        if ((changed & SnapshotParts.Remotes) != 0) UpdateRemotes();
        if ((changed & (SnapshotParts.Status | SnapshotParts.Head | SnapshotParts.Refs | SnapshotParts.Remotes)) != 0) _ = UpdateTrackingAsync();
        if ((changed & SnapshotParts.Head) != 0)
        {
            OnPropertyChanged(nameof(CanAct));
            OnPropertyChanged(nameof(ToolTip));
        }
    }

    private void UpdateRemotes()
    {
        var remotes = Tab.Snapshot?.Remotes ?? [];
        var active = remotes.Any(r => r.Name == Active) ? Active : HistoryViewModel.PickRemote(remotes);
        Rows = [.. remotes.Select(r => new RemoteRow(this, r, r.Name == active))];
        Active = active;
    }

    /// <summary>
    /// Ahead/behind from the status when the upstream is on the chosen remote; otherwise against
    /// the branch of the same name there (old app), which needs a read.
    /// </summary>
    private async Task UpdateTrackingAsync()
    {
        var version = ++_statusVersion;
        var branch = Tab.Snapshot?.Status.Branch;
        if (Active is not { } remote || Tab.Snapshot?.Head.Branch is null)
        {
            Tracking = null;
            return;
        }
        if (branch is { Upstream: { } upstream, Ahead: { } ahead, Behind: { } behind } && upstream.StartsWith(remote + "/", StringComparison.Ordinal))
        {
            Tracking = new TrackingStatus(ahead, behind, upstream);
            return;
        }
        // Null both when the branch is not there and when the read failed: publishing then says why.
        var status = await Tab.ReadAsync<TrackingStatus>("Compare with remote", async repo => (await repo.RemoteBranchStatusAsync(remote))!);
        if (version == _statusVersion) Tracking = status;
    }

    internal void Select(string name)
    {
        Active = name;
        Rows = [.. Rows.Select(r => new RemoteRow(this, new RemoteInfo(r.Name, r.Url), r.Name == name))];
        _ = UpdateTrackingAsync();
        Tab.History.OnRemoteChanged();
        PickerCloseRequested?.Invoke();
    }

    /// <summary>Snapshot mode (<c>CHEESEGIT_SNAPSHOT_DIALOG=remote-progress</c>): a fetch halfway through receiving.</summary>
    internal void ShowSampleProgress()
    {
        _runningAction = RemoteAction.Fetch;
        Busy = true;
        Progress = GitProgress.Parse("Receiving objects:  45% (450/1000), 1.20 MiB | 600.00 KiB/s");
    }

    /// <summary>Raised when a picker action is done (select, add).</summary>
    public event Action? PickerCloseRequested;

    /// <summary>Concurrent, so the button stays enabled while it runs: the second click cancels.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task Run()
    {
        if (Busy)
        {
            _running?.Cancel();
            return;
        }
        if (IsAdd)
        {
            await AddRemote();
            return;
        }
        if (Active is not { } remote || !CanAct) return;
        await RunActionAsync(Action, remote);
    }

    private async Task RunActionAsync(RemoteAction action, string remote)
    {
        _runningAction = action;
        var pulledIntoConflicts = false;
        var missing = 0;
        using var cts = _running = new CancellationTokenSource();
        Progress = null;
        Busy = true;
        // Progress<T> posts to the UI thread. Lines that are not meters ("From …", ref updates)
        // would make the label flicker, so only meters show; the command log keeps the rest.
        var progress = new Progress<GitProgress>(p =>
        {
            if (_running == cts && p.Done is not null) Progress = p;
        });
        try
        {
            OperationLabel label = action switch
            {
                RemoteAction.Publish => $"Publish to {remote}",
                RemoteAction.Push => $"Push to {remote}",
                RemoteAction.Pull => $"Pull from {remote}",
                _ => $"Fetch {remote}",
            };
            var conflicts = false;
            var rejected = 0;
            await Tab.RunAsync(label, async (repo, ct) =>
            {
                switch (action)
                {
                    case RemoteAction.Publish: rejected = await repo.PublishAsync(remote, progress, ct); break;
                    case RemoteAction.Push: rejected = await repo.PushAsync(remote, progress, ct); break;
                    case RemoteAction.Pull: conflicts = await repo.PullAsync(remote, progress, ct); break;
                    default: await repo.FetchAsync(remote, progress, ct); break;
                }
            }, ct: cts.Token);
            if (conflicts) pulledIntoConflicts = true;
            missing = rejected;
        }
        catch (OperationCanceledException)
        {
            // Cancelled with the button: git was stopped, and the session refreshes anyway.
        }
        finally
        {
            _running = null;
            Busy = false;
            Progress = null;
        }
        // The pull merged with conflicts: the merge is paused, as after a merge from the dropdown.
        if (pulledIntoConflicts) await Tab.OpenConflictsAfterAsync();
        // The remote moved since the last fetch. Its commits are fetched now; pulling them comes first.
        if (missing > 0)
        {
            var commits = missing == 1 ? "1 commit" : $"{missing} commits";
            Tab.Shell.ShowInfo(
                $"Not pushed: {remote} has {commits} that this branch does not have. Pull them first, then push.",
                "Pull", () => Busy ? Task.CompletedTask : RunActionAsync(RemoteAction.Pull, remote));
        }
    }

    [RelayCommand]
    private async Task AddRemote()
    {
        PickerCloseRequested?.Invoke();
        var dialog = new AddRemoteDialogViewModel(Tab, [.. Rows.Select(r => r.Name)]);
        if (await Tab.Shell.ShowDialogAsync(dialog)) Select(dialog.Name.Trim());
    }

    internal async Task RemoveAsync(string name)
    {
        await Tab.RunAsync($"Remove remote {name}", (repo, ct) => repo.RemoveRemoteAsync(name, ct));
    }
}

/// <summary>Adds a remote and checks that it answers (old app's AddRemoteDialog).</summary>
public sealed partial class AddRemoteDialogViewModel : DialogViewModel
{
    private readonly RepoTabViewModel _tab;
    private readonly IReadOnlyList<string> _existing;
    private bool _nameEdited;
    private bool _settingName;

    public AddRemoteDialogViewModel(RepoTabViewModel tab, IReadOnlyList<string> existing)
    {
        _tab = tab;
        _existing = existing;
        // The first remote is "origin", as git clone names it.
        if (existing.Count == 0)
        {
            Name = "origin";
            _nameEdited = true;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameError), nameof(HasNameError))]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial string Url { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameError), nameof(HasNameError))]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddLabel))]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial bool Busy { get; private set; }

    public bool HasError => Error is not null;

    public string AddLabel => Busy ? "Adding…" : "Add";

    public string? NameError
    {
        get
        {
            var name = Name.Trim();
            if (name.Length == 0) return null;
            if (_existing.Contains(name)) return $"A remote named “{name}” already exists.";
            return ValidName().IsMatch(name) ? null : "Use letters, digits, '.', '_' and '-'.";
        }
    }

    public bool HasNameError => NameError is not null;

    partial void OnUrlChanged(string value)
    {
        this.Error = null;
        if (this._nameEdited || SuggestName(value.Trim()) is not { Length: > 0 } suggested) return;
        var candidate = suggested;
        for (var n = 2; this._existing.Contains(candidate); n++) candidate = suggested + n;
        this._settingName = true;
        this.Name = candidate;
        this._settingName = false;
    }

    partial void OnNameChanged(string value)
    {
        this.Error = null;
        if (!this._settingName) this._nameEdited = true;
    }

    /// <summary>The host's main label: git@github.com:… → "github", https://gitlab.com/… → "gitlab" (old app).</summary>
    internal static string SuggestName(string url)
    {
        var host = ScpHost().Match(url) is { Success: true } scp ? scp.Groups[1].Value
            : UrlHost().Match(url) is { Success: true } u ? u.Groups[1].Value
            : null;
        if (host is null) return "";
        var parts = host.Split(':')[0].Split('.');
        return parts.Length >= 2 ? parts[^2] : parts[0];
    }

    private bool CanAdd() => !Busy && Url.Trim().Length > 0 && Name.Trim().Length > 0 && NameError is null;

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private async Task Add()
    {
        if (_tab.Session is not { } session) return;
        var name = Name.Trim();
        var url = Url.Trim();
        Busy = true;
        Error = null;
        var started = DateTimeOffset.Now;
        try
        {
            // Not tab.RunAsync: a failure belongs in the dialog, where the user can fix the URL.
            await session.RunAsync($"Add remote {name}", (repo, ct) => repo.AddRemoteAsync(name, url, ct), SnapshotParts.Remotes | SnapshotParts.Refs);
            Busy = false;
            Close(true);
        }
        catch (Exception e) when (e is GitException or IOException)
        {
            (_tab.Shell as MainViewModel)?.ForgetAnswersUsedSince(started);
            Error = e.Message;
            Busy = false;
        }
    }

    [GeneratedRegex("^[a-zA-Z0-9._-]+$")]
    private static partial Regex ValidName();

    [GeneratedRegex("^[^@/]+@([^:/]+):")]
    private static partial Regex ScpHost();

    [GeneratedRegex("://(?:[^@/]+@)?([^/]+)")]
    private static partial Regex UrlHost();
}
