using System.Reflection;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using CheeseGit.App.Theming;
using CheeseGit.App.ViewModels;
using CheeseGit.Core.Git;
using CheeseSolutions.Avalonia;
using CheeseSolutions.Theme;

namespace CheeseGit.App;

public partial class App : Application
{
    public CheeseTheme Themes { get; private set; } = null!;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Themes = new CheeseTheme(this, SuiteAccent.Amber, Program.Store.Settings.Theme);
        Resources["MonoFont"] = Fonts.Mono;

    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var version = AppVersion();
            // Snapshots never touch the network.
            var updates = (Program.SnapshotPath, Program.SnapshotDialog) switch
            {
                (null, _) => Services.AppUpdates.Create(version, Program.Store.Settings),
                // A local update source makes the real updater testable without a window (docs/release.md).
                (_, "update-on-exit") when Services.AppUpdates.Options(version).SourceOverride is not null => Services.AppUpdates.Create(version, Program.Store.Settings),
                (_, "update") => new Services.SnapshotUpdateService(CheeseSolutions.Updater.UpdateMode.InApp),
                (_, "update-notice") => new Services.SnapshotUpdateService(CheeseSolutions.Updater.UpdateMode.NoticeOnly),
                _ => new CheeseSolutions.Updater.NoUpdateService(),
            };
            var vm = new MainViewModel(Program.Store, Themes, new GitRunner(), version, updates);
            // Only this app's own executable can be the helper (not "dotnet" running the dll).
            if (Environment.ProcessPath is { } exe && Path.GetFileNameWithoutExtension(exe).Equals("CheeseGit", StringComparison.OrdinalIgnoreCase))
            {
                vm.EnableAskpass(exe);
            }
            desktop.MainWindow = new MainWindow { DataContext = vm };
        }
        base.OnFrameworkInitializationCompleted();
    }

    internal static string AppVersion() =>
        typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "dev build";
}
