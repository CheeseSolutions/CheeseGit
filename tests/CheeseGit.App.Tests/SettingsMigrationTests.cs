using CheeseGit.App.Services;

namespace CheeseGit.App.Tests;

/// <summary>The old app's <c>state.json</c> carries over once, into a new settings file (Phase 6).</summary>
public sealed class SettingsMigrationTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("cheesegit-settings-").FullName;

    private string Config => Path.Combine(_root, "CheeseGit");

    private string Legacy => Path.Combine(_root, "com.cheesegit.desktop");

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    private void WriteLegacy(string json)
    {
        Directory.CreateDirectory(Legacy);
        File.WriteAllText(Path.Combine(Legacy, "state.json"), json);
    }

    private static string Json(string s) => System.Text.Json.JsonSerializer.Serialize(s);

    [Fact]
    public void TabsThemeFolderAndMergeToolCarryOver()
    {
        var (a, b) = (Folder("a"), Folder("b"));
        var gone = Path.Combine(_root, "gone");
        WriteLegacy($$"""
            {
              "open_repos": [{{Json(a)}}, {{Json(gone)}}, {{Json(b)}}],
              "active_index": 2,
              "last_parent_folder": {{Json(_root)}},
              "skipped_version": "0.9.0",
              "pending_changelog": "old notes",
              "dismiss_desktop_entry": true,
              "theme": "high-contrast",
              "preferred_merge_tool": "kdiff3"
            }
            """);
        var store = SettingsStore.Load(Config, legacyDirectory: Legacy);
        var s = store.Settings;
        Assert.Equal([a, b], s.OpenRepositories);
        Assert.Equal(1, s.ActiveIndex); // Still b, after the missing folder was dropped.
        Assert.Equal(_root, s.LastParentFolder);
        Assert.Equal("High contrast", s.Theme);
        Assert.Equal("kdiff3", s.PreferredMergeTool);
        Assert.Null(s.SkippedVersion);
        Assert.Null(s.PendingChangelog);
        Assert.True(File.Exists(Path.Combine(Config, "settings.json")));
    }

    [Fact]
    public void MigratesOnlyOnce()
    {
        var a = Folder("a");
        WriteLegacy($$"""{ "open_repos": [{{Json(a)}}], "theme": "light" }""");
        var first = SettingsStore.Load(Config, legacyDirectory: Legacy);
        Assert.Equal("Light", first.Settings.Theme);
        first.Settings.Theme = "Dark";
        first.Settings.OpenRepositories.Clear();
        first.Save();

        var second = SettingsStore.Load(Config, legacyDirectory: Legacy);
        Assert.Equal("Dark", second.Settings.Theme);
        Assert.Empty(second.Settings.OpenRepositories);
    }

    [Fact]
    public void ExistingSettingsWin()
    {
        Directory.CreateDirectory(Config);
        File.WriteAllText(Path.Combine(Config, "settings.json"), """{ "Theme": "Dark" }""");
        WriteLegacy("""{ "theme": "light" }""");
        Assert.Equal("Dark", SettingsStore.Load(Config, legacyDirectory: Legacy).Settings.Theme);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{ "open_repos": 5 }""")]
    [InlineData("null")]
    public void ABrokenStateFileGivesDefaults(string json)
    {
        WriteLegacy(json);
        var s = SettingsStore.Load(Config, legacyDirectory: Legacy).Settings;
        Assert.Empty(s.OpenRepositories);
        Assert.Equal("System", s.Theme);
    }

    [Theory]
    [InlineData("system", "System")]
    [InlineData("dark", "Dark")]
    [InlineData("sepia", "System")]
    public void ThemeNames(string old, string expected)
    {
        WriteLegacy($$"""{ "theme": {{Json(old)}}, "active_index": -1 }""");
        Assert.Equal(expected, SettingsStore.Load(Config, legacyDirectory: Legacy).Settings.Theme);
    }

    [Fact]
    public void NoLegacyFolderGivesDefaults()
    {
        var s = SettingsStore.Load(Config, legacyDirectory: Legacy).Settings;
        Assert.Empty(s.OpenRepositories);
        Assert.Equal("System", s.Theme);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
