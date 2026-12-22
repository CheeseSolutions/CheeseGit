using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CheeseGit.App.Services;
using CheeseGit.App.Theming;
using CheeseGit.Core.Git;
using CheeseGit.Core.Repository;
using CheeseSolutions.Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CheeseGit.App.ViewModels;

/// <summary>A banner under the title bar (the old app's AlertBanners).</summary>
public sealed partial class AlertViewModel(MainViewModel owner, string message, bool isError, string? actionLabel, Func<Task>? action) : ObservableObject
{
    /// <summary>Changes only for an alert about a failure that goes on (<see cref="RepoTabViewModel"/>'s refresh alert).</summary>
    [ObservableProperty]
    public partial string Message { get; internal set; } = message;

    public bool IsError { get; } = isError;

    public bool IsInfo => !IsError;

    public string Icon => IsError ? "✕" : "ℹ";

    public string? ActionLabel { get; } = actionLabel;

    public bool HasAction => ActionLabel is not null;

    /// <summary>Stays until dismissed instead of giving way to the next info alert.</summary>
    public bool Sticky { get; init; }

    /// <summary>Runs when the user closes the alert (not when its action runs).</summary>
    public Action? OnDismissed { get; init; }

    [RelayCommand]
    private void Dismiss()
    {
        owner.Alerts.Remove(this);
        OnDismissed?.Invoke();
    }

    /// <summary>Shown for 1.5 s after copying (old app: a fading "Copied!" beside the button).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NotCopied))]
    public partial bool Copied { get; private set; }

    public bool NotCopied => !Copied;

    private IDisposable? _copiedTimer;

    /// <summary>Snapshot mode: the copied state, without touching the clipboard.</summary>
    internal void ShowCopiedSample() => Copied = true;

    [RelayCommand]
    private async Task Copy()
    {
        await owner.SetClipboardTextAsync(Message);
        Copied = true;
        // Copying again restarts the 1.5 s instead of hiding the first one's label early.
        _copiedTimer?.Dispose();
        _copiedTimer = DispatcherTimer.RunOnce(() => Copied = false, TimeSpan.FromSeconds(1.5));
    }

    [RelayCommand]
    private async Task RunAction()
    {
        owner.Alerts.Remove(this);
        if (action is not null) await action();
    }
}

/// <summary>Base for the in-window modal dialogs; the window shows <see cref="MainViewModel.Dialog"/> over a backdrop.</summary>
public abstract partial class DialogViewModel : ObservableObject
{
    private readonly TaskCompletionSource<bool> _result = new();

    /// <summary>False while the dialog runs something that must not be interrupted.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    public partial bool CanClose { get; protected set; } = true;

    public Task<bool> Result => _result.Task;

    internal MainViewModel? Owner { get; set; }

    [RelayCommand(CanExecute = nameof(CanClose))]
    public virtual void Cancel() => Close(false);

    protected void Close(bool confirmed)
    {
        Owner?.CloseDialog(this);
        _result.TrySetResult(confirmed);
    }
}

public sealed partial class ConfirmDialogViewModel(string message, string confirmLabel, bool destructive) : DialogViewModel
{
    public string Message { get; } = message;

    public string ConfirmLabel { get; } = confirmLabel;

    public bool Destructive { get; } = destructive;

    public bool NotDestructive => !Destructive;

    [RelayCommand]
    private void Confirm() => Close(true);
}

/// <summary>Asks whether local changes go along to the new branch or stay on the old one (#52).</summary>
public sealed partial class SwitchChangesDialogViewModel(string from, string to) : DialogViewModel
{
    public string From { get; } = from;

    public string To { get; } = to;

    public string Title => $"You have changes on {From}";

    public string LeaveLabel => $"Leave on {From}";

    public string BringLabel => $"Bring to {To}";

    /// <summary>The answer, once the dialog closed with one.</summary>
    public SwitchChanges? Choice { get; private set; }

    [ObservableProperty]
    public partial bool Remember { get; set; }

    [RelayCommand]
    private void Leave()
    {
        Choice = SwitchChanges.Leave;
        Close(true);
    }

    [RelayCommand]
    private void Bring()
    {
        Choice = SwitchChanges.Bring;
        Close(true);
    }
}

/// <summary>A question from git or ssh, through the askpass bridge (docs/architecture.md, Askpass).</summary>
public sealed partial class AskpassDialogViewModel(AskpassRequest request) : DialogViewModel
{
    public AskpassRequest Request { get; } = request;

