using CheeseGit.Core.Git;

namespace CheeseGit.Core.Repository;

/// <summary>
/// Turns file system events into targeted snapshot invalidations (docs/architecture.md, State and refresh).
/// The old app watched the whole tree, .git and node_modules included, and
/// refreshed everything on each event; running git touched .git/index, which
/// fired the watcher again: a self-sustaining refresh loop.
/// Here, git-dir events map to the snapshot parts they affect, and worktree
/// events are batched and dropped when .gitignore excludes them.
/// </summary>
internal sealed class RepositoryWatcher : IDisposable
{
    // Worktree batches larger than this skip ignore filtering and just
    // refresh status: one status call is cheaper than classifying them.
    private const int MaxFilteredBatch = 4096;

    private readonly GitRepository _repo;
    private readonly TimeSpan _debounce;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly IgnoreCache _ignores;
    private readonly Lock _gate = new();
    // Flushes can overlap when classification is slow; one at a time keeps
    // the ignore cache single-threaded.
    private readonly SemaphoreSlim _flushing = new(1, 1);
    private readonly HashSet<string> _pendingPaths = new(StringComparer.Ordinal);
    private SnapshotParts _pendingParts;
    private bool _pendingOverflow;
    private Timer? _timer;
    private bool _disposed;

    public RepositoryWatcher(GitRepository repo, TimeSpan debounce)
    {
        _repo = repo;
        _debounce = debounce;
        _ignores = new IgnoreCache(repo);
    }

    /// <summary>Raised on a thread-pool thread after each debounced batch.</summary>
    public event Action<SnapshotParts>? Invalidated;

    /// <summary>For tests: worktree events in a batch and how many survived ignore filtering.</summary>
    internal event Action<int, int>? WorktreeBatchProcessed;

    /// <summary>
    /// Starts watching. Returns false when the platform refuses (inotify
    /// limit, network file system), so the caller can fall back to polling.
    /// </summary>
    public bool Start()
    {
        try
        {
            Watch(_repo.GitDir, recursive: false, OnGitDirEvent);
            if (!SamePath(_repo.CommonDir, _repo.GitDir)) Watch(_repo.CommonDir, recursive: false, OnGitDirEvent);
            Watch(Path.Combine(_repo.CommonDir, "refs"), recursive: true, OnRefsEvent);
            // Dropping a stash that is not the newest only rewrites its reflog.
            var stashLogs = Path.Combine(_repo.CommonDir, "logs", "refs");
            if (Directory.Exists(stashLogs)) Watch(stashLogs, recursive: false, OnStashLogEvent);
            Watch(_repo.Root, recursive: true, OnWorktreeEvent);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            DisposeWatchers();
            return false;
        }
    }

    private void Watch(string directory, bool recursive, FileSystemEventHandler handler)
    {
        var watcher = new FileSystemWatcher(directory)
        {
            IncludeSubdirectories = recursive,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            InternalBufferSize = 64 * 1024,
        };
        watcher.Changed += handler;
        watcher.Created += handler;
        watcher.Deleted += handler;
        watcher.Renamed += (s, e) =>
        {
            handler(s, new FileSystemEventArgs(WatcherChangeTypes.Deleted, directory, e.OldName));
            handler(s, e);
        };
        // A buffer overflow loses events: refresh everything.
        watcher.Error += (_, _) => Overflow();
        _watchers.Add(watcher);
        watcher.EnableRaisingEvents = true;
    }

    private void OnGitDirEvent(object? sender, FileSystemEventArgs e)
    {
        var parts = ClassifyGitDirEntry(e.Name ?? "");
        if (parts != SnapshotParts.None) Queue(parts, null);
    }

    /// <summary>Which snapshot parts a change to a top-level git-dir entry affects.</summary>
    internal static SnapshotParts ClassifyGitDirEntry(string name) => name switch
    {
        "HEAD" => SnapshotParts.Head | SnapshotParts.Status,
        // The index holds staged changes and the conflict stages.
        "index" => SnapshotParts.Status | SnapshotParts.Operation,
        "packed-refs" => SnapshotParts.Refs | SnapshotParts.Head | SnapshotParts.Status,
        "config" => SnapshotParts.Remotes | SnapshotParts.Refs | SnapshotParts.Status,
        "MERGE_HEAD" or "REVERT_HEAD" or "CHERRY_PICK_HEAD" or "rebase-merge" or "rebase-apply" or GitRepository.StashStateFile
            => SnapshotParts.Operation | SnapshotParts.Status,
        // Lock files, ORIG_HEAD, FETCH_HEAD, logs, objects: nothing visible.
        _ => SnapshotParts.None,
    };

    private void OnRefsEvent(object? sender, FileSystemEventArgs e)
    {
        var name = (e.Name ?? "").Replace('\\', '/');
        if (name.EndsWith(".lock", StringComparison.Ordinal)) return;
        var parts = SnapshotParts.Refs | SnapshotParts.Head | SnapshotParts.Status;
        // A paused switch or stash apply ends when its stash entry goes or HEAD moves (GitRepository.PausedStashAsync).
        if (name == "stash") parts |= SnapshotParts.Stashes | SnapshotParts.Operation;
        else if (name.StartsWith("heads/", StringComparison.Ordinal)) parts |= SnapshotParts.Operation;
        Queue(parts, null);
    }

    private void OnStashLogEvent(object? sender, FileSystemEventArgs e)
    {
        if (e.Name == "stash") Queue(SnapshotParts.Stashes | SnapshotParts.Status | SnapshotParts.Operation, null);
    }

