using CheeseSolutions.Platform;

namespace CheeseGit.App.Services;

/// <summary>CheeseGit's launcher entry for the suite's Platform helpers; the name and app id are the SDK's <see cref="CheeseApp"/>.</summary>
public static class AppIdentity
{
    /// <summary>
    /// The AppImage's launcher entry. The file name is the old app's, so registering replaces its entry instead of adding a
    /// second one; the app id up to 0.8.2 had its own icon file, removed when the entry is written again.
    /// </summary>
    public static DesktopEntryInfo DesktopEntry { get; } = new(
        CheeseApp.Id,
        "cheesegit.desktop",
        CheeseApp.Name,
        "Git client",
        "A git client for every desktop",
        "Development;RevisionControl;",
        "git;version control;commit;branch;")
    {
        FormerAppIds = ["io.github.LPeter1997.CheeseGit"],
    };
}