    /// <summary>git's or ssh's own words: they name the host, the user or the key.</summary>
    public string Prompt { get; } = request.Prompt.Trim();

    public bool IsText => Request.Kind == AskpassKind.Text;

    public bool IsSecret => Request.Kind == AskpassKind.Secret;

    public bool IsConfirm => Request.Kind == AskpassKind.Confirm;

    public bool HasField => !IsConfirm;

    public string Title => IsConfirm
        ? Prompt.Contains("authenticity of host", StringComparison.Ordinal) ? "Unknown host" : "Confirm"
        : "Authentication required";

    public string SubmitLabel => IsConfirm ? "Continue" : "OK";

    [ObservableProperty]
    public partial string Answer { get; set; } = "";

    /// <summary>Kept in memory until CheeseGit exits; never written anywhere.</summary>
    [ObservableProperty]
    public partial bool Remember { get; set; }

    [RelayCommand]
    private void Submit() => Close(true);

    /// <summary>git stopped waiting (the operation was cancelled): the question goes away unanswered.</summary>
    internal void Withdraw() => Close(false);
}

/// <summary>
/// Report a problem: previews the screenshot and the command log taken when it
/// opened, anonymized unless the user turns that off, and saves them as a .zip.
/// </summary>
public sealed partial class ProblemReportDialogViewModel(ProblemReport anonymized, ProblemReport plain, IPlatformServices? platform) : DialogViewModel
{
    /// <summary>A long log as one text block took seconds to lay out; the saved file has all of it.</summary>
    internal const int PreviewLines = 200;

    private Bitmap? _anonymizedImage;
    private Bitmap? _plainImage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Report), nameof(Screenshot), nameof(HasScreenshot), nameof(LogPreview), nameof(EnvironmentText))]
    public partial bool Anonymized { get; set; } = true;

    public ProblemReport Report => Anonymized ? anonymized : plain;

    public Bitmap? Screenshot => Anonymized
        ? _anonymizedImage ??= Decode(anonymized.Screenshot)
        : _plainImage ??= Decode(plain.Screenshot);

    public bool HasScreenshot => Report.Screenshot is not null;

    public string LogPreview
    {
        get
        {
            var log = Report.Log;
            if (log.Length == 0) return "The command log is empty.";
            var lines = log.Split('\n');
            return lines.Length <= PreviewLines ? log : string.Join('\n', lines[..PreviewLines]) + $"\n… {lines.Length - PreviewLines} more lines in the saved report";
        }
    }

    public string EnvironmentText => Report.Environment;

    public string SuggestedName { get; } = $"cheesegit-report-{DateTime.Now:yyyyMMdd-HHmmss}.zip";

    [RelayCommand]
    private async Task Save()
    {
        if (platform is null) return;
        if (await platform.SaveFileAsync("Save problem report", SuggestedName, Report.ToZip())) Close(true);
    }

    private static Bitmap? Decode(byte[]? png)
    {
        if (png is null) return null;
        try
        {
            return new Bitmap(new MemoryStream(png));
        }
        catch (Exception)
        {
            return null; // The preview is a convenience; the report still saves.
        }
    }
}

public sealed partial class AboutDialogViewModel(string version, string gitVersion) : DialogViewModel
{
    public string Version { get; } = version;

    public string GitVersion { get; } = gitVersion;
}

/// <summary>Settings that are not a one-click toggle elsewhere (theme lives in the options menu too).</summary>
public sealed partial class SettingsDialogViewModel : DialogViewModel
{
    private readonly SettingsStore _store;
    private readonly CheeseTheme _themes;

    public SettingsDialogViewModel(SettingsStore store, CheeseTheme themes, bool canUpdate = false, bool inAppUpdates = false)
    {
        _store = store;
        _themes = themes;
        CanUpdate = canUpdate;
        CheckForUpdates = store.Settings.Updates.CheckForUpdates;
        CanChooseNightlies = inAppUpdates;
        NightlyBuilds = store.Settings.Updates.NightlyBuilds ?? Versions.IsNightlyChannel(VelopackUpdateService.InstalledChannel);
        Theme = themes.Choice;
        NativeWayland = store.Settings.NativeWayland;
        UiScale = UiScaleLabel(store.Settings.UiScale);
        SplitDiff = store.Settings.DiffViewMode == DiffViewMode.Split;
        SwitchChanges = SwitchChoices[(int)store.Settings.SwitchChanges];
        var lfs = Array.IndexOf(LfsDownloadLimits, store.Settings.LfsAutoDownloadMegabytes);
        LfsDownload = LfsDownloadLabels[lfs < 0 ? Array.IndexOf(LfsDownloadLimits, 10) : lfs];
    }

