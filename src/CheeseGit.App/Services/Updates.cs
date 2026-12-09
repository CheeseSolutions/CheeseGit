using CheeseSolutions.Updater;

namespace CheeseGit.App.Services;

/// <summary>CheeseGit's updater settings (CheeseSolutions.Updater; docs/release.md).</summary>
public static class AppUpdates
{
    public const string Repository = "CheeseSolutions/CheeseGit";

    public static UpdaterOptions Options(string currentVersion) => new("CheeseGit", Repository, currentVersion);

    /// <summary>Velopack in installed copies, the notice in distro builds (<c>-p:CheeseUpdater=false</c>), none otherwise.</summary>
    public static IUpdateService Create(string currentVersion, AppSettings settings) =>
        CheeseUpdates.Create(Options(currentVersion), settings.NightlyBuilds);
}

/// <summary>The updater's state in <see cref="AppSettings"/>; the field names predate the shared updater.</summary>
public sealed class SettingsUpdateState(SettingsStore store) : IUpdateState
{
    public bool CheckForUpdates
    {
        get => store.Settings.CheckForUpdates;
        set => store.Settings.CheckForUpdates = value;
    }

    public string? SkippedVersion
    {
        get => store.Settings.SkippedVersion;
        set => store.Settings.SkippedVersion = value;
    }

    public string? PendingNotes
    {
        get => store.Settings.PendingChangelog;
        set => store.Settings.PendingChangelog = value;
    }

    public string? PendingNotesVersion
    {
        get => store.Settings.PendingChangelogVersion;
        set => store.Settings.PendingChangelogVersion = value;
    }

    public bool? NightlyBuilds
    {
        get => store.Settings.NightlyBuilds;
        set => store.Settings.NightlyBuilds = value;
    }

    public void Save() => store.Save();
}

/// <summary>Snapshot runs (<c>CHEESEGIT_SNAPSHOT_DIALOG=update|update-notice</c>): a canned update, no network.</summary>
internal sealed class SnapshotUpdateService(UpdateMode mode) : IUpdateService
{
    public UpdateMode Mode => mode;

    public Task<AvailableUpdate?> CheckAsync(CancellationToken ct = default) =>
        Task.FromResult<AvailableUpdate?>(new AvailableUpdate("1.1.0", "- Updates", AppUpdates.Options("1.0.0").ReleasesPage));

    public Task DownloadAsync(AvailableUpdate update, Action<int> progress, CancellationToken ct = default) => Task.CompletedTask;

    public void ApplyAndRestart(AvailableUpdate update) { }

    public void ApplyOnExit(AvailableUpdate update) { }
}
