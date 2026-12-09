using CheeseSolutions.Platform;

namespace CheeseGit.App.Services;

/// <summary>CheeseGit's names for the suite's Platform helpers.</summary>
public static class AppIdentity
{
    public const string Name = "CheeseGit";

    /// <summary>The app id of the Linux packages (Flatpak, metainfo, desktop files) and the windows' WM_CLASS / app id.</summary>
    public const string AppId = "io.github.CheeseSolutions.CheeseGit";

    /// <summary>
    /// The AppImage's launcher entry. The file name is the old app's, so registering replaces its entry instead of adding a
    /// second one; the app id up to 0.8.2 had its own icon file, removed when the entry is written again.
    /// </summary>
    public static DesktopEntryInfo DesktopEntry { get; } = new(
        AppId,
        "cheesegit.desktop",
        Name,
        "Git client",
        "A git client for every desktop",
        "Development;RevisionControl;",
        "git;version control;commit;branch;")
    {
        FormerAppIds = ["io.github.LPeter1997.CheeseGit"],
    };
}