    /// <summary>Choices for <see cref="AppSettings.LfsAutoDownloadMegabytes"/>; 32 MB is the largest image previewed.</summary>
    private static readonly int[] LfsDownloadLimits = [0, 1, 10, 32];

    public static string[] LfsDownloadLabels { get; } = ["Only when I ask", "Up to 1 MB", "Up to 10 MB", "Up to 32 MB"];

    [SuppressMessage("Performance", "CA1822", Justification = "Bound from MainWindow.axaml, which binds instance members.")]
    public IReadOnlyList<string> LfsDownloadChoices => LfsDownloadLabels;

    [ObservableProperty]
    public partial string LfsDownload { get; set; }

    partial void OnLfsDownloadChanged(string value)
    {
        var index = Array.IndexOf(LfsDownloadLabels, value);
        if (index < 0) return;
        this._store.Settings.LfsAutoDownloadMegabytes = LfsDownloadLimits[index];
        this._store.Save();
    }

    /// <summary>Labels for <see cref="Services.SwitchChanges"/>, in its order.</summary>
    public static string[] SwitchChoices { get; } = ["Ask each time", "Bring them to the new branch", "Leave them on the old branch"];

    [SuppressMessage("Performance", "CA1822", Justification = "Bound from MainWindow.axaml, which binds instance members.")]
    public IReadOnlyList<string> SwitchChangesChoices => SwitchChoices;

    [ObservableProperty]
    public partial string SwitchChanges { get; set; }

    partial void OnSwitchChangesChanged(string value)
    {
        var index = Array.IndexOf(SwitchChoices, value);
        if (index < 0) return;
        this._store.Settings.SwitchChanges = (Services.SwitchChanges)index;
        this._store.Save();
    }

    [SuppressMessage("Performance", "CA1822", Justification = "Bound from MainWindow.axaml, which binds instance members.")]
    public IReadOnlyList<string> Themes => CheeseTheme.Choices;

    public IReadOnlyList<string> UiScaleChoices { get; } = MainViewModel.UiScaleChoices.Select(UiScaleLabel).ToList();

    private static string UiScaleLabel(int percent) => $"{percent}%";

    [ObservableProperty]
    public partial string UiScale { get; set; }

    private bool _syncingUiScale;

    partial void OnUiScaleChanged(string value)
    {
        if (this._syncingUiScale || !int.TryParse(value.TrimEnd('%'), out var percent)) return;
        this.Owner?.SetUiScale(percent);
    }

    /// <summary>Follows Ctrl+plus / Ctrl+minus pressed while the dialog is open.</summary>
    internal void SyncUiScale(int percent)
    {
        _syncingUiScale = true;
        UiScale = UiScaleLabel(percent);
        _syncingUiScale = false;
    }

    [SuppressMessage("Performance", "CA1822", Justification = "Bound from MainWindow.axaml, which binds instance members.")]
    public string ConfigFolder => SettingsStore.DefaultDirectory;

    [SuppressMessage("Performance", "CA1822", Justification = "Bound from MainWindow.axaml, which binds instance members.")]
    public bool IsLinux => OperatingSystem.IsLinux();

    [ObservableProperty]
    public partial string Theme { get; set; }

    [ObservableProperty]
    public partial bool NativeWayland { get; set; }

    /// <summary>Only copies that can update (installed or distro builds) offer the startup check.</summary>
    public bool CanUpdate { get; }

    [ObservableProperty]
    public partial bool CheckForUpdates { get; set; }

    partial void OnCheckForUpdatesChanged(bool value)
    {
        this._store.Settings.Updates.CheckForUpdates = value;
        this._store.Save();
    }

    /// <summary>Installed copies (Velopack) can follow the nightly builds.</summary>
    public bool CanChooseNightlies { get; }

    [ObservableProperty]
    public partial bool NightlyBuilds { get; set; }

