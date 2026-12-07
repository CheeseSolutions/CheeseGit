using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using CheeseGit.Core.Git;
using CheeseGit.Core.Platform;
using CheeseGit.Core.Repository;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CheeseGit.App.ViewModels;

/// <summary>One conflicted file in the conflict dialog (old app's ConflictFileRow).</summary>
public sealed partial class ConflictFileRow(ConflictDialogViewModel owner, GitPath path, int count, bool canMergeLines = true, bool isLfs = false) : ObservableObject
{
    /// <summary>
    /// Text: "Both" (a line union) and merge tools apply. Not for binary and LFS files, where a union
    /// is garbage (or a broken pointer) and a tool would see bytes or pointer lines.
    /// </summary>
    public bool CanMergeLines { get; } = canMergeLines;

    public bool IsLfs { get; } = isLfs;

    public GitPath Path { get; } = path;

    public string DisplayPath { get; } = DisplayText.Path(path);

    public string FileName { get; } = DisplayText.Name(path);

    /// <summary>The folder part, with its trailing slash; empty at the top level.</summary>
    public string Directory { get; } = DisplayText.Path(path) is var p && p.LastIndexOf('/') is var slash and >= 0 ? p[..(slash + 1)] : "";

    /// <summary>
    /// Markers when the dialog first saw the file. A file without markers from the start (binary,
    /// modify/delete) is not "resolved" by having none: it needs a choice.
    /// </summary>
    public int InitialCount { get; } = count;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(CountToolTip))]
    public partial int Count { get; set; } = count;

    public string CountText => Count > 0 ? Count.ToString() : "!";

    public string CountToolTip => Count switch
    {
        0 when IsLfs => "A Git LFS file: choose the version to keep",
        0 => "No conflict markers in the file (binary, deleted on one side, or already edited): choose the version to keep",
        1 => "1 conflicting region",
        var n => $"{n} conflicting regions",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCurrent), nameof(IsIncoming), nameof(IsBoth), nameof(IsHandled))]
    public partial ConflictResolution? Resolution { get; set; }

    public bool IsCurrent => Resolution == ConflictResolution.AcceptCurrent;

    public bool IsIncoming => Resolution == ConflictResolution.AcceptIncoming;

    public bool IsBoth => Resolution == ConflictResolution.AcceptBoth;

    /// <summary>The markers are gone from the working tree (edited or merged in a tool): completing stages the file as it is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsResolvedOutside), nameof(IsOpen), nameof(IsHandled))]
    public partial bool EditedOutside { get; set; }

    /// <summary>Staged outside the app (<c>git add</c>): git no longer lists it as conflicted.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsResolvedOutside), nameof(IsOpen), nameof(IsHandled))]
    public partial bool StagedOutside { get; set; }

    public bool IsResolvedOutside => EditedOutside || StagedOutside;

    public bool IsOpen => !IsResolvedOutside;

    public bool IsHandled => IsResolvedOutside || Resolution is not null;

    public ConflictDialogViewModel Owner => owner;

    /// <summary>The tools in this row's menu: picking one opens this file in it and makes it the default.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<MergeToolChoice> ToolChoices { get; internal set; } = [];

    // A second click on the chosen side clears it (old app).
    [RelayCommand]
    private void ChooseCurrent() => Choose(ConflictResolution.AcceptCurrent);

    [RelayCommand]
    private void ChooseIncoming() => Choose(ConflictResolution.AcceptIncoming);

    [RelayCommand]
    private void ChooseBoth() => Choose(ConflictResolution.AcceptBoth);

    private void Choose(ConflictResolution resolution)
    {
        Resolution = Resolution == resolution ? null : resolution;
        owner.OnRowChanged();
    }

    [RelayCommand]
    private Task OpenInTool() => owner.OpenInToolAsync(this);
}

/// <summary>A merge tool in a row's tool menu (old app's split "Open" button with its dropdown).</summary>
public sealed partial class MergeToolChoice(ConflictDialogViewModel owner, MergeTool tool, bool isSelected, ConflictFileRow? row = null) : ObservableObject
{
    public MergeTool Tool { get; } = tool;

