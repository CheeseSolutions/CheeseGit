using Avalonia;
using Avalonia.Headless.XUnit;
using CheeseGit.App.Services;
using CheeseGit.App.ViewModels;
using CheeseGit.Core.Git;

namespace CheeseGit.App.Tests;

/// <summary>
/// The suite's update banner (CheeseSolutions.Avalonia) in CheeseGit, against a fake release source: the settings it
/// keeps, results as alerts, and What's new as a dialog.
/// </summary>
public sealed class UpdaterTests
{
    private static CannedUpdateService FakeUpdates(UpdateMode mode = UpdateMode.InApp) =>
        new(mode, new AvailableUpdate("1.2.0", "- New things", "https://example.invalid/1.2.0"));

    private static MainViewModel CreateMain(IUpdateService updates, AppSettings? settings = null) =>
        new(SettingsStore.InMemory(settings), ((App)Application.Current!).Themes, new GitRunner(), "1.1.0", updates);

    [AvaloniaFact]
    public async Task StartupCheckOffersANewerVersion()
    {
        var fake = FakeUpdates();
        using var main = CreateMain(fake);
        await main.Updater.CheckOnStartAsync();
        Assert.True(main.Updater.ShowBanner);
        Assert.Equal("CheeseGit 1.2.0 is available", main.Updater.BannerText);
        Assert.True(main.Updater.IsInApp);
    }

    [AvaloniaFact]
    public async Task StartupCheckRespectsTheSettingAndTheSkippedVersion()
    {
        var off = FakeUpdates();
        using (var main = CreateMain(off, new AppSettings { Updates = new() { CheckForUpdates = false } }))
        {
            await main.Updater.CheckOnStartAsync();
            Assert.Empty(off.Calls);
        }

        var skipped = FakeUpdates();
        using (var main = CreateMain(skipped, new AppSettings { Updates = new() { SkippedVersion = "1.2.0" } }))
        {
            await main.Updater.CheckOnStartAsync();
            Assert.False(main.Updater.ShowBanner);
            // A manual check still offers it: the user asked.
            await main.Updater.CheckNowCommand.ExecuteAsync();
            Assert.True(main.Updater.ShowBanner);
        }
    }

    [AvaloniaFact]
    public async Task StartupFailureIsSilentButAManualOneIsReported()
    {
        var fake = With(FakeUpdates(), u => u.CheckFails = new HttpRequestException("offline"));
        using var main = CreateMain(fake);
        await main.Updater.CheckOnStartAsync();
        AppHarness.NoAlerts(main);
        await main.Updater.CheckNowCommand.ExecuteAsync();
        var alert = Assert.Single(main.Alerts);
        Assert.True(alert.IsError);
        Assert.Contains("offline", alert.Message);
    }

    [AvaloniaFact]
    public async Task ManualCheckSaysUpToDate()
    {
        using var main = CreateMain(With(FakeUpdates(), u => u.Latest = null));
        await main.Updater.CheckNowCommand.ExecuteAsync();
        Assert.False(main.Updater.ShowBanner);
        Assert.Equal("CheeseGit 1.1.0 is up to date.", Assert.Single(main.Alerts).Message);
    }

    [AvaloniaFact]
    public async Task UpdateNowDownloadsKeepsTheNotesAndRestarts()
    {
        var fake = FakeUpdates();
        using var main = CreateMain(fake);
        await main.Updater.CheckNowCommand.ExecuteAsync();
        await main.Updater.RestartNowCommand.ExecuteAsync();
        Assert.Equal(["check", "download 1.2.0", "restart 1.2.0"], fake.Calls);
        Assert.Equal("1.2.0", main.Settings.Updates.PendingNotesVersion);
        Assert.Equal("- New things", main.Settings.Updates.PendingNotes);
    }

    [AvaloniaFact]
    public async Task OnExitHandsTheUpdateToVelopackAndHidesTheBanner()
    {
        var fake = FakeUpdates();
        using var main = CreateMain(fake);
        await main.Updater.CheckNowCommand.ExecuteAsync();
        await main.Updater.WhenIQuitCommand.ExecuteAsync();
        Assert.Equal(["check", "download 1.2.0", "on-exit 1.2.0"], fake.Calls);
        Assert.False(main.Updater.ShowBanner);
        Assert.True(main.Updater.ReadyOnExit);
        Assert.Contains("when you quit", Assert.Single(main.Alerts).Message);
        // Checking again does not offer what is already waiting.
        await main.Updater.CheckNowCommand.ExecuteAsync();
        Assert.False(main.Updater.ShowBanner);
    }

    [AvaloniaFact]
    public async Task AFailedDownloadKeepsTheBannerAndReports()
    {
        var fake = With(FakeUpdates(), u => u.DownloadFails = new IOException("disk full"));
        using var main = CreateMain(fake);
        await main.Updater.CheckNowCommand.ExecuteAsync();
        await main.Updater.RestartNowCommand.ExecuteAsync();
        Assert.DoesNotContain(fake.Calls, c => c.StartsWith("restart"));
        Assert.True(main.Updater.ShowBanner);
        Assert.False(main.Updater.IsDownloading);
        Assert.Contains("disk full", Assert.Single(main.Alerts).Message);
        Assert.Null(main.Settings.Updates.PendingNotesVersion);
    }

