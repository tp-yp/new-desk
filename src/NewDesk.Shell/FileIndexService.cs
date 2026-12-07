using System.Collections.Concurrent;
using System.IO;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Keeps the name index of all the computer's fixed drives: read from disk at start (ready in a moment),
/// kept up to date by watching the drives, and read again from the drives in the background now and then
/// to catch what changed while NewDesk was not running. Without administrator rights, so the drives are
/// read folder by folder (the first time takes a minute or so); searching is instant either way.
/// </summary>
internal static class FileIndexService
{
    private static readonly string IndexFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "files.idx");

    private static NameIndex? _index;
    private static readonly List<FileSystemWatcher> _watchers = [];
    private static readonly object Gate = new();
    private static List<(WatcherChangeTypes Kind, string Path, string? OldPath)>? _duringScan;
    private static CancellationTokenSource? _stop;
    private static Timer? _saveTimer;
    private static bool _dirty;
    private static readonly BlockingCollection<(WatcherChangeTypes Kind, string Path, string? OldPath)> _changes = new(200_000);
    private static Thread? _changeThread;
    private static DateTime _lastScan = DateTime.MinValue;
    private static int _catchUpPlanned;

    /// <summary>Between two quiet re-reads of the drives (after the watching lost track), at least this long.</summary>
    private static readonly TimeSpan CatchUpGap = TimeSpan.FromHours(6);

    /// <summary>Folders whose changes are not followed (Windows' own, caches and temporary files: they change all the time).</summary>
    private static readonly string[] Noisy = NoisyFolders();

    /// <summary>The index, once there is one.</summary>
    public static NameIndex? Index => _index;

    /// <summary>True while the drives are being read.</summary>
    public static bool Scanning { get; private set; }

    /// <summary>How many items the running read has found so far.</summary>
    public static int ScanCount { get; private set; }

    /// <summary>Raised (on any thread) when the index is ready, replaced, or the reading moved on.</summary>
    public static event Action? Changed;

    /// <summary>What the user's settings narrow every search to.</summary>
    public static SearchFilter Filter(NameIndex index, IReadOnlyCollection<string>? extensions = null, bool? folders = null)
    {
        var s = UiSettings.Current;
        var excluded = new HashSet<int>();
        foreach (var path in s.FileSearchExclude)
            if (index.Find(path) is var e and >= 0) excluded.Add(e);
        if (s.FileSearchSkipHidden && index.Find(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) is var windows and >= 0)
            excluded.Add(windows);
        HashSet<int>? only = null;
        if (s.FileSearchOnly.Count > 0)
        {
            only = [];
            foreach (var path in s.FileSearchOnly)
                if (index.Find(path) is var o and >= 0) only.Add(o);
        }
        return new SearchFilter
        {
            Extensions = extensions, Folders = folders, FoldersFirst = s.FileSearchFoldersFirst,
            SkipHidden = s.FileSearchSkipHidden, Excluded = excluded, OnlyUnder = only,
        };
    }

    public static void Start()
    {
        if (_stop is not null || !UiSettings.Current.FileIndex) return;
        NameIndexScanner.Skip = [.. UiSettings.Current.FileSearchExclude];
        var stop = _stop = new CancellationTokenSource();
        var thread = new Thread(() => Run(stop.Token)) { IsBackground = true, Name = "NewDesk file index", Priority = ThreadPriority.BelowNormal };
        thread.Start();
    }

    public static void Stop()
    {
        if (_stop is null) return;
        _stop.Cancel();
        _stop = null;
        _saveTimer?.Dispose();
        _saveTimer = null;
        StopWatching();
        if (_dirty) Save();
        _index = null;
        Changed?.Invoke();
    }

    /// <summary>Reads the drives again now (the user asked: at full speed).</summary>
    public static void Rebuild()
    {
        if (_stop is not { } stop || Scanning) return;
        NameIndexScanner.Skip = [.. UiSettings.Current.FileSearchExclude];
        ThreadPool.QueueUserWorkItem(_ => Scan(stop.Token, quiet: false));
    }

    private static string[] NoisyFolders()
    {
        var list = new List<string> { Environment.GetFolderPath(Environment.SpecialFolder.Windows) };
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        list.Add(Path.Combine(local, "Temp"));
        list.Add(Path.Combine(local, "Microsoft"));
        list.Add(Path.Combine(local, "Packages"));
        list.Add(Path.Combine(local, "NewDesk"));
        list.Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        list.Add(Path.GetTempPath());
        return [.. list.Where(f => f.Length > 3).Select(f => f.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private static bool IsNoisy(string path)
    {
        foreach (var folder in Noisy)
            if (path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) return true;
        // Browsers' and programs' caches, wherever they are.
        return path.Contains(@"\Cache", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\System Volume Information", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The watching lost track (too many changes at once): read the drives again, but quietly and not more often
    /// than every few hours. Reading them again after every loss kept the disk and processor busy all day.
    /// </summary>
    private static void PlanCatchUp()
    {
        if (_stop is not { } stop || Interlocked.Exchange(ref _catchUpPlanned, 1) == 1) return;
        var wait = _lastScan + CatchUpGap - DateTime.Now;
        if (wait < TimeSpan.FromMinutes(5)) wait = TimeSpan.FromMinutes(5);
        Log.Write($"File index: will read the drives again quietly in {wait.TotalMinutes:N0} min.");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            if (stop.Token.WaitHandle.WaitOne(wait)) return;
            // Not while the user is busy at the computer: wait for a quiet minute (up to an hour).
            for (var i = 0; i < 60 && ProcessFacts.SinceLastInput() < TimeSpan.FromMinutes(1); i++)
                if (stop.Token.WaitHandle.WaitOne(TimeSpan.FromMinutes(1))) return;
            Interlocked.Exchange(ref _catchUpPlanned, 0);
            Scan(stop.Token, quiet: true);
        });
    }

    private static readonly ManualResetEventSlim Wanted = new();

    /// <summary>The search is being used: read the index from disk now, without waiting for the computer to settle.</summary>
    public static void Wake() => Wanted.Set();

    private static void Run(CancellationToken cancel)
    {
        try
        {
            // Not in the first minute: the computer is busy starting, and the programs that start with it
            // need the notification area to answer them at once (a slow answer makes some open their window).
            QuietThread.Begin();
            WaitHandle.WaitAny([cancel.WaitHandle, Wanted.WaitHandle], TimeSpan.FromSeconds(75));
            if (cancel.IsCancellationRequested) return;
            var incomplete = false;
            if (File.Exists(IndexFile))
            {
                var started = DateTime.Now;
                using (var stream = new FileStream(IndexFile, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                    _index = NameIndex.Load(stream);
                if (_index is not null)
                {
                    Log.Write($"File index: {_index.Count:N0} items read in {(DateTime.Now - started).TotalMilliseconds:N0} ms.");
                    // A drive missing from it (a new drive, or an index from before the fix above): read the drives now.
                    var missing = Drives().Where(d => _index.Find(d) < 0).ToList();
                    if (missing.Count > 0)
                    {
                        Log.Write($"File index: {string.Join(", ", missing)} not in the index; reading the drives again.");
                        incomplete = true;
                    }
                    _index.Search("warm up", 1); // the first search should be as quick as the rest
                    Changed?.Invoke();
                }
            }
            Watch();
            _saveTimer = new Timer(_ => { if (_dirty && !Scanning) Save(); }, null, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));
            // With an index from before: catch up later, quietly. Without: read the drives now.
            if (_index is null || incomplete) Scan(cancel, quiet: false);
            else if (!cancel.WaitHandle.WaitOne(TimeSpan.FromMinutes(3))) Scan(cancel, quiet: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Write($"File index: failed: {ex}");
        }
    }

    private static IEnumerable<string> Drives() =>
        DriveInfo.GetDrives().Where(d =>
        {
            try { return d.DriveType == DriveType.Fixed && d.IsReady; }
            catch (IOException) { return false; }
        }).Select(d => d.RootDirectory.FullName);

    /// <param name="quiet">Two threads in Windows' background mode (slower, but the computer does not feel it).</param>
    private static void Scan(CancellationToken cancel, bool quiet)
    {
        lock (Gate)
        {
            if (Scanning) return;
            Scanning = true;
            _duringScan = [];
        }
        ScanCount = 0;
        Changed?.Invoke();
        var started = DateTime.Now;
        try
        {
            var index = NameIndexScanner.Scan(Drives(), count => { ScanCount = count; Changed?.Invoke(); }, cancel,
                quiet ? 2 : 0, quiet ? QuietThread.Begin : null);
            List<(WatcherChangeTypes, string, string?)> missed;
            lock (Gate)
            {
                missed = _duringScan ?? [];
                _duringScan = null;
                _index = index;
            }
            // What changed while the drives were read goes into the new index too.
            foreach (var (kind, path, old) in missed) Apply(index, kind, path, old);
            _lastScan = DateTime.Now;
            Log.Write($"File index: {index.Count:N0} items read from the drives in {(DateTime.Now - started).TotalSeconds:N0} s{(quiet ? " (quietly)" : "")}.");
            index.Search("warm up", 1);
            Save();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Write($"File index: reading the drives failed: {ex}");
        }
        finally
        {
            lock (Gate) { Scanning = false; _duringScan = null; }
            Changed?.Invoke();
        }
    }

    private static void Save()
    {
        if (_index is not { } index) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(IndexFile)!);
            var temp = IndexFile + ".tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                index.Save(stream);
            File.Move(temp, IndexFile, overwrite: true);
            _dirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"File index: could not save: {ex.Message}");
        }
    }

    // ---- Watching the drives ----

    private static void Watch()
    {
        // The changes are taken in on one quiet thread: the watchers only hand them over, so they keep up.
        if (_changeThread is null)
        {
            _changeThread = new Thread(TakeChanges) { IsBackground = true, Name = "NewDesk file index changes", Priority = ThreadPriority.BelowNormal };
            _changeThread.Start();
        }
        foreach (var drive in Drives())
        {
            try
            {
                var watcher = new FileSystemWatcher(drive)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 64 * 1024,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
                };
                watcher.Created += (_, e) => Hand(WatcherChangeTypes.Created, e.FullPath, null);
                watcher.Deleted += (_, e) => Hand(WatcherChangeTypes.Deleted, e.FullPath, null);
                watcher.Changed += (_, e) => Hand(WatcherChangeTypes.Changed, e.FullPath, null);
                watcher.Renamed += (_, e) => Hand(WatcherChangeTypes.Renamed, e.FullPath, e.OldFullPath);
                watcher.Error += (_, e) =>
                {
                    // Too much changed at once to follow: read the drives again, quietly, some hours later.
                    Log.Write($"File index: lost track of {drive}: {e.GetException().Message}");
                    PlanCatchUp();
                };
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                Log.Write($"File index: can't watch {drive}: {ex.Message}");
            }
        }
    }

    private static void StopWatching()
    {
        foreach (var watcher in _watchers)
        {
            try { watcher.Dispose(); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        }
        _watchers.Clear();
    }

    /// <summary>On the watcher's thread: as little as possible, so it is back to watching at once.</summary>
    private static void Hand(WatcherChangeTypes kind, string path, string? old)
    {
        if (IsNoisy(path) && (old is null || IsNoisy(old))) return;
        if (!_changes.TryAdd((kind, path, old))) PlanCatchUp();
    }

    private static void TakeChanges()
    {
        QuietThread.Begin();
        foreach (var (kind, path, old) in _changes.GetConsumingEnumerable())
        {
            try { OnChange(kind, path, old); }
            catch (Exception ex) { Log.Write($"File index: a change could not be taken in: {ex.Message}"); }
        }
    }

    private static void OnChange(WatcherChangeTypes kind, string path, string? old)
    {
        // The index file itself changes when it is saved.
        if (path.StartsWith(IndexFile, StringComparison.OrdinalIgnoreCase)) return;
        NameIndex? index;
        lock (Gate)
        {
            _duringScan?.Add((kind, path, old));
            index = _index;
        }
        if (index is null) return;
        try
        {
            Apply(index, kind, path, old);
            _dirty = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Gone again before it could be looked at: nothing to do.
        }
    }

    private static void Apply(NameIndex index, WatcherChangeTypes kind, string path, string? old)
    {
        // Windows sometimes reports a change with no name, which reads as the drive itself: never take a whole
        // drive out (that once left drive C out of the index until it was built again by hand).
        if (Path.GetDirectoryName(path.TrimEnd(Path.DirectorySeparatorChar)) is null || (old is not null && Path.GetDirectoryName(old.TrimEnd(Path.DirectorySeparatorChar)) is null))
        {
            Log.Write($"File index: ignored a change reported for a whole drive ({kind} {path}).");
            return;
        }
        switch (kind)
        {
            case WatcherChangeTypes.Created:
                Add(index, path);
                break;
            case WatcherChangeTypes.Deleted:
                index.Remove(index.Find(path));
                break;
            case WatcherChangeTypes.Changed:
                var entry = index.Find(path);
                if (entry >= 0 && !index.IsFolder(entry) && new FileInfo(path) is { Exists: true } info)
                    index.Touch(entry, info.Length, info.LastWriteTimeUtc);
                break;
            case WatcherChangeTypes.Renamed when old is not null:
                var renamed = index.Find(old);
                if (renamed >= 0 && string.Equals(Path.GetDirectoryName(old), Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase))
                    index.Rename(renamed, Path.GetFileName(path));
                else
                {
                    index.Remove(renamed);
                    Add(index, path);
                }
                break;
        }
    }

    private static void Add(NameIndex index, string path)
    {
        if (index.Find(path) >= 0 || Path.GetDirectoryName(path) is not { } folder || NameIndexScanner.Skipped(path)) return;
        var parent = index.Find(folder);
        if (parent < 0) return;
        if (Directory.Exists(path))
        {
            var info = new DirectoryInfo(path);
            var entry = index.Add(parent, info.Name, folder: true, 0, info.LastWriteTimeUtc, IsHidden(info.Attributes));
            // A folder moved or copied in brings what it holds.
            if ((info.Attributes & FileAttributes.ReparsePoint) == 0) NameIndexScanner.ScanInto(index, entry, path);
        }
        else if (new FileInfo(path) is { Exists: true } file)
            index.Add(parent, file.Name, folder: false, file.Length, file.LastWriteTimeUtc, IsHidden(file.Attributes));
    }

    private static bool IsHidden(FileAttributes attributes) => (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
}
