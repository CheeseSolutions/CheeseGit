using System.Collections.ObjectModel;
using Avalonia.Threading;
using CheeseGit.App.Services;
using CheeseGit.App.Theming;
using CheeseGit.Core.Git;
using CheeseSolutions.Avalonia;
using CheeseSolutions.Avalonia.Updates;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CheeseGit.App.ViewModels;

/// <summary>Platform services the window provides (pickers, clipboard). Tests substitute them.</summary>
public interface IPlatformServices
{
    Task<string?> PickFolderAsync(string title);

    Task SetClipboardTextAsync(string text);

    Task SaveTextFileAsync(string title, string suggestedName, string text);

    /// <summary>Asks where to save and writes <paramref name="content"/> there; false if the user cancelled.</summary>
    Task<bool> SaveFileAsync(string title, string suggestedName, byte[] content);

    /// <summary>The window as a PNG, anonymized when <paramref name="anonymizer"/> is given (problem reports).</summary>
    Task<byte[]?> CaptureWindowAsync(Core.Diagnostics.Anonymizer? anonymizer);

    Task OpenUrlAsync(string url);
}

/// <summary>
/// The window: repository tabs, the welcome screen, alerts, dialogs and the
/// command log. Each tab owns its own <see cref="Core.Repository.RepositorySession"/>.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IAppShell, IDisposable
{
    private readonly SettingsStore _store;
    private bool _restoring;

    public MainViewModel(SettingsStore store, CheeseTheme themes, GitRunner git, string appVersion, IUpdateService? updates = null)
    {
        _store = store;
        Themes = themes;
        Git = git;
        AppVersion = appVersion;
        Updater = UpdaterHost.Create(this, updates ?? new NoUpdateService());
        CommandLog = new CommandLogViewModel(git, this) { IsOpen = store.Settings.CommandLogOpen };
        CommandLog.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CommandLogViewModel.IsOpen))
            {
                _store.Settings.CommandLogOpen = CommandLog.IsOpen;
                _store.Save();
            }
        };
        Tabs.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ShowWelcome));
            OnPropertyChanged(nameof(HasTabs));
            SaveTabs();
        };
        UiScale = NearestUiScale(store.Settings.UiScale);
        ThemeOptions = CheeseTheme.Choices.Select(c => new ThemeOption(c, this)).ToList();
        themes.Changed += () =>
        {
            OnPropertyChanged(nameof(ThemeChoice));
            foreach (var option in ThemeOptions) option.Refresh();
        };
    }

    /// <summary>The welcome screen's theme buttons.</summary>
    public IReadOnlyList<ThemeOption> ThemeOptions { get; }

    public CheeseTheme Themes { get; }

    public GitRunner Git { get; }

    /// <summary>Installed merge tools for the conflict dialog. Tests replace it with fakes.</summary>
    public Core.Platform.MergeToolRegistry MergeTools { get; set; } = new();

    public string AppVersion { get; }

    public SettingsStore Store => _store;

    public AppSettings Settings => _store.Settings;

    /// <summary>Set by the window; null in tests that do not need pickers or the clipboard.</summary>
    public IPlatformServices? Platform { get; set; }

    public ObservableCollection<RepoTabViewModel> Tabs { get; } = [];

    public ObservableCollection<AlertViewModel> Alerts { get; } = [];

    public CommandLogViewModel CommandLog { get; }

    /// <summary>The update banner, "Check for Updates" and What's new (the suite's; UpdaterHost).</summary>
    public UpdateBannerViewModel Updater { get; }

    public bool ShowWelcome => Tabs.Count == 0;

    public bool HasTabs => Tabs.Count > 0;


    public string ThemeChoice => Themes.Choice;

    [ObservableProperty]
    public partial RepoTabViewModel? SelectedTab { get; set; }

    /// <summary>The modal dialog shown over the window, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDialog))]
    public partial DialogViewModel? Dialog { get; set; }

    public bool HasDialog => Dialog is not null;

    [ObservableProperty]
    public partial bool OpeningRepository { get; private set; }

    partial void OnSelectedTabChanged(RepoTabViewModel? oldValue, RepoTabViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsActive = false;
        if (newValue is not null) newValue.IsActive = true;
        this.SaveTabs();
    }

    /// <summary>Opens the repositories of the last session (and <paramref name="extra"/>, e.g. from the command line).</summary>
    public async Task RestoreAsync(IEnumerable<string> extra)
    {
        _restoring = true;
        try
        {
            var active = Settings.ActiveIndex;
            foreach (var path in Settings.OpenRepositories.ToList()) AddTab(path);
            if (Tabs.Count > 0) SelectedTab = Tabs[Math.Clamp(active, 0, Tabs.Count - 1)];
            foreach (var path in extra) SelectedTab = Tabs.FirstOrDefault(t => SamePath(t.Path, path)) ?? AddTab(path);
        }
        finally
        {
            _restoring = false;
        }
        SaveTabs();
        await Task.WhenAll(Tabs.Select(t => t.OpenAsync()));
    }

    /// <summary>Opens <paramref name="path"/> in a new tab, or switches to it if it is open.</summary>
    public async Task OpenRepositoryAsync(string path)
    {
        if (Tabs.FirstOrDefault(t => SamePath(t.Path, path)) is { } existing)
        {
            SelectedTab = existing;
            return;
        }
        var tab = AddTab(path);
        SelectedTab = tab;
        await tab.OpenAsync();
        if (tab.Session is null && tab.OpenError is { } error)
        {
            // Not a repository (or git is missing): report it instead of keeping a dead tab.
            CloseTab(tab);
            ShowError(error);
        }
        else if (Tabs.FirstOrDefault(t => t != tab && SamePath(t.Path, tab.Path)) is { } same)
        {
            // A folder inside a repository that is already open.
            CloseTab(tab);
            SelectedTab = same;
        }
        else
        {
            SaveTabs(); // The path may have become the repository's root.
        }
    }

    private RepoTabViewModel AddTab(string path)
    {
        var tab = new RepoTabViewModel(Path.GetFullPath(path), this);
        Tabs.Add(tab);
        return tab;
    }

    [RelayCommand]
    private async Task BrowseRepository()
    {
        if (await PickFolderAsync("Open a repository") is not { } folder) return;
        OpeningRepository = true;
        try
        {
            await OpenRepositoryAsync(folder);
        }
        finally
        {
            OpeningRepository = false;
        }
    }

    [RelayCommand]
    private void ShowCreateRepository() => ShowDialog(new CreateRepositoryDialogViewModel(Settings.LastParentFolder));

    [RelayCommand]
    private void ShowCloneRepository() => ShowDialog(new CloneRepositoryDialogViewModel(Settings.LastParentFolder));

    [RelayCommand]
    private void ShowAbout() =>
        ShowDialog(new AboutDialogViewModel(AppVersion, SelectedTab?.Session?.Repository.Version.ToString() ?? ""));

    /// <summary>
    /// Captures the window and the command log for a problem report, both
    /// anonymized and as they are, then lets the user look before saving.
    /// </summary>
    [RelayCommand]
    private async Task ReportProblem()
    {
        if (Platform is not { } platform) return;
        var anonymizer = ReportAnonymizer.Create(this);
        // Before the dialog opens, so the window is captured as the user saw it.
        var anonymizedPng = await platform.CaptureWindowAsync(anonymizer);
        var plainPng = await platform.CaptureWindowAsync(null);
        CommandLog.AddPrivateNames(anonymizer); // the log may have grown while the window was drawn
        var anonymized = new ProblemReport(anonymizedPng, CommandLog.ExportText(anonymizer), ProblemReport.EnvironmentText(this, anonymized: true));
        var plain = new ProblemReport(plainPng, CommandLog.ExportText(null), ProblemReport.EnvironmentText(this, anonymized: false));
        ShowDialog(new ProblemReportDialogViewModel(anonymized, plain, platform));
    }

    [RelayCommand]
    private void ShowSettings() => ShowDialog(new SettingsDialogViewModel(_store, Themes, Updater.CanCheck, Updater.IsInApp));

    [RelayCommand]
    public void CloseTab(RepoTabViewModel tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;
        var wasSelected = SelectedTab == tab;
        Tabs.RemoveAt(index);
        if (wasSelected) SelectedTab = Tabs.Count == 0 ? null : Tabs[Math.Max(0, index - 1)];
        tab.Dispose();
    }

    [RelayCommand]
    private void SelectTab(RepoTabViewModel tab) => SelectedTab = tab;

    public void MoveTab(int from, int to)
    {
        if (from == to || from < 0 || to < 0 || from >= Tabs.Count || to >= Tabs.Count) return;
        var selected = SelectedTab;
        Tabs.Move(from, to);
        SelectedTab = selected;
    }

    [RelayCommand]
    private void SelectTheme(string choice)
    {
        Themes.Select(choice);
        Settings.Theme = Themes.Choice;
        _store.Save();
    }

    public void PreviewTheme(string? choice) => Themes.Preview(choice);

    /// <summary>
    /// UI zoom steps in percent. The system's display scaling still applies underneath: this is for screens where
    /// that is too small for someone (or not set), and it scales everything, including the diff and the graph.
    /// </summary>
    public static IReadOnlyList<int> UiScaleChoices { get; } = [80, 90, 100, 110, 125, 150, 175, 200];

    /// <summary>The UI zoom in percent; the window scales its content (and popups) live when it changes.</summary>
    [ObservableProperty]
    public partial int UiScale { get; private set; }

    public void SetUiScale(int percent)
    {
        UiScale = NearestUiScale(percent);
        Settings.UiScale = UiScale;
        _store.Save();
        if (Dialog is SettingsDialogViewModel settings) settings.SyncUiScale(UiScale);
    }

    /// <summary>Ctrl+plus / Ctrl+minus: one step up or down the choices; 0 resets to 100%.</summary>
    public void StepUiScale(int direction)
    {
        if (direction == 0)
        {
            SetUiScale(100);
            return;
        }
        var index = UiScaleChoices.ToList().IndexOf(UiScale);
        SetUiScale(UiScaleChoices[Math.Clamp(index + Math.Sign(direction), 0, UiScaleChoices.Count - 1)]);
    }

    /// <summary>A hand-edited or out-of-range setting snaps to the closest choice.</summary>
    private static int NearestUiScale(int percent) => UiScaleChoices.MinBy(c => Math.Abs(c - percent));

    public void SetDiffViewMode(DiffViewMode mode)
    {
        Settings.DiffViewMode = mode;
        _store.Save();
        foreach (var tab in Tabs)
        {
            tab.Diff.ViewMode = mode;
            tab.History.Diff.ViewMode = mode;
            tab.Stash.Diff.ViewMode = mode;
        }
    }

    public void RememberParentFolder(string folder)
    {
        Settings.LastParentFolder = folder;
        _store.Save();
    }

    public void SaveLayout(double leftPanelWidth, double commitFormHeight, double commandLogHeight)
    {
        Settings.LeftPanelWidth = leftPanelWidth;
        Settings.CommitFormHeight = commitFormHeight;
        Settings.CommandLogHeight = commandLogHeight;
        _store.Save();
    }

    private void SaveTabs()
    {
        if (_restoring) return;
        Settings.OpenRepositories = Tabs.Select(t => t.Path).ToList();
        Settings.ActiveIndex = SelectedTab is null ? 0 : Math.Max(0, Tabs.IndexOf(SelectedTab));
        _store.Save();
    }

    /// <summary>Dialogs covered by a newer one (an askpass question while Add remote waits on git).</summary>
    private readonly List<DialogViewModel> _coveredDialogs = [];

    private void ShowDialog(DialogViewModel dialog)
    {
        dialog.Owner = this;
        if (Dialog is { } covered) _coveredDialogs.Add(covered);
        Dialog = dialog;
    }

    /// <summary>Closes <paramref name="dialog"/>; the one it covered, if any, shows again.</summary>
    internal void CloseDialog(DialogViewModel dialog)
    {
        if (Dialog != dialog)
        {
            _coveredDialogs.Remove(dialog);
            return;
        }
        Dialog = _coveredDialogs.Count == 0 ? null : _coveredDialogs[^1];
        if (_coveredDialogs.Count > 0) _coveredDialogs.RemoveAt(_coveredDialogs.Count - 1);
    }

    // ── AppImage desktop entry (the old app's desktop_entry) ──────────

    /// <summary>The running AppImage, or null (packages and other systems). Tests set it.</summary>
    internal string? AppImagePath { get; set; } = DesktopEntry.AppImagePath;

    internal string DataHome { get; set; } = DesktopEntry.DataHome;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRegisterDesktopEntry))]
    public partial DesktopEntryStatus DesktopEntryStatus { get; private set; }

    /// <summary>The options menu offers it while the launcher lacks this AppImage.</summary>
    public bool CanRegisterDesktopEntry => DesktopEntryStatus is DesktopEntryStatus.Missing or DesktopEntryStatus.Stale or DesktopEntryStatus.Outdated;

    /// <summary>On start: an AppImage that is not in the launcher asks once (until dismissed).</summary>
    public void CheckDesktopEntry()
    {
        DesktopEntryStatus = DesktopEntry.Check(AppIdentity.DesktopEntry, AppImagePath, DataHome);
        if (DesktopEntryStatus == DesktopEntryStatus.Outdated && AppImagePath is { } appImage)
        {
            // Our own entry for this file, from an older version (e.g. the app id up to 0.8.2): bring it up to date
            // quietly, or the launcher no longer matches the windows to it. If that fails, the menu still offers it.
            try
            {
                DesktopEntry.Register(AppIdentity.DesktopEntry, appImage, DataHome, IconPng());
                DesktopEntryStatus = DesktopEntry.Check(AppIdentity.DesktopEntry, appImage, DataHome);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
            return;
        }
        if (!CanRegisterDesktopEntry || Settings.DesktopEntryDismissed) return;
        var (message, label) = DesktopEntryStatus == DesktopEntryStatus.Missing
            ? ("Add CheeseGit to your applications menu?", "Add")
            : ("The applications menu starts a different CheeseGit file. Point it to this one?", "Update");
        ShowInfo(message, label, () => { RegisterDesktopEntry(); return Task.CompletedTask; }, sticky: true, onDismissed: () =>
        {
            Settings.DesktopEntryDismissed = true;
            _store.Save();
        });
    }

    private static byte[] IconPng()
    {
        using var icon = CheeseSolutions.Avalonia.AppIcon.Open(typeof(MainViewModel).Assembly.GetName().Name);
        using var bytes = new MemoryStream();
        icon.CopyTo(bytes);
        return bytes.ToArray();
    }

    [RelayCommand]
    private void RegisterDesktopEntry()
    {
        if (AppImagePath is not { } appImage) return;
        try
        {
            DesktopEntry.Register(AppIdentity.DesktopEntry, appImage, DataHome, IconPng());
            DesktopEntryStatus = DesktopEntry.Check(AppIdentity.DesktopEntry, appImage, DataHome);
            ShowInfo("CheeseGit is in your applications menu.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowError($"Could not add CheeseGit to the applications menu: {e.Message}");
        }
    }

    // ── Askpass (docs/architecture.md, Askpass) ───────────────────────────────────────────

    private readonly SemaphoreSlim _askpassQueue = new(1, 1);
    private readonly Dictionary<string, string> _rememberedAnswers = new(StringComparer.Ordinal);
    private readonly List<(string Prompt, DateTimeOffset When)> _servedAnswers = [];

    public AskpassServer? Askpass { get; private set; }

    /// <summary>Routes git's and ssh's questions to dialogs; <paramref name="helperPath"/> is this executable.</summary>
    public void EnableAskpass(string helperPath)
    {
        Askpass ??= new AskpassServer(helperPath, (request, ct) => Dispatcher.UIThread.InvokeAsync(() => AskAsync(request, ct)));
        Askpass.Configure(Git);
    }

    /// <summary>One question at a time (two fetches may both ask); a remembered answer is given without asking.</summary>
    internal async Task<string?> AskAsync(AskpassRequest request, CancellationToken ct)
    {
        await _askpassQueue.WaitAsync(ct);
        try
        {
            if (request.Kind != AskpassKind.Confirm && _rememberedAnswers.TryGetValue(request.Prompt, out var known))
            {
                _servedAnswers.Add((request.Prompt, DateTimeOffset.Now));
                return known;
            }
            var dialog = new AskpassDialogViewModel(request);
            ShowDialog(dialog);
            using var _ = ct.Register(() => Dispatcher.UIThread.Post(dialog.Withdraw));
            if (!await dialog.Result) return null;
            if (request.Kind == AskpassKind.Confirm) return "yes";
            if (dialog.Remember) _rememberedAnswers[request.Prompt] = dialog.Answer;
            return dialog.Answer;
        }
        finally
        {
            _askpassQueue.Release();
        }
    }

    /// <summary>
    /// An operation failed: forget the remembered answers it used, so a wrong password is asked
    /// for again instead of being repeated. (Which question failed is only in git's messages.)
    /// </summary>
    internal void ForgetAnswersUsedSince(DateTimeOffset start)
    {
        foreach (var (prompt, _) in _servedAnswers.Where(s => s.When >= start)) _rememberedAnswers.Remove(prompt);
        _servedAnswers.RemoveAll(s => s.When >= start);
    }

    // ── IAppShell ─────────────────────────────────────────────────────

    public void ShowError(string message)
    {
        // The same failure repeated (e.g. a refresh failing on every event) shows once.
        if (Alerts.Any(a => a.IsError && a.Message == message)) return;
        Alerts.Add(new AlertViewModel(this, message, isError: true, null, null));
    }

    /// <summary>How long a transient info alert stays. One per commit piled up under the title bar.</summary>
    internal static TimeSpan InfoLifetime { get; set; } = TimeSpan.FromSeconds(15);

    public void ShowInfo(string message, string? actionLabel = null, Func<Task>? action = null, bool sticky = false, Action? onDismissed = null)
    {
        foreach (var old in Alerts.Where(a => a.IsInfo && !a.Sticky).ToList()) Alerts.Remove(old);
        var alert = new AlertViewModel(this, message, isError: false, actionLabel, action) { Sticky = sticky, OnDismissed = onDismissed };
        Alerts.Add(alert);
        if (!sticky) DispatcherTimer.RunOnce(() => Alerts.Remove(alert), InfoLifetime);
    }

    internal void ShowDialogFor(DialogViewModel dialog) => ShowDialog(dialog);

    public Task OpenUrlAsync(string url) => Platform?.OpenUrlAsync(url) ?? Task.CompletedTask;

    public Task<bool> ConfirmAsync(string message, string confirmLabel, bool destructive = true)
    {
        var dialog = new ConfirmDialogViewModel(message, confirmLabel, destructive);
        ShowDialog(dialog);
        return dialog.Result;
    }

    public Task<bool> ShowDialogAsync(DialogViewModel dialog)
    {
        ShowDialog(dialog);
        return dialog.Result;
    }

    public Task<string?> PickFolderAsync(string title) => Platform?.PickFolderAsync(title) ?? Task.FromResult<string?>(null);

    public Task SetClipboardTextAsync(string text) => Platform?.SetClipboardTextAsync(text) ?? Task.CompletedTask;

    public Task SaveTextFileAsync(string title, string suggestedName, string text) =>
        Platform?.SaveTextFileAsync(title, suggestedName, text) ?? Task.CompletedTask;

    private static bool SamePath(string a, string b) =>
        string.Equals(
            Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        foreach (var tab in Tabs) tab.Dispose();
        CommandLog.Dispose();
        Askpass?.Dispose();
    }
}

public sealed partial class ThemeOption(string name, MainViewModel owner) : ObservableObject
{
    public string Name { get; } = name;

    public bool IsSelected => owner.Themes.Choice == Name;

    internal void Refresh() => OnPropertyChanged(nameof(IsSelected));

    [RelayCommand]
    private void Select() => owner.SelectThemeCommand.Execute(Name);
}
