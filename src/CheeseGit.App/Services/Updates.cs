using CheeseSolutions.Updater;

namespace CheeseGit.App.Services;

/// <summary>CheeseGit's updater settings (CheeseSolutions.Updater; docs/release.md).</summary>
public static class AppUpdates
{
    public static UpdaterOptions Options(string currentVersion) => new(CheeseApp.Name, CheeseApp.Repository, currentVersion);

    /// <summary>Velopack in installed copies, the notice in distro builds (<c>-p:CheeseUpdater=false</c>), none otherwise.</summary>
    public static IUpdateService Create(string currentVersion, AppSettings settings) =>
        CheeseUpdates.Create(Options(currentVersion), settings.Updates.NightlyBuilds);

    /// <summary>Snapshot runs (<c>CHEESEGIT_SNAPSHOT_DIALOG=update|update-notice</c>): a canned update, no network.</summary>
    public static IUpdateService Snapshot(UpdateMode mode) =>
        new CannedUpdateService(mode, new AvailableUpdate("1.1.0", "- Updates", Options("1.0.0").ReleasesPage));
}
