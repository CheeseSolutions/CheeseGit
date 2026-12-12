using System.Text.Json;
using System.Text.Json.Serialization;
using CheeseSolutions.Avalonia;
using CheeseSolutions.Updater;

namespace CheeseGit.App.Services;

/// <summary>What happens to local changes when switching branches (#52).</summary>
public enum SwitchChanges
{
    Ask,
    Bring,
    Leave,
}

public enum DiffViewMode
{
    Unified,
    Split,
}

/// <summary>Everything the app remembers between runs. Plain data; <see cref="SettingsStore"/> saves it.</summary>
public sealed class AppSettings
{
    public List<string> OpenRepositories { get; set; } = [];

    public int ActiveIndex { get; set; }

    /// <summary>Last folder used by the create and clone dialogs.</summary>
    public string? LastParentFolder { get; set; }

    /// <summary>A <c>CheeseTheme.Choices</c> entry.</summary>
    public string Theme { get; set; } = "System";

    public DiffViewMode DiffViewMode { get; set; } = DiffViewMode.Unified;

    /// <summary>Zoom of the whole UI in percent, on top of the system's scaling (a <c>MainViewModel.UiScaleChoices</c> entry).</summary>
    public int UiScale { get; set; } = 100;

    /// <summary>Unset until the window has been closed once: it then opens at its default size, centred.</summary>
    public WindowPlacement? Window { get; set; }

    public double LeftPanelWidth { get; set; } = 340;

    public double CommitFormHeight { get; set; } = 170;

    /// <summary>The unstaged list's share of the height the two staging lists have together (0–1).</summary>
    public double UnstagedListShare { get; set; } = 0.5;

    public bool CommandLogOpen { get; set; }

    public double CommandLogHeight { get; set; } = 240;

    /// <summary>Repositories already offered a commit-graph file: the offer is made once, never repeated.</summary>
    public List<string> CommitGraphOffered { get; set; } = [];

    public SwitchChanges SwitchChanges { get; set; } = SwitchChanges.Ask;

    /// <summary>The merge tool chosen in the conflict dialog (a <c>MergeTool.Id</c>); the first installed one when unset or gone.</summary>
    public string? PreferredMergeTool { get; set; }

    /// <summary>Avalonia's native Wayland backend is experimental, so it is opt-in. Takes effect on restart.</summary>
    public bool NativeWayland { get; set; }

    /// <summary>The AppImage's "add to the applications menu" prompt was closed: the options menu still offers it.</summary>
    public bool DesktopEntryDismissed { get; set; }

    /// <summary>
    /// Git LFS images up to this size are downloaded when their diff is shown, if they are not in the
    /// local store (old versions usually are not: git-lfs fetches what a checkout needs). 0: only on request.
    /// </summary>
    public int LfsAutoDownloadMegabytes { get; set; } = 10;

    /// <summary>
    /// The updater's state (CheeseSolutions.Updater): checks on start, the nightly setting, a skipped version and the
    /// notes for What's new. Up to 0.10 these were top-level fields (<see cref="SettingsStore.Load"/> moves them).
    /// </summary>
    public UpdateSettings Updates { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>The old Tauri app's <c>state.json</c> (<c>src-tauri/src/state/mod.rs</c> at commit 5764ed0), read once to carry its settings over.</summary>
internal sealed record LegacyAppState(
    [property: JsonPropertyName("open_repos")] List<string>? OpenRepos,
    [property: JsonPropertyName("active_index")] int? ActiveIndex,
    [property: JsonPropertyName("last_parent_folder")] string? LastParentFolder,
    [property: JsonPropertyName("theme")] string? Theme,
    [property: JsonPropertyName("preferred_merge_tool")] string? PreferredMergeTool)
{
    /// <summary>
    /// Tauri's <c>app_config_dir()</c> for <c>com.cheesegit.desktop</c>. .NET's ApplicationData is
    /// <c>~/.config</c> on macOS too, so the Library folder is spelled out there.
    /// </summary>
    public static string DefaultDirectory => OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "com.cheesegit.desktop")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "com.cheesegit.desktop");