    partial void OnNightlyBuildsChanged(bool value)
    {
        // Only a change is stored: an untouched setting keeps following the install.
        if (this._store.Settings.Updates.NightlyBuilds is null && value == Versions.IsNightlyChannel(VelopackUpdateService.InstalledChannel)) return;
        this._store.Settings.Updates.NightlyBuilds = value;
        this._store.Save();
    }

    [ObservableProperty]
    public partial bool SplitDiff { get; set; }

    partial void OnThemeChanged(string value)
    {
        this._themes.Select(value);
        this._store.Settings.Theme = value;
        this._store.Save();
    }

    partial void OnNativeWaylandChanged(bool value)
    {
        this._store.Settings.NativeWayland = value;
        this._store.Save();
    }

    partial void OnSplitDiffChanged(bool value)
    {
        this.Owner?.SetDiffViewMode(value ? DiffViewMode.Split : DiffViewMode.Unified);
    }
}

/// <summary>Shared by the create and clone dialogs: a parent folder plus the new repository's folder name.</summary>
public abstract partial class NewRepositoryDialogViewModel : DialogViewModel
{
    protected NewRepositoryDialogViewModel(string? parentFolder) => ParentFolder = parentFolder ?? "";

    [ObservableProperty]
    public partial string ParentFolder { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    [ObservableProperty]
    public partial bool Busy { get; set; }

    // The check reads the disk, and git creates the target as soon as it starts: re-checked mid-clone it would
    // report "already exists" for the folder being cloned into.
    partial void OnBusyChanged(bool value) => this.PathInputsChanged();

    public bool HasError => Error is not null;

    /// <summary>The folder that will be created, or null while the inputs are incomplete.</summary>
    protected abstract string FolderName { get; }

    public string? TargetPath => ParentFolder.Trim().Length > 0 && FolderName.Length > 0
        ? Path.Combine(ParentFolder.Trim(), FolderName)
        : null;

    /// <summary>Why the target cannot be used, or null when it can (or the inputs are incomplete).</summary>
    public string? PathError
    {
        get
        {
            var parent = ParentFolder.Trim();
            var name = FolderName;
            if (parent.Length == 0 || name.Length == 0 || Busy) return null;
            if (name.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0 || name is "." or "..")
            {
                return "The name cannot contain path separators.";
            }
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "The name contains characters that are not allowed in file names.";
            if (!Directory.Exists(parent)) return "The parent folder does not exist.";
            var target = Path.Combine(parent, name);
            if (File.Exists(target)) return "A file with this name already exists.";
            if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()) return "A folder with this name already exists and is not empty.";
            return null;
        }
    }

    public bool PathOk => TargetPath is not null && PathError is null;

    public string PathStatus => PathError ?? (PathOk ? TargetPath! : "");

    protected void PathInputsChanged()
    {
        OnPropertyChanged(nameof(TargetPath));
        OnPropertyChanged(nameof(PathStatus));
        OnPropertyChanged(nameof(PathOk));
        OnPropertyChanged(nameof(PathError));
        SubmitCommand.NotifyCanExecuteChanged();
    }

    partial void OnParentFolderChanged(string value)
    {
        this.Error = null;
        // TargetPath included: without it, a folder picked after the URL left "will be cloned to" with no path.
        this.PathInputsChanged();
    }

    [RelayCommand]
    private async Task Browse()
    {
        if (Owner is null) return;
        if (await Owner.PickFolderAsync("Choose the parent folder") is { } folder) ParentFolder = folder;
    }

    private bool CanSubmit() => PathOk && !Busy;

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private async Task Submit()
    {
        if (Owner is null || TargetPath is not { } target) return;
        Error = null;
        Busy = true;
        CanClose = false;
        try
        {
            var path = await CreateAsync(target, Owner.Git);
            Owner.RememberParentFolder(ParentFolder.Trim());
            CanClose = true;
            Close(true);
            await Owner.OpenRepositoryAsync(path);
        }
        catch (Exception e) when (e is GitException or IOException or UnauthorizedAccessException)
        {
            Error = e.Message;
        }
        catch (OperationCanceledException)
        {
            // Cancelled by the user.
        }
        finally
        {
            Busy = false;
            CanClose = true;
        }
    }

    /// <summary>Creates the repository and returns its root.</summary>
    protected abstract Task<string> CreateAsync(string target, GitRunner git);
}

public sealed partial class CreateRepositoryDialogViewModel(string? parentFolder) : NewRepositoryDialogViewModel(parentFolder)
{
    [ObservableProperty]
    public partial string Name { get; set; } = "";