    public string Name => Tool.DisplayName;

    public Avalonia.Media.Imaging.Bitmap? Icon { get; } = MergeToolIcons.For(tool);

    public bool HasIcon => Icon is not null;

    public bool IsSelected { get; } = isSelected;

    /// <summary>Makes the tool the default and, from a row's menu, opens that row's file in it.</summary>
    [RelayCommand]
    private async Task Select()
    {
        owner.SelectTool(Tool);
        if (row is not null) await owner.OpenInToolAsync(row);
    }
}

/// <summary>
/// Resolves the conflicts of a paused merge, revert or cherry-pick (old app's MergeConflictDialog),
/// or of changes brought along a switch: per file keep the current side, the incoming side or both,
/// or merge it in an external tool; then commit (a switch has nothing to commit) or abort. Closing it leaves the operation paused; the banner opens it again. Files the
/// user fixes elsewhere are noticed on every status refresh (the old app polled every 2 s).
/// </summary>
public sealed partial class ConflictDialogViewModel : DialogViewModel
{
    private readonly RepoTabViewModel _tab;

    public ConflictDialogViewModel(RepoTabViewModel tab, OperationState state)
    {
        _tab = tab;
        Kind = state.Kind;
        CanAbortOperation = state.CanAbort;
        Incoming = state.Kind == OperationKind.StashApply ? StashViewModel.FormatMessage(state.Incoming).Title : state.Incoming;
        Message = DefaultMessage;
        UpdateTools();
    }

    public OperationKind Kind { get; }