    /// <summary>
    /// The old app's open tabs, theme, last folder and merge tool. Its skipped version is left behind (a version
    /// of the old app), and so are tabs whose folder is gone, which would only open as errors.
    /// </summary>
    public static AppSettings? TryMigrate(string directory)
    {
        LegacyAppState? old;
        try
        {
            var file = Path.Combine(directory, "state.json");
            if (!File.Exists(file)) return null;
            old = JsonSerializer.Deserialize(File.ReadAllText(file), LegacyJsonContext.Default.LegacyAppState);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
        if (old is null) return null;
        var settings = new AppSettings();
        var repos = old.OpenRepos ?? [];
        var active = old.ActiveIndex is { } i && i >= 0 && i < repos.Count ? repos[i] : null;
        settings.OpenRepositories = repos.Where(Directory.Exists).ToList();
        settings.ActiveIndex = active is null ? 0 : Math.Max(0, settings.OpenRepositories.IndexOf(active));
        settings.LastParentFolder = old.LastParentFolder is { } folder && Directory.Exists(folder) ? folder : null;
        settings.Theme = old.Theme switch
        {
            "light" => "Light",
            "dark" => "Dark",
            "high-contrast" => "High contrast",
            _ => "System",
        };
        settings.PreferredMergeTool = old.PreferredMergeTool;
        return settings;
    }
}

[JsonSerializable(typeof(LegacyAppState))]
internal sealed partial class LegacyJsonContext : JsonSerializerContext;

/// <summary>
/// Loads and saves <see cref="AppSettings"/> as JSON in the suite's config folder (CheeseSolutions.Platform:
/// <c>CheeseHub/CheeseGit</c>). Settings in CheeseGit's earlier folder are moved there once
/// (<see cref="MoveFromEarlierFolder"/>); without a settings file, the old app's <c>state.json</c> is carried over once
/// (<see cref="LegacyAppState"/>). <c>CHEESEGIT_CONFIG_DIR</c> overrides the folder (and skips both), and a read-only
/// store (snapshot runs, tests) never writes.
/// </summary>
public sealed class SettingsStore
{
    private readonly JsonSettingsStore<AppSettings> _store;

    private SettingsStore(JsonSettingsStore<AppSettings> store) => _store = store;

    public AppSettings Settings => _store.Settings;

    /// <summary>Why the settings file could not be read (it was set aside as <c>settings.json.broken</c>); for the log.</summary>
    public string? LoadProblem => _store.LoadProblem;

    private static string? ConfigOverride =>
        Environment.GetEnvironmentVariable("CHEESEGIT_CONFIG_DIR") is { Length: > 0 } dir ? dir : null;

    public static string DefaultDirectory => ConfigOverride ?? AppPaths.For(CheeseApp.Name).Config;

    /// <summary>CheeseGit's folder up to 0.9: <c>%APPDATA%\CheeseGit</c>, <c>~/.config/CheeseGit</c>.</summary>
    public static string EarlierDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), CheeseApp.Name);

    /// <summary>
    /// <c>CHEESEGIT_CONFIG_DIR</c>, <c>CHEESEGIT_HOME</c> or <c>CHEESEHUB_HOME</c> points elsewhere (a test run): the
    /// earlier folders are the user's real ones, so nothing is moved or carried over from them.
    /// </summary>
    private static bool Isolated => ConfigOverride is not null || AppPaths.IsRedirected(CheeseApp.Name);

    /// <summary>The old app's folder to migrate from; none in an isolated run.</summary>
    public static string? DefaultLegacyDirectory => Isolated ? null : LegacyAppState.DefaultDirectory;

    /// <summary>
    /// Moves <see cref="EarlierDirectory"/> to <see cref="DefaultDirectory"/> once, when the new folder does not exist yet
    /// (config-paths standard). Returns a line for the log, or null when there was nothing to do.
    /// </summary>
    public static string? MoveFromEarlierFolder() =>
        Isolated ? null : FolderMove.MoveOnce(EarlierDirectory, DefaultDirectory).Note;

    public static SettingsStore Load(string directory, bool readOnly = false, string? legacyDirectory = null)
    {
        var path = Path.Combine(directory, "settings.json");
        if (!readOnly && legacyDirectory is not null && !File.Exists(path) && LegacyAppState.TryMigrate(legacyDirectory) is { } migrated)
        {
            InMemory(migrated).SaveTo(path);
        }
        var store = new SettingsStore(JsonSettingsStore.Load(path, SettingsJsonContext.Default.AppSettings, readOnly, MoveUpdateFields));
        // Written at once, so a migration runs a single time even if the app closes before changing anything.
        if (store._store.IsNew) store.Save();
        return store;
    }

    /// <summary>CheeseGit up to 0.10 kept the updater's fields at the top level, What's new under its own names.</summary>
    internal static bool MoveUpdateFields(System.Text.Json.Nodes.JsonObject root) =>
        UpdateSettings.MoveFromTopLevel(root, nameof(AppSettings.Updates), oldNames: new Dictionary<string, string>
        {
            [nameof(UpdateSettings.PendingNotes)] = "PendingChangelog",
            [nameof(UpdateSettings.PendingNotesVersion)] = "PendingChangelogVersion",
        });

    private void SaveTo(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(Settings, SettingsJsonContext.Default.AppSettings));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The defaults then; the old app's settings are a convenience.
        }
    }

    /// <summary>In-memory settings that are never written (snapshot runs and UI tests).</summary>
    public static SettingsStore InMemory(AppSettings? settings = null) =>
        new(JsonSettingsStore.InMemory(SettingsJsonContext.Default.AppSettings, settings ?? new AppSettings()));

    /// <summary>Losing a setting is better than crashing: a failed write is ignored.</summary>
    public void Save() => _store.Save();
}