    protected override string FolderName => Name.Trim();

    partial void OnNameChanged(string value)
    {
        this.Error = null;
        this.PathInputsChanged();
    }

    protected override async Task<string> CreateAsync(string target, GitRunner git)
    {
        using var scope = GitRunner.BeginOperation("Create repository");
        try
        {
            using var repo = await Task.Run(() => GitRepository.InitAsync(target, git));
            return repo.Root;
        }
        catch (Exception e)
        {
            scope.Fail(e);
            throw;
        }
    }
}

[SuppressMessage("Design", "CA1001", Justification = "Each operation disposes its CancellationTokenSource (using var cts); the field only lets Cancel reach the running one.")]
public sealed partial class CloneRepositoryDialogViewModel(string? parentFolder) : NewRepositoryDialogViewModel(parentFolder)
{
    private CancellationTokenSource? _cancel;

    [ObservableProperty]
    public partial string Url { get; set; } = "";

    /// <summary>git's latest meter line while cloning; null before the first one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText), nameof(ProgressDetail), nameof(ProgressValue), nameof(HasProgressValue))]
    public partial GitProgress? Progress { get; private set; }

    public string ProgressText => Progress switch
    {
        { Percent: { } percent, Done: { } done, Total: { } total } p =>
            $"{p.Phase} {percent}% ({done.ToString("N0", CultureInfo.CurrentCulture)} of {total.ToString("N0", CultureInfo.CurrentCulture)})",
        { Done: { } done } p => $"{p.Phase} {done.ToString("N0", CultureInfo.CurrentCulture)}",
        _ => "Cloning repository…",
    };

    /// <summary>The size and speed git reports while receiving ("1.20 MiB | 600.00 KiB/s"), or empty.</summary>
    public string ProgressDetail
    {
        get
        {
            if (Progress?.Line is not { } line || !line.Contains('|', StringComparison.Ordinal)) return "";
            var start = line.IndexOf("), ", StringComparison.Ordinal);
            if (start < 0) return "";
            var detail = line[(start + 3)..];
            return detail.EndsWith(", done.", StringComparison.Ordinal) ? detail[..^7] : detail;
        }
    }

    public double ProgressValue => Progress?.Percent ?? 0;

    /// <summary>The bar fills for phases with a known total and runs indeterminate for the rest.</summary>
    public bool HasProgressValue => Progress?.Percent is not null;

    protected override string FolderName => Url.Trim().Length == 0 ? "" : GitRepository.DirectoryNameForUrl(Url.Trim());

    /// <summary>Snapshot mode (<c>CHEESEGIT_SNAPSHOT_DIALOG=clone-progress</c>): a clone halfway through receiving.</summary>
    internal void ShowSampleProgress()
    {
        Busy = true;
        Progress = GitProgress.Parse("Receiving objects:  45% (184233/409407), 96.41 MiB | 4.62 MiB/s");
    }

    partial void OnUrlChanged(string value)
    {
        this.Error = null;
        this.PathInputsChanged();
    }

    /// <summary>Cancelling a running clone kills git; the dialog stays open so the user can retry.</summary>
    public override void Cancel()
    {
        if (Busy)
        {
            _cancel?.Cancel();
            return;
        }
        base.Cancel();
    }

    protected override async Task<string> CreateAsync(string target, GitRunner git)
    {
        CanClose = true; // Cancel stays available: it stops the clone.
        using var cts = _cancel = new CancellationTokenSource();
        using var scope = GitRunner.BeginOperation("Clone repository");
        Progress = null;
        // Progress<T> posts to the UI thread. Lines that are not meters ("Cloning into …") would
        // replace a meter with nothing to show, and a cancelled clone's late lines are dropped.
        var progress = new Progress<GitProgress>(p =>
        {
            if (_cancel == cts && p.Done is not null) Progress = p;
        });
        try
        {
            using var repo = await Task.Run(() => GitRepository.CloneAsync(Url.Trim(), Path.GetDirectoryName(target)!, git, progress, cts.Token));
            return repo.Root;
        }
        catch (OperationCanceledException)
        {
            // git may have left a partial clone behind.
            TryDelete(target);
            throw;
        }
        catch (Exception e)
        {
            scope.Fail(e);
            throw;
        }
        finally
        {
            _cancel = null;
            Progress = null;
        }
    }

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Leave it; the next attempt reports the folder as not empty.
        }
    }
}
