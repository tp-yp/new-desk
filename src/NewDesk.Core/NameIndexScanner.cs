using System.Collections.Concurrent;
using System.IO.Enumeration;

namespace NewDesk.Core;

/// <summary>
/// Fills a <see cref="NameIndex"/> by walking folders, several at a time. Links to other folders
/// (junctions, symbolic links) are listed but not entered, so nothing is counted twice or loops.
/// Folders that can't be read are skipped.
/// </summary>
public static class NameIndexScanner
{
    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
        BufferSize = 64 * 1024,
    };

    /// <summary>Folders (full paths) that are not read, with all they hold.</summary>
    public static IReadOnlyCollection<string> Skip { get; set; } = [];

    /// <summary>
    /// Reads everything under <paramref name="roots"/> into a new index. <paramref name="workers"/> folders are read
    /// at once (0: as many as the processor has, up to 8); <paramref name="workerStart"/> runs first on each reading
    /// thread (a quiet background read lowers the threads' disk priority there).
    /// </summary>
    public static NameIndex Scan(IEnumerable<string> roots, Action<int>? progress = null, CancellationToken cancel = default,
        int workers = 0, Action? workerStart = null)
    {
        var index = new NameIndex();
        var work = new ConcurrentQueue<(int Entry, string Path)>();
        foreach (var root in roots)
            if (Directory.Exists(root)) work.Enqueue((index.AddRoot(root), root));
        Fill(index, work, progress, cancel, workers, workerStart);
        return index;
    }

    /// <summary>Reads what a folder holds (and below) into an index that already has the folder.</summary>
    public static void ScanInto(NameIndex index, int folder, string path, CancellationToken cancel = default)
    {
        var work = new ConcurrentQueue<(int, string)>();
        work.Enqueue((folder, path));
        // One thread: this follows a folder that appeared (often a small one), so no crowd of threads for it.
        Fill(index, work, null, cancel, 1, null);
    }

    private static void Fill(NameIndex index, ConcurrentQueue<(int Entry, string Path)> work, Action<int>? progress, CancellationToken cancel,
        int workers, Action? workerStart)
    {
        var pending = work.Count;
        if (workers <= 0) workers = Math.Clamp(Environment.ProcessorCount, 2, 8);
        var done = 0;
        var tasks = Enumerable.Range(0, workers).Select(_ => Task.Factory.StartNew(() =>
        {
            workerStart?.Invoke();
            var spin = new SpinWait();
            while (!cancel.IsCancellationRequested)
            {
                if (!work.TryDequeue(out var folder))
                {
                    if (Volatile.Read(ref pending) == 0) return;
                    // Waiting for another thread to find more folders: rest instead of spinning.
                    if (spin.Count < 10) spin.SpinOnce(sleep1Threshold: -1);
                    else Thread.Sleep(2);
                    continue;
                }
                spin.Reset();
                try
                {
                    var items = Read(folder.Path);
                    var entries = index.AddMany(folder.Entry, items.Select(i => (i.Name, i.Folder, i.Size, i.Modified, i.Hidden)).ToList());
                    for (var k = 0; k < items.Count; k++)
                    {
                        if (!items[k].Folder || items[k].Link) continue;
                        var sub = Path.Combine(folder.Path, items[k].Name);
                        if (Skipped(sub)) continue;
                        Interlocked.Increment(ref pending);
                        work.Enqueue((entries[k], sub));
                    }
                    var total = Interlocked.Add(ref done, items.Count);
                    if (progress is not null && total / 20000 != (total - items.Count) / 20000) progress(total);
                }
                finally { Interlocked.Decrement(ref pending); }
            }
        }, cancel, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        try { Task.WaitAll(tasks); }
        catch (AggregateException) when (cancel.IsCancellationRequested) { }
        cancel.ThrowIfCancellationRequested();
    }

    public static bool Skipped(string path)
    {
        var skip = Skip;
        if (skip.Count == 0) return false;
        foreach (var folder in skip)
        {
            var f = folder.TrimEnd(Path.DirectorySeparatorChar);
            if (path.Equals(f, StringComparison.OrdinalIgnoreCase)
                || (path.StartsWith(f, StringComparison.OrdinalIgnoreCase) && path.Length > f.Length && path[f.Length] == Path.DirectorySeparatorChar))
                return true;
        }
        return false;
    }

    private readonly record struct Item(string Name, bool Folder, bool Link, long Size, DateTime Modified, bool Hidden);

    private static List<Item> Read(string path)
    {
        try
        {
            var enumerable = new FileSystemEnumerable<Item>(path, (ref FileSystemEntry e) => new Item(
                e.FileName.ToString(), e.IsDirectory, (e.Attributes & FileAttributes.ReparsePoint) != 0,
                e.IsDirectory ? 0 : e.Length, e.LastWriteTimeUtc.UtcDateTime,
                (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0), Options);
            return [.. enumerable];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }
    }
}
