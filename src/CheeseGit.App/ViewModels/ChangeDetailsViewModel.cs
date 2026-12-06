using CheeseGit.Core.Diff;
using CheeseGit.Core.Git;
using CheeseGit.Core.Repository;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CheeseGit.App.ViewModels;

/// <summary>
/// The files of one change set (a commit in the history, a stash entry) with their stats, and the
/// diff of the selected file: the right-hand panel of the History and Stash tabs (old app's
/// CommitDiffPanel and StashDiffPanel, which were the same layout).
/// </summary>
public sealed partial class ChangeDetailsViewModel(RepoTabViewModel tab, DiffViewModel diff, string noSubjectText) : ObservableObject
{
    private int _version;
    private Func<GitRepository, GitPath, Task<FileDiff>>? _diffOf;
    private object? _subject;

    public DiffViewModel Diff { get; } = diff;

    /// <summary>"Select a commit to view its changes."</summary>
    public string NoSubjectText { get; } = noSubjectText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoSubject))]
    public partial bool HasSubject { get; private set; }

    public bool ShowNoSubject => !HasSubject;

    public BulkObservableCollection<FileRow> Files { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoFiles))]
    public partial bool FilesLoading { get; private set; }

    [ObservableProperty]
    public partial double AdditionsWidth { get; private set; }

    [ObservableProperty]
    public partial double DeletionsWidth { get; private set; }

    public bool ShowNoFiles => HasSubject && !FilesLoading && Files.Count == 0;

    /// <summary>
    /// Shows <paramref name="key"/>'s files (listed by <paramref name="read"/>); a selected file's
    /// diff comes from <paramref name="diffOf"/>. Loading the same subject again keeps the selection.
    /// </summary>
    public async void Load(object key, string label, Func<GitRepository, Task<CommitFileChanges>> read, Func<GitRepository, GitPath, Task<FileDiff>> diffOf)
    {
        if (Equals(key, _subject) && HasSubject) return;
        var version = ++_version;
        _subject = key;
        _diffOf = diffOf;
        HasSubject = true;
        FilesLoading = true;
        Files.ReplaceAll([]);
        Diff.Clear();
        var changes = await tab.ReadAsync(label, read);
        if (version != _version) return;
        FilesLoading = false;
        if (changes is null)
        {
            OnPropertyChanged(nameof(ShowNoFiles));
            return;
        }

        var stats = changes.Stats.GroupBy(s => s.Path).ToDictionary(g => g.Key, g => g.Last());
        var rows = changes.Files.Select(f => new FileRow(f, DiffArea.Staged) { Stats = f.IsLfs ? null : stats.GetValueOrDefault(f.Path) }).ToList();
        AdditionsWidth = StatWidth(rows.Max(r => (int?)r.AdditionsText.Length) ?? 0);
        DeletionsWidth = StatWidth(rows.Max(r => (int?)r.DeletionsText.Length) ?? 0);
        Files.ReplaceAll(rows);
        OnPropertyChanged(nameof(ShowNoFiles));
    }

    public void Clear()
    {
        _version++;
        _subject = null;
        _diffOf = null;
        HasSubject = false;
        FilesLoading = false;
        Files.ReplaceAll([]);
        OnPropertyChanged(nameof(ShowNoFiles));
        Diff.Clear();
    }

    // Matches the staging lists' stat columns: about 7 px per character at 12 px.
    private static double StatWidth(int chars) => chars == 0 ? 0 : chars * 7 + 2;

    [RelayCommand]
    private Task CopyPath(FileRow file) => file.CopyPathAsync(tab.Shell);

    [RelayCommand]
    private Task CopyName(FileRow file) => file.CopyNameAsync(tab.Shell);

    public void SelectFile(FileRow file)
    {
        if (_diffOf is not { } diffOf) return;
        foreach (var f in Files) f.IsCurrent = f == file;
        Diff.ShowLoaded(file.Path, file.DisplayPath, repo => diffOf(repo, file.Path));
    }

    /// <summary>Up/Down in the file list.</summary>
    public FileRow? MoveFile(int delta)
    {
        if (Files.Count == 0) return null;
        var current = Files.IndexOf(Files.FirstOrDefault(f => f.IsCurrent)!);
        var file = Files[current < 0 ? 0 : Math.Clamp(current + delta, 0, Files.Count - 1)];
        SelectFile(file);
        return file;
    }
}