    [AvaloniaFact]
    public async Task SkipRemembersTheVersionAndDismissDoesNot()
    {
        using var main = CreateMain(FakeUpdates());
        await main.Updater.CheckNowCommand.ExecuteAsync();
        main.Updater.DismissCommand.Execute(null);
        Assert.False(main.Updater.ShowBanner);
        Assert.Null(main.Settings.Updates.SkippedVersion);

        await main.Updater.CheckNowCommand.ExecuteAsync();
        main.Updater.SkipCommand.Execute(null);
        Assert.False(main.Updater.ShowBanner);
        Assert.Equal("1.2.0", main.Settings.Updates.SkippedVersion);
    }

    [AvaloniaFact]
    public async Task NoticeOnlyBuildsNeverDownload()
    {
        var fake = FakeUpdates(UpdateMode.NoticeOnly);
        using var main = CreateMain(fake);
        await main.Updater.CheckOnStartAsync();
        Assert.True(main.Updater.IsNoticeOnly);
        Assert.False(main.Updater.IsInApp);
        await main.Updater.RestartNowCommand.ExecuteAsync();
        Assert.Equal(["check"], fake.Calls);
    }

    [AvaloniaFact]
    public async Task UninstalledCopiesNeverCheck()
    {
        var fake = FakeUpdates(UpdateMode.None);
        using var main = CreateMain(fake);
        await main.Updater.CheckOnStartAsync();
        Assert.False(main.Updater.CanCheck);
        Assert.False(main.Updater.CheckNowCommand.CanExecute(null));
        Assert.Empty(fake.Calls);
    }

    [AvaloniaFact]
    public void WhatsNewShowsOnceForTheInstalledVersion()
    {
        using var main = CreateMain(FakeUpdates(), new AppSettings { Updates = new() { PendingNotes = "- Fixes", PendingNotesVersion = "1.1.0" } });
        main.Updater.ShowWhatsNewIfUpdated();
        var dialog = Assert.IsType<WhatsNewDialogViewModel>(main.Dialog);
        Assert.Equal("What's new in 1.1.0", dialog.Updater.WhatsNewTitle);
        Assert.Equal("- Fixes", dialog.Updater.WhatsNew);
        Assert.Null(main.Settings.Updates.PendingNotesVersion);
    }

    [AvaloniaFact]
    public void WhatsNewWaitsForAnUpdateOnExitAndDropsStaleNotes()
    {
        using (var main = CreateMain(FakeUpdates(), new AppSettings { Updates = new() { PendingNotes = "- Later", PendingNotesVersion = "1.2.0" } }))
        {
            main.Updater.ShowWhatsNewIfUpdated();
            Assert.Null(main.Dialog);
            Assert.Equal("1.2.0", main.Settings.Updates.PendingNotesVersion);
        }
        using (var main = CreateMain(FakeUpdates(), new AppSettings { Updates = new() { PendingNotes = "- Old", PendingNotesVersion = "1.0.0" } }))
        {
            main.Updater.ShowWhatsNewIfUpdated();
            Assert.Null(main.Dialog);
            Assert.Null(main.Settings.Updates.PendingNotesVersion);
        }
    }

    [Theory]
    [InlineData("linux-x64-nightly", true)]
    [InlineData("win-arm64-nightly", true)]
    [InlineData("linux-x64", false)]
    [InlineData("osx-arm64", false)]
    [InlineData(null, false)]
    public void Only_a_nightly_channel_looks_at_prereleases(string? channel, bool expected) =>
        Assert.Equal(expected, Versions.IsNightlyChannel(channel));

    [Theory]
    [InlineData("1.2.0", "1.1.9", 1)]
    [InlineData("v1.2.0", "1.2.0", 0)]
    [InlineData("1.10.0", "1.9.0", 1)]
    [InlineData("1.2.0-beta.1", "1.2.0", -1)]
    [InlineData("1.2.0-beta.2", "1.2.0-beta.1", 1)]
    [InlineData("1.2", "1.2.0", 0)]
    [InlineData("2", "1.9.9", 1)]
    [InlineData("1.2.0+abc", "1.2.0", 0)]
    [InlineData("nightly", "1.0.0", -1)]
    [InlineData("1.0.0", "dev build", 1)]
    public void CompareVersions(string a, string b, int expected) =>
        Assert.Equal(expected, Math.Sign(Versions.Compare(a, b)));

    [AvaloniaFact]
    public void Got_it_or_closing_the_dialog_ends_whats_new()
    {
        using var main = CreateMain(FakeUpdates(), new AppSettings { Updates = new() { PendingNotes = "- Fixes", PendingNotesVersion = "1.1.0" } });
        main.Updater.ShowWhatsNewIfUpdated();
        main.Updater.CloseWhatsNewCommand.Execute(null); // "Got it"
        Assert.Null(main.Dialog);

        using var again = CreateMain(FakeUpdates(), new AppSettings { Updates = new() { PendingNotes = "- Fixes", PendingNotesVersion = "1.1.0" } });
        again.Updater.ShowWhatsNewIfUpdated();
        Assert.IsType<WhatsNewDialogViewModel>(again.Dialog).Cancel(); // Esc, the backdrop
        Assert.False(again.Updater.WhatsNewOpen);
        Assert.Null(again.Dialog);
    }

    private static CannedUpdateService With(CannedUpdateService service, Action<CannedUpdateService> change)
    {
        change(service);
        return service;
    }
}
