using System.Text;
using CheeseGit.Core.Diff;
using CheeseGit.Core.Repository;

namespace CheeseGit.Core.Tests;

/// <summary>
/// The unchanged lines a diff leaves out, read back from the old blob: filling every gap must
/// give both whole files, numbered as git numbers them.
/// </summary>
public class DiffGapsTests
{
    private static string Lines(int from, int to, string prefix = "line") =>
        string.Concat(Enumerable.Range(from, to - from + 1).Select(i => $"{prefix} {i}\n"));

    /// <summary>Both sides of the whole file, from the hunks and the gaps between them, as (number, text) lists.</summary>
    private static (List<(int, string)> Old, List<(int, string)> New) Fill(FileDiff diff, ContextSource context)
    {
        var old = new List<(int, string)>();
        var @new = new List<(int, string)>();
        var gaps = DiffGaps.Compute(diff, context.Lines.Count);
        for (var h = 0; h <= diff.Hunks.Count; h++)
        {
            foreach (var gap in gaps.Where(g => g.Before == h))
            {
                for (var n = gap.OldStart; n <= gap.OldEnd; n++)
                {
                    var text = Encoding.UTF8.GetString(context.Lines[n - 1]).TrimEnd('\r');
                    old.Add((n, text));
                    @new.Add((gap.NewLine(n), text));
                }
            }
            if (h == diff.Hunks.Count) break;
            foreach (var line in diff.Hunks[h].Lines)
            {
                if (line.Kind != DiffLineKind.Addition) old.Add((line.OldLine, line.Text));
                if (line.Kind != DiffLineKind.Deletion) @new.Add((line.NewLine, line.Text));
            }
        }
        return (old, @new);
    }

    private static List<(int, string)> Numbered(string content) =>
        content.Split('\n').Select(l => l.TrimEnd('\r')).SkipLast(content.EndsWith('\n') ? 1 : 0).Select((l, i) => (i + 1, l)).ToList();

    private static async Task AssertFills(GitRepository git, FileDiff diff, string oldContent, string newContent)
    {
        var context = await git.ReadContextAsync(diff);
        Assert.NotNull(context);
        Assert.Equal(diff.OldBlob, context.Blob);
        var (old, @new) = Fill(diff, context);
        Assert.Equal(Numbered(oldContent), old);
        Assert.Equal(Numbered(newContent), @new);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("10")]
    public async Task Filling_every_gap_gives_both_files_in_every_area(string? contextLines)
    {
        using var repo = TempRepo.Init();
        if (contextLines is not null)
        {
            repo.Raw("config", "diff.context", contextLines);
            repo.Raw("config", "diff.interHunkContext", "2");
        }
        var v1 = Lines(1, 100);
        var v2 = v1.Replace("line 10\n", "ten\n").Replace("line 40\nline 41\n", "").Replace("line 70\n", "line 70\nnew A\nnew B\n");
        var v3 = v2.Replace("line 90\n", "ninety\n");
        repo.Write("f.txt", v1);
        repo.CommitAll("v1");
        repo.Write("f.txt", v2);
        repo.Raw("add", "f.txt");
        repo.Write("f.txt", v3);
        using var git = await repo.OpenAsync();

        await AssertFills(git, await git.DiffFileAsync("f.txt", DiffArea.Staged, TestContext.Current.CancellationToken), v1, v2);
        await AssertFills(git, await git.DiffFileAsync("f.txt", DiffArea.Unstaged, TestContext.Current.CancellationToken), v2, v3);

        repo.Raw("commit", "-qm", "v2");
        await AssertFills(git, await git.DiffCommitFileAsync(Git.Oid.ParseHex(repo.Head()), "f.txt", TestContext.Current.CancellationToken), v1, v2);

        repo.Raw("stash");
        await AssertFills(git, await git.DiffStashFileAsync(0, "f.txt", TestContext.Current.CancellationToken), v2, v3);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("3")]
    public async Task Changes_at_the_edges_leave_no_gap_there(string contextLines)
    {
        using var repo = TempRepo.Init();
        repo.Raw("config", "diff.context", contextLines);
        var v1 = Lines(1, 30);
        var v2 = "first\n" + Lines(2, 29) + "last\n";
        repo.Write("f.txt", v1);
        repo.CommitAll("v1");
        repo.Write("f.txt", v2);
        using var git = await repo.OpenAsync();

        var diff = await git.DiffFileAsync("f.txt", DiffArea.Unstaged, TestContext.Current.CancellationToken);
        await AssertFills(git, diff, v1, v2);
        var gaps = DiffGaps.Compute(diff, 30);
        Assert.Equal([1], gaps.Select(g => g.Before)); // Only between the two hunks.
    }

