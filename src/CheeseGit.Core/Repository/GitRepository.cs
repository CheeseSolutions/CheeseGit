using System.Collections.Concurrent;
using System.Text;
using CheeseGit.Core.Git;

namespace CheeseGit.Core.Repository;

/// <summary>
/// One repository's git operations. Stateless apart from caches: every query
/// asks git, every mutation runs git, and outcomes are decided from exit
/// codes and repository state. Ordering and refresh are the job of
/// <see cref="RepositorySession"/>; this class is safe to call concurrently
/// for reads, but mutations must be serialized by the caller.
/// </summary>
public sealed partial class GitRepository : IDisposable
{
    private readonly ConcurrentDictionary<string, string> _gitPaths = new(StringComparer.Ordinal);
    private readonly Lazy<CatFileProcess> _catFile;

    private GitRepository(GitRunner git, GitVersion version, string root, string gitDir, string commonDir)
    {
        Git = git;
        Version = version;
        Root = root;
        GitDir = gitDir;
        CommonDir = commonDir;
        _catFile = new Lazy<CatFileProcess>(() => new CatFileProcess(git, root), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public GitRunner Git { get; }

    public GitVersion Version { get; }

    /// <summary>Absolute path of the working tree root.</summary>
    public string Root { get; }

    /// <summary>Absolute git dir of this worktree (not necessarily "&lt;root&gt;/.git").</summary>
    public string GitDir { get; }

    /// <summary>Absolute shared git dir (differs from <see cref="GitDir"/> in linked worktrees).</summary>
    public string CommonDir { get; }

    /// <summary>The folder name, for display.</summary>
    public string Name => Path.GetFileName(Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

    internal CatFileProcess CatFile => _catFile.Value;

    /// <summary>
    /// Opens the repository containing <paramref name="path"/> (any directory
    /// inside the working tree resolves to its root).
    /// </summary>
    public static async Task<GitRepository> OpenAsync(string path, GitRunner? git = null, CancellationToken ct = default)
    {
        git ??= new GitRunner();
        if (!Directory.Exists(path)) throw new GitOperationException(GitErrorCode.NotFound, $"'{path}' does not exist.");
        var version = await GitVersion.DetectAsync(git, path, ct);
        if (version.CompareTo(GitVersion.Minimum) < 0)
        {
            throw new GitOperationException(GitErrorCode.UnsupportedGitVersion, $"git {version} is too old; CheeseGit needs git {GitVersion.Minimum} or newer.");
        }

        var bare = await git.RunAsync(path, ["rev-parse", "--is-bare-repository"], ct: ct);
        if (!bare.Success) throw new GitOperationException(GitErrorCode.NotARepository, $"'{path}' is not a git repository.");
        if (bare.StdoutText.Trim() == "true") throw new GitOperationException(GitErrorCode.BareRepository, $"'{path}' is a bare repository, which has no working tree.");

        // --show-toplevel fails inside the git dir itself ("must be run in a work tree").
        var result = await git.RunAsync(path, ["rev-parse", "--path-format=absolute", "--show-toplevel", "--git-dir", "--git-common-dir"], ct: ct);
        var lines = result.StdoutText.Split('\n');
        if (!result.Success || lines.Length < 3) throw new GitOperationException(GitErrorCode.NotARepository, $"'{path}' is not inside a working tree.");
        return new GitRepository(git, version, Path.GetFullPath(lines[0]), Path.GetFullPath(lines[1]), Path.GetFullPath(lines[2]));
    }

    /// <summary>Creates a repository at <paramref name="path"/> (creating the directory if needed) and opens it.</summary>
    public static async Task<GitRepository> InitAsync(string path, GitRunner? git = null, CancellationToken ct = default)
    {
        git ??= new GitRunner();
        Directory.CreateDirectory(path);
        await git.RunCheckedAsync("Initialize repository", path, ["init", "-q"], GitAccess.Write, ct: ct);
        return await OpenAsync(path, git, ct);
    }

    /// <summary>
    /// Clones <paramref name="url"/> into a new folder under <paramref name="parentFolder"/>
    /// named after the repository (as git would name it), and opens it.
    /// </summary>
    /// <param name="progress">
    /// Gets git's progress meter, line by line, on a background thread: the server's phases,
    /// "Receiving objects", "Resolving deltas" and the checkout's "Updating files". A large clone
    /// takes minutes (issue #43: 168 s, all of it in git), and without a meter it looks hung.
    /// </param>
    public static async Task<GitRepository> CloneAsync(string url, string parentFolder, GitRunner? git = null, IProgress<GitProgress>? progress = null, CancellationToken ct = default)
    {
        git ??= new GitRunner();
        var target = Path.Combine(parentFolder, DirectoryNameForUrl(url));
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
        {
            throw new GitOperationException(GitErrorCode.InvalidName, $"'{target}' already exists and is not empty.");
        }
        // -q would also silence the checkout's meter, which --progress does not bring back.
        string[] verbosity = progress is null ? ["-q"] : ["--progress"];
        await git.RunCheckedAsync("Clone repository", parentFolder, ["clone", .. verbosity, "--end-of-options", url, target], GitAccess.Write,
            stderrLine: progress is null ? null : line => progress.Report(GitProgress.Parse(line)), ct: ct);
        return await OpenAsync(target, git, ct);
    }

    /// <summary>The folder name git would pick: last path segment without ".git" (and without a trailing ":" port part).</summary>
    public static string DirectoryNameForUrl(string url)
    {
        var trimmed = url.TrimEnd('/', '\\');
        if (trimmed.EndsWith("/.git", StringComparison.Ordinal)) trimmed = trimmed[..^5];
        var name = trimmed[(trimmed.LastIndexOfAny(['/', '\\', ':']) + 1)..];
        if (name.EndsWith(".git", StringComparison.Ordinal)) name = name[..^4];
        if (name.EndsWith(".bundle", StringComparison.Ordinal)) name = name[..^7];
        return name.Length == 0 ? "repository" : name;
    }

    /// <summary>
    /// Absolute path of a file in the git dir (<c>MERGE_HEAD</c>, <c>index</c>,
    /// <c>refs/...</c>), resolved by git so worktrees and submodules work.
    /// </summary>
    public async Task<string> GitPathAsync(string name, CancellationToken ct = default)
    {
        if (_gitPaths.TryGetValue(name, out var cached)) return cached;
        var result = await ReadAsync("Resolve git path", ["rev-parse", "--path-format=absolute", "--git-path", name], ct: ct);
        var resolved = Path.GetFullPath(result.StdoutText.TrimEnd('\n'));
        _gitPaths[name] = resolved;
        return resolved;
    }

    internal Task<GitResult> ReadAsync(string operation, IReadOnlyList<string> args, ReadOnlyMemory<byte> stdin = default, bool literalPathspecs = true, CancellationToken ct = default) =>
        Git.RunCheckedAsync(operation, Root, args, GitAccess.Read, stdin, literalPathspecs, ct: ct);

    internal Task<GitResult> WriteAsync(string operation, IReadOnlyList<string> args, ReadOnlyMemory<byte> stdin = default, bool literalPathspecs = true, IProgress<GitProgress>? progress = null, CancellationToken ct = default) =>
        Git.RunCheckedAsync(operation, Root, args, GitAccess.Write, stdin, literalPathspecs,
            progress is null ? null : line => progress.Report(GitProgress.Parse(line)), ct);

    internal Task<GitResult> TryReadAsync(IReadOnlyList<string> args, ReadOnlyMemory<byte> stdin = default, CancellationToken ct = default) =>
        Git.RunAsync(Root, args, GitAccess.Read, stdin, ct: ct);

    internal Task<GitResult> TryWriteAsync(IReadOnlyList<string> args, ReadOnlyMemory<byte> stdin = default, CancellationToken ct = default) =>
        Git.RunAsync(Root, args, GitAccess.Write, stdin, ct: ct);

    /// <summary>Resolves a revision to a commit id, or null if it does not exist.</summary>
    public async Task<Oid?> ResolveAsync(string revision, CancellationToken ct = default)
    {
        var result = await TryReadAsync(["rev-parse", "--verify", "--quiet", "--end-of-options", revision + "^{commit}"], ct: ct);
        return result.Success && Oid.TryParseHex(result.StdoutText.Trim(), out var oid) ? oid : null;
    }

    internal async Task<bool> RefExistsAsync(string fullName, CancellationToken ct) =>
        (await TryReadAsync(["show-ref", "--verify", "--quiet", fullName], ct: ct)).Success;

    /// <summary>Throws <see cref="GitOperationException"/> unless <paramref name="name"/> is a valid branch name.</summary>
    internal async Task ValidateBranchNameAsync(string name, CancellationToken ct)
    {
        if (name.StartsWith('-') || !(await TryReadAsync(["check-ref-format", "--branch", name], ct: ct)).Success)
        {
            throw new GitOperationException(GitErrorCode.InvalidName, $"'{name}' is not a valid branch name.");
        }
    }

    internal static void ValidateRemoteName(string name)
    {
        if (name.Length == 0 || name.StartsWith('-') || name.Any(char.IsControl))
        {
            throw new GitOperationException(GitErrorCode.InvalidName, $"'{name}' is not a valid remote name.");
        }
    }

    public void Dispose()
    {
        if (_catFile.IsValueCreated) _catFile.Value.Dispose();
    }

    /// <summary>Splits git output on a separator byte without allocating per record.</summary>
    internal ref struct Records(ReadOnlySpan<byte> text, byte separator)
    {
        private ReadOnlySpan<byte> _rest = text;

        public bool Next(out ReadOnlySpan<byte> record)
        {
            if (_rest.IsEmpty)
            {
                record = default;
                return false;
            }
            var at = _rest.IndexOf(separator);
            record = at < 0 ? _rest : _rest[..at];
            _rest = at < 0 ? [] : _rest[(at + 1)..];
            return true;
        }
    }

    internal static string Utf8(ReadOnlySpan<byte> bytes) => Encoding.UTF8.GetString(bytes);
}