    private void OnWorktreeEvent(object? sender, FileSystemEventArgs e)
    {
        if (ToRepoRelative(e.FullPath) is { } relative) Queue(SnapshotParts.None, relative);
    }

    /// <summary>
    /// "dir/file" for a path in the working tree, or null for paths that
    /// cannot affect status: the git dir (watched separately) and the
    /// internals of nested repositories.
    /// </summary>
    private string? ToRepoRelative(string fullPath)
    {
        if (IsUnder(fullPath, _repo.GitDir) || IsUnder(fullPath, _repo.CommonDir)) return null;
        var relative = Path.GetRelativePath(_repo.Root, fullPath);
        if (Path.DirectorySeparatorChar == '\\') relative = relative.Replace('\\', '/');
        if (relative == "." || relative.StartsWith("../", StringComparison.Ordinal)) return null;
        foreach (var segment in relative.Split('/'))
        {
            if (segment == ".git") return null;
        }
        return relative;
    }

    private void Queue(SnapshotParts parts, string? worktreePath)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _pendingParts |= parts;
            if (worktreePath is not null && _pendingPaths.Count <= MaxFilteredBatch) _pendingPaths.Add(worktreePath);
            // Fixed delay from the first event, not reset by later ones, so a
            // continuous storm still refreshes every debounce interval.
            _timer ??= new Timer(_ => _ = FlushAsync(), null, _debounce, Timeout.InfiniteTimeSpan);
        }
    }

    private void Overflow()
    {
        lock (_gate)
        {
            _pendingOverflow = true;
        }
        Queue(SnapshotParts.All, null);
    }

    private async Task FlushAsync()
    {
        await _flushing.WaitAsync();
        try
        {
            await FlushCoreAsync();
        }
        finally
        {
            _flushing.Release();
        }
    }

    private async Task FlushCoreAsync()
    {
        SnapshotParts parts;
        List<string> paths;
        bool overflow;
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            parts = _pendingParts;
            paths = [.. _pendingPaths];
            overflow = _pendingOverflow;
            _pendingParts = SnapshotParts.None;
            _pendingPaths.Clear();
            _pendingOverflow = false;
            if (_disposed) return;
        }

        // Ignore rules depend on .gitignore files and on what is tracked.
        if (overflow || (parts & SnapshotParts.Status) != 0 || paths.Exists(p => p == ".gitignore" || p.EndsWith("/.gitignore", StringComparison.Ordinal)))
        {
            _ignores.Clear();
        }

        if (paths.Count > 0)
        {
            var kept = paths.Count;
            try
            {
                if (paths.Count <= MaxFilteredBatch) kept = await _ignores.CountRelevantAsync(paths);
            }
            catch (Exception e) when (e is GitException or IOException)
            {
                // Classification failed; refreshing is always safe.
            }
            WorktreeBatchProcessed?.Invoke(paths.Count, kept);
            if (kept > 0) parts |= SnapshotParts.Status;
        }

        if (parts != SnapshotParts.None) Invalidated?.Invoke(parts);
    }

    private static bool IsUnder(string path, string directory)
    {
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var dir = directory.TrimEnd(Path.DirectorySeparatorChar);
        return path.Equals(dir, comparison)
            || (path.StartsWith(dir, comparison) && path.Length > dir.Length && path[dir.Length] == Path.DirectorySeparatorChar);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b),
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private void DisposeWatchers()
    {
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }
        DisposeWatchers();
    }

    /// <summary>
    /// Remembers which directories are ignored, so an event storm inside
    /// node_modules or target costs one check-ignore call, not one per event.
    /// Directory results are safe to cache: git cannot re-include a file
    /// below an excluded directory, and check-ignore does not report a
    /// directory that contains tracked files.
    /// </summary>
    private sealed class IgnoreCache(GitRepository repo)
    {
        private readonly Dictionary<string, bool> _directories = new(StringComparer.Ordinal);

        public void Clear() => _directories.Clear();

        /// <summary>Number of paths that are not ignored.</summary>
        public async Task<int> CountRelevantAsync(IReadOnlyList<string> paths)
        {
            // Ask about every unknown ancestor directory and every path whose
            // ancestors are not known to be ignored, in one call.
            var query = new HashSet<string>(StringComparer.Ordinal);
            foreach (var path in paths)
            {
                if (!UnderIgnoredDirectory(path, query)) query.Add(path);
            }
            var ignored = query.Count == 0 ? [] : await repo.CheckIgnoredAsync([.. query.Select(GitPath.FromString)]);
            foreach (var q in query)
            {
                if (q.EndsWith('/')) _directories[q] = ignored.Contains(GitPath.FromString(q));
            }

            var relevant = 0;
            foreach (var path in paths)
            {
                if (!UnderIgnoredDirectory(path, null) && !ignored.Contains(GitPath.FromString(path))) relevant++;
            }
            return relevant;
        }

        /// <summary>
        /// True if an ancestor of <paramref name="path"/> is a known ignored
        /// directory. Collects unknown ancestors into <paramref name="unknown"/>.
        /// </summary>
        private bool UnderIgnoredDirectory(string path, HashSet<string>? unknown)
        {
            for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
            {
                // "dir/" so that directory-only patterns ("build/") match.
                var dir = path[..(slash + 1)];
                if (_directories.TryGetValue(dir, out var isIgnored))
                {
                    if (isIgnored) return true;
                }
                else
                {
                    unknown?.Add(dir);
                }
            }
            return false;
        }
    }
}