    [Fact]
    public async Task Insertions_at_the_top_and_bottom_with_no_context()
    {
        using var repo = TempRepo.Init();
        repo.Raw("config", "diff.context", "0");
        var v1 = Lines(1, 20);
        var v2 = "top\n" + v1 + "bottom\n";
        repo.Write("f.txt", v1);
        repo.CommitAll("v1");
        repo.Write("f.txt", v2);
        using var git = await repo.OpenAsync();

        var diff = await git.DiffFileAsync("f.txt", DiffArea.Unstaged, TestContext.Current.CancellationToken);
        Assert.All(diff.Hunks, h => Assert.Equal(0, h.OldCount));
        await AssertFills(git, diff, v1, v2);
    }

    [Fact]
    public async Task A_trailing_gap_keeps_a_missing_final_newline_and_CRLF()
    {
        using var repo = TempRepo.Init();
        var v1 = "a\r\nb\r\n" + string.Concat(Enumerable.Range(1, 20).Select(i => $"x{i}\r\n")) + "end";
        var v2 = "A\r\n" + v1[3..];
        repo.Write("f.txt", v1);
        repo.CommitAll("v1");
        repo.Write("f.txt", v2);
        using var git = await repo.OpenAsync();

        var diff = await git.DiffFileAsync("f.txt", DiffArea.Unstaged, TestContext.Current.CancellationToken);
        var context = await git.ReadContextAsync(diff, TestContext.Current.CancellationToken);
        Assert.True(context!.LastLineHasNoNewline);
        Assert.Equal("end"u8.ToArray(), context.Lines[^1]);
        await AssertFills(git, diff, v1, v2);
    }

    [Fact]
    public async Task Added_untracked_binary_and_submodule_diffs_have_no_context()
    {
        using var repo = TempRepo.Init();
        using var sub = TempRepo.WithCommit();
        repo.Write("bin.dat", [0, 1, 2]);
        repo.Write("added.txt", "a\n");
        repo.CommitAll("v1");
        repo.Raw("-c", "protocol.file.allow=always", "submodule", "add", "-q", sub.Path, "sub");
        repo.Raw("commit", "-qm", "sub");
        repo.Write("bin.dat", [0, 1, 3]);
        repo.Write("added2.txt", "b\n");
        repo.Raw("add", "added2.txt");
        repo.Write("untracked.txt", "c\n");
        sub.CommitFile("more.txt", "more\n", "more");
        repo.Raw("-C", "sub", "pull", "-q");
        using var git = await repo.OpenAsync();

        Assert.Null(await git.ReadContextAsync(await git.DiffFileAsync("bin.dat", DiffArea.Unstaged, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken));
        Assert.Null(await git.ReadContextAsync(await git.DiffFileAsync("added2.txt", DiffArea.Staged, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken));
        Assert.Null(await git.ReadContextAsync(await git.DiffFileAsync("untracked.txt", DiffArea.Unstaged, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken));
        Assert.Null(await git.ReadContextAsync(await git.DiffFileAsync("sub", DiffArea.Unstaged, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_deleted_file_is_one_hunk_without_gaps()
    {
        using var repo = TempRepo.Init();
        repo.Write("f.txt", Lines(1, 30));
        repo.CommitAll("v1");
        repo.Delete("f.txt");
        using var git = await repo.OpenAsync();

        var diff = await git.DiffFileAsync("f.txt", DiffArea.Unstaged, TestContext.Current.CancellationToken);
        var context = await git.ReadContextAsync(diff, TestContext.Current.CancellationToken);
        Assert.Empty(DiffGaps.Compute(diff, context!.Lines.Count));
    }
}