    /// <summary>False for a stash applied over other changes: a reset would throw those away too.</summary>
    public bool CanAbortOperation { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    public partial string Incoming { get; private set; }

    private string Verb => Kind switch
    {
        OperationKind.Revert => "Revert",
        OperationKind.CherryPick => "Cherry-pick",
        OperationKind.Switch => "Switch",
        OperationKind.StashApply => "Apply",
        _ => "Merge",
    };

    public string Title => Kind == OperationKind.StashApply ? "Stash conflicts" : $"{Verb} conflicts";

    public string Subtitle => Kind switch
    {
        OperationKind.Revert => $"Reverting {Incoming}",
        OperationKind.CherryPick => $"Cherry-picking {Incoming}",
        // git's stash pop: "current" is the new branch, "incoming" the changes brought.
        OperationKind.Switch => $"Bringing your changes from {Incoming} to {_tab.Snapshot?.Head.Branch ?? "the current branch"}",
        OperationKind.StashApply => $"Applying \"{Incoming}\" to {_tab.Snapshot?.Head.Branch ?? "the current branch"}",
        _ => $"Merging {Incoming} into {_tab.Snapshot?.Head.Branch ?? "the current branch"}",
    };

    public string AbortLabel => $"Abort {Verb.ToLowerInvariant()}";

    public string AbortToolTip => Kind switch
    {
        OperationKind.Switch => $"Go back to {Incoming} with your changes as they were before the switch",
        OperationKind.StashApply => "Put the files back as they were before the stash was applied; the stash entry stays",
        _ => $"Stop the {Verb.ToLowerInvariant()} and go back to where it started",
    };

    /// <summary>A switch or stash apply makes no commit: the changes stay uncommitted.</summary>
    public bool NeedsMessage => Kind is not (OperationKind.Switch or OperationKind.StashApply);

    public string NoFilesText => Kind switch
    {
        OperationKind.Switch => "No conflicts left. Complete to keep your changes on this branch.",
        OperationKind.StashApply => "No conflicts left. Complete to keep the applied changes.",
        _ => "No conflicts left. Complete to commit.",
    };

    public string CompleteToolTip => Kind switch
    {
        OperationKind.Switch => "Stage the chosen versions and drop the copy of your changes kept in the stash",
        OperationKind.StashApply => "Stage the chosen versions; a popped stash entry is then dropped",
        _ => "Stage the chosen versions and commit",
    };

    public string CompleteLabel => Busy ? "Completing…" : $"Complete {Verb.ToLowerInvariant()}";

    private string DefaultMessage => Kind switch
    {
        OperationKind.Revert => $"Revert \"{Incoming}\"",
        OperationKind.CherryPick => $"Cherry-pick {Incoming}",
        OperationKind.Switch or OperationKind.StashApply => "",
        _ => $"Merge branch '{Incoming}'",
    };

    public ObservableCollection<ConflictFileRow> Files { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoFiles))]
    public partial bool Loaded { get; private set; }

    /// <summary>Everything was resolved before the dialog opened (e.g. staged in a terminal): only the commit is left.</summary>
    public bool NoFiles => Loaded && Files.Count == 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CompleteCommand))]
    public partial string Message { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CompleteLabel))]
    [NotifyCanExecuteChangedFor(nameof(CompleteCommand), nameof(AbortCommand))]
    public partial bool Busy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    // ── Merge tools ──────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTool), nameof(NoTool), nameof(OpenLabel), nameof(OpenToolTip), nameof(ToolIcon), nameof(HasToolIcon))]
    public partial MergeTool? Tool { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasManyTools), nameof(OpenCornerRadius))]
    public partial IReadOnlyList<MergeToolChoice> ToolChoices { get; private set; } = [];

    public bool HasTool => Tool is not null;

    public bool NoTool => Tool is null;

    public bool HasManyTools => ToolChoices.Count > 1;

    /// <summary>Square on the right when the menu arrow sits next to the Open button.</summary>
    public Avalonia.CornerRadius OpenCornerRadius => HasManyTools ? new(4, 0, 0, 4) : new(4);

    public string OpenLabel => Tool is { } t ? $"Open in {t.DisplayName}" : "No merge tool";

    public string OpenToolTip => Tool is null ? NoToolTip : OpenLabel;

    public Avalonia.Media.Imaging.Bitmap? ToolIcon => MergeToolIcons.For(Tool);

    public bool HasToolIcon => ToolIcon is not null;

    [SuppressMessage("Performance", "CA1822", Justification = "Bound from MainWindow.axaml, which binds instance members.")]
    public string NoToolTip => "No supported merge tool found (VS Code, Rider, IntelliJ, Meld, KDiff3, Beyond Compare, Vim)";

    private void UpdateTools()
    {
        var registry = _tab.MainShell.MergeTools;
        var tool = registry.Pick(_tab.MainShell.Settings.PreferredMergeTool);
        Tool = tool;
        ToolChoices = [.. registry.Available().Select(t => new MergeToolChoice(this, t, t.Id == tool?.Id))];
        foreach (var row in Files) UpdateTools(row);
    }

    private void UpdateTools(ConflictFileRow row) =>
        row.ToolChoices = [.. ToolChoices.Select(c => new MergeToolChoice(this, c.Tool, c.IsSelected, row))];

    internal void SelectTool(MergeTool tool)
    {
        var shell = _tab.MainShell;
        shell.Settings.PreferredMergeTool = tool.Id;
        shell.Store.Save();
        UpdateTools();
    }

    internal async Task OpenInToolAsync(ConflictFileRow row)
    {
        if (Tool is not { } tool) return;
        Error = null;
        // Reads the index stages and starts the tool; it does not wait for the tool to close.
        var started = await _tab.ReadAsync($"Open {row.DisplayPath} in {tool.DisplayName:public}", async repo =>
            await _tab.MainShell.MergeTools.OpenAsync(tool, repo, row.Path));
        if (started is null) Error = $"Could not open {row.DisplayPath} in {tool.DisplayName}.";
    }

    // ── Loading and refreshing ───────────────────────────────────────

    /// <summary>
    /// Set once git's prepared message is in: until then a refresh (a snapshot arriving) must not
    /// mark the dialog loaded, or Complete could commit the placeholder message.
    /// </summary>
    private bool _messageRead;

    public async Task LoadAsync()
    {
        _messageRead = false;
        var prepared = await _tab.ReadAsync("Read merge message", async repo => await repo.PreparedMessageAsync() ?? "");
        if (prepared is { Length: > 0 } && Message == DefaultMessage) Message = prepared;
        _messageRead = true;
        await RefreshAsync();
    }

    /// <summary>Re-reads the conflicts: files resolved or staged elsewhere are marked, new ones added.</summary>
    public async Task RefreshAsync()
    {
        if (Busy || !_messageRead) return;
        var counts = await _tab.ReadAsync("List conflicts", repo => repo.ConflictCountsAsync());
        if (counts is null || Busy) return;
        var byPath = counts.ToDictionary(c => c.Path);
        foreach (var row in Files)
        {
            if (byPath.Remove(row.Path, out var info))
            {
                row.StagedOutside = false;
                row.Count = info.ConflictCount;
                row.EditedOutside = row.InitialCount > 0 && info.ConflictCount == 0;
            }
            else
            {
                row.StagedOutside = true;
            }
        }
        foreach (var info in counts.Where(c => byPath.ContainsKey(c.Path)))
        {
            var row = new ConflictFileRow(this, info.Path, info.ConflictCount, info.CanMergeLines, info.IsLfs);
            UpdateTools(row);
            Files.Add(row);
        }
        Loaded = true;
        OnPropertyChanged(nameof(NoFiles));
        OnRowChanged();
    }

    internal void OnRowChanged() => CompleteCommand.NotifyCanExecuteChanged();

    // ── Completing and aborting ──────────────────────────────────────

    private bool CanComplete() => !Busy && Loaded && (!NeedsMessage || Message.Trim().Length > 0) && Files.All(f => f.IsHandled);

    [RelayCommand(CanExecute = nameof(CanComplete))]
    private async Task Complete()
    {
        Busy = true;
        CanClose = false;
        Error = null;
        var kind = Kind;
        var message = Message.Trim();
        var plan = Files
            .Where(f => !f.StagedOutside)
            .Select(f => (f.Path, Resolution: f.EditedOutside ? ConflictResolution.KeepWorkingTree : f.Resolution!.Value))
            .ToList();
        var finished = true;
        var done = await _tab.RunAsync($"Complete {Verb.ToLowerInvariant():public}", async (repo, ct) =>
        {
            foreach (var (path, resolution) in plan) await repo.ResolveConflictAsync(path, resolution, ct);
            finished = await repo.ContinueOperationAsync(kind, message, ct);
        });
        Busy = false;
        CanClose = true;
        if (!done)
        {
            // The resolutions that were applied stay applied; the refresh shows what is left.
            await RefreshAsync();
            return;
        }
        if (!finished && _tab.Session?.Snapshot.Operation is { } next)
        {
            // A later commit of the cherry-pick sequence conflicts too: the dialog moves on to it.
            Incoming = next.Incoming;
            Message = DefaultMessage;
            Files.Clear();
            Loaded = false;
            await LoadAsync();
            return;
        }
        _tab.MainShell.ShowInfo(kind switch
        {
            OperationKind.Revert => $"Reverted {Incoming}",
            OperationKind.CherryPick => $"Cherry-picked {Incoming}",
            OperationKind.Switch => $"Your changes from {Incoming} are on {_tab.Snapshot?.Head.Branch ?? "this branch"}",
            OperationKind.StashApply => $"Applied stash \"{Incoming}\"",
            _ => $"Merged {Incoming}",
        });
        Close(true);
    }

    private bool CanAbort() => !Busy && CanAbortOperation;

    [RelayCommand(CanExecute = nameof(CanAbort))]
    private async Task Abort()
    {
        Busy = true;
        CanClose = false;
        var kind = Kind;
        var done = await _tab.RunAsync($"Abort {Verb.ToLowerInvariant():public}", (repo, ct) => repo.AbortOperationAsync(kind, ct));
        Busy = false;
        CanClose = true;
        if (!done) return;
        if (kind == OperationKind.Switch) _tab.MainShell.ShowInfo($"Back on {Incoming} with your changes");
        if (kind == OperationKind.StashApply) _tab.MainShell.ShowInfo("The stash was not applied; its entry is still there");
        Close(false);
    }
}
