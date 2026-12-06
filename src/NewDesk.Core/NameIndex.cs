using System.Text;

namespace NewDesk.Core;

/// <summary>How search results are ordered.</summary>
public enum NameSort { Best, Name, Path, Size, Modified }

/// <summary>One search hit: the entry, and its name, folder flag, size and time for showing it.</summary>
public readonly record struct NameHit(int Entry, string Name, bool IsFolder, long Size, DateTime ModifiedUtc);

/// <summary>Search results: the first hits in order, and how many matched in all.</summary>
public sealed record NameResults(IReadOnlyList<NameHit> Hits, int Total);

/// <summary>
/// Every file and folder name of some drives, kept in memory so a search by name answers at once
/// (the idea behind "Everything"). Names sit in one character buffer, each entry points to its folder,
/// so a whole drive takes little memory and renaming a folder renames everything under it for free.
/// Searching is safe while the index changes (readers and the writer take turns).
/// </summary>
public sealed class NameIndex
{
    private const byte Folder = 1, Deleted = 2;
    private static readonly char Separator = Path.DirectorySeparatorChar;

    private int _count;
    private int[] _parent = new int[1024];
    private int[] _nameStart = new int[1024];
    private ushort[] _nameLength = new ushort[1024];
    private byte[] _flags = new byte[1024];
    private long[] _size = new long[1024];
    private long[] _modified = new long[1024];
    private int[] _firstChild = new int[1024];
    private int[] _nextSibling = new int[1024];
    private char[] _chars = new char[64 * 1024];
    private int _charCount;
    private int _live;
    private readonly ReaderWriterLockSlim _gate = new(LockRecursionPolicy.NoRecursion);

    /// <summary>Files and folders in the index (not counting removed ones).</summary>
    public int Count => _live;

    /// <summary>Adds a drive or top folder (a full path such as "C:\"); returns its entry, or the existing one.</summary>
    public int AddRoot(string path)
    {
        var name = path.Length > 1 ? path.TrimEnd(Separator, '/') : path;
        if (name.Length == 0) name = path;
        _gate.EnterWriteLock();
        try
        {
            for (var i = 0; i < _count; i++)
                if (_parent[i] == -1 && (_flags[i] & Deleted) == 0 && NameIs(i, name)) return i;
            return AddLocked(-1, name, folder: true, 0, 0);
        }
        finally { _gate.ExitWriteLock(); }
    }

    /// <summary>Adds an item to a folder of the index; returns its entry.</summary>
    public int Add(int parent, string name, bool folder, long size, DateTime modifiedUtc)
    {
        _gate.EnterWriteLock();
        try { return AddLocked(parent, name, folder, size, modifiedUtc.Ticks); }
        finally { _gate.ExitWriteLock(); }
    }

    /// <summary>Adds the contents of one folder at once (faster than one by one); returns their entries.</summary>
    public int[] AddMany(int parent, IReadOnlyList<(string Name, bool Folder, long Size, DateTime ModifiedUtc)> items)
    {
        var entries = new int[items.Count];
        _gate.EnterWriteLock();
        try
        {
            for (var i = 0; i < items.Count; i++)
                entries[i] = AddLocked(parent, items[i].Name, items[i].Folder, items[i].Size, items[i].ModifiedUtc.Ticks);
        }
        finally { _gate.ExitWriteLock(); }
        return entries;
    }

    private int AddLocked(int parent, string name, bool folder, long size, long modified)
    {
        if (name.Length > ushort.MaxValue) name = name[..ushort.MaxValue];
        if (_count == _parent.Length) Grow();
        if (_charCount + name.Length > _chars.Length)
            Array.Resize(ref _chars, Math.Max(_chars.Length * 2, _charCount + name.Length + 1024));
        name.CopyTo(0, _chars, _charCount, name.Length);
        var i = _count++;
        _parent[i] = parent;
        _nameStart[i] = _charCount;
        _nameLength[i] = (ushort)name.Length;
        _charCount += name.Length;
        _flags[i] = folder ? Folder : (byte)0;
        _size[i] = size;
        _modified[i] = modified;
        _firstChild[i] = -1;
        _nextSibling[i] = -1;
        if (parent >= 0)
        {
            _nextSibling[i] = _firstChild[parent];
            _firstChild[parent] = i;
        }
        _live++;
        return i;
    }

    private void Grow()
    {
        var size = _parent.Length * 2;
        Array.Resize(ref _parent, size);
        Array.Resize(ref _nameStart, size);
        Array.Resize(ref _nameLength, size);
        Array.Resize(ref _flags, size);
        Array.Resize(ref _size, size);
        Array.Resize(ref _modified, size);
        Array.Resize(ref _firstChild, size);
        Array.Resize(ref _nextSibling, size);
    }

    /// <summary>The entry of a full path, or -1.</summary>
    public int Find(string path)
    {
        _gate.EnterReadLock();
        try { return FindLocked(path); }
        finally { _gate.ExitReadLock(); }
    }

    private int FindLocked(string path)
    {
        // The root whose path starts this one, then each part below it.
        var best = -1;
        var bestLength = 0;
        for (var i = 0; i < _count; i++)
        {
            if (_parent[i] != -1 || (_flags[i] & Deleted) != 0) continue;
            var name = Name(i);
            if (name.Length <= bestLength || !path.AsSpan().StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (path.Length > name.Length && path[name.Length] != Separator && name[^1] != Separator) continue;
            best = i;
            bestLength = name.Length;
        }
        if (best < 0) return -1;
        var rest = path.AsSpan(bestLength).Trim(Separator);
        var entry = best;
        while (rest.Length > 0)
        {
            var cut = rest.IndexOf(Separator);
            var part = cut < 0 ? rest : rest[..cut];
            rest = cut < 0 ? [] : rest[(cut + 1)..];
            var child = _firstChild[entry];
            while (child >= 0 && ((_flags[child] & Deleted) != 0 || !Name(child).Equals(part, StringComparison.OrdinalIgnoreCase)))
                child = _nextSibling[child];
            if (child < 0) return -1;
            entry = child;
        }
        return entry;
    }

    /// <summary>Takes an item (and, for a folder, all it holds) out of the index.</summary>
    public void Remove(int entry)
    {
        _gate.EnterWriteLock();
        try { RemoveLocked(entry); }
        finally { _gate.ExitWriteLock(); }
    }

    private void RemoveLocked(int entry)
    {
        if (entry < 0 || entry >= _count || (_flags[entry] & Deleted) != 0) return;
        var stack = new Stack<int>();
        stack.Push(entry);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if ((_flags[e] & Deleted) != 0) continue;
            _flags[e] |= Deleted;
            _live--;
            for (var c = _firstChild[e]; c >= 0; c = _nextSibling[c]) stack.Push(c);
        }
        // Out of its folder's list, so looking up names there stays quick.
        var parent = _parent[entry];
        if (parent < 0) return;
        if (_firstChild[parent] == entry) _firstChild[parent] = _nextSibling[entry];
        else
            for (var c = _firstChild[parent]; c >= 0; c = _nextSibling[c])
                if (_nextSibling[c] == entry) { _nextSibling[c] = _nextSibling[entry]; break; }
    }

    /// <summary>Gives an item a new name in the same folder.</summary>
    public void Rename(int entry, string name)
    {
        _gate.EnterWriteLock();
        try
        {
            if (entry < 0 || entry >= _count) return;
            if (name.Length > ushort.MaxValue) name = name[..ushort.MaxValue];
            if (_charCount + name.Length > _chars.Length)
                Array.Resize(ref _chars, Math.Max(_chars.Length * 2, _charCount + name.Length + 1024));
            name.CopyTo(0, _chars, _charCount, name.Length);
            _nameStart[entry] = _charCount;
            _nameLength[entry] = (ushort)name.Length;
            _charCount += name.Length;
        }
        finally { _gate.ExitWriteLock(); }
    }

    /// <summary>Updates an item's size and time.</summary>
    public void Touch(int entry, long size, DateTime modifiedUtc)
    {
        _gate.EnterWriteLock();
        try
        {
            if (entry < 0 || entry >= _count) return;
            _size[entry] = size;
            _modified[entry] = modifiedUtc.Ticks;
        }
        finally { _gate.ExitWriteLock(); }
    }

    public bool IsFolder(int entry) => entry >= 0 && entry < _count && (_flags[entry] & Folder) != 0;

    /// <summary>An entry's full path.</summary>
    public string PathOf(int entry)
    {
        _gate.EnterReadLock();
        try { return PathLocked(entry); }
        finally { _gate.ExitReadLock(); }
    }

    private string PathLocked(int entry)
    {
        if (entry < 0 || entry >= _count) return "";
        Span<int> chain = stackalloc int[256];
        var depth = 0;
        for (var e = entry; e >= 0 && depth < chain.Length; e = _parent[e]) chain[depth++] = e;
        var builder = new StringBuilder(128);
        for (var i = depth - 1; i >= 0; i--)
        {
            var name = Name(chain[i]);
            if (builder.Length > 0 && builder[^1] != Separator) builder.Append(Separator);
            builder.Append(name);
        }
        // A drive alone is "C:\", not "C:".
        if (depth == 1 && builder.Length == 2 && builder[1] == ':') builder.Append(Separator);
        return builder.ToString();
    }

    /// <summary>The folder an entry is in (-1 for a root).</summary>
    public int ParentOf(int entry) => entry >= 0 && entry < _count ? _parent[entry] : -1;

    private ReadOnlySpan<char> Name(int entry) => _chars.AsSpan(_nameStart[entry], _nameLength[entry]);

    private bool NameIs(int entry, string name) => Name(entry).Equals(name, StringComparison.OrdinalIgnoreCase);

    // ---- Searching ----

    /// <summary>
    /// Items whose name has every word of <paramref name="query"/> (any case, anywhere in the name).
    /// Also understood: * and ? as wildcards over the whole name, a word with \ that the path must contain,
    /// ext:pdf;docx for file types, file: or folder: for only files or only folders, and "quoted words".
    /// </summary>
    public NameResults Search(string query, int limit, NameSort sort = NameSort.Best, bool descending = false, CancellationToken cancel = default)
    {
        var terms = Terms.Parse(query);
        if (terms.IsEmpty) return new([], 0);
        _gate.EnterReadLock();
        try
        {
            var count = _count;
            var compare = Comparer(terms, sort, descending);
            // The worst kept hit on top, so a better one can replace it.
            var worstFirst = Comparer<int>.Create((a, b) => compare(b, a));
            var parts = Math.Max(1, Math.Min(Environment.ProcessorCount, count / 20000 + 1));
            var best = new List<int>[parts];
            var totals = new int[parts];
            Parallel.For(0, parts, new ParallelOptions { CancellationToken = cancel }, p =>
            {
                var kept = new PriorityQueue<int, int>(worstFirst);
                var matched = 0;
                var from = (int)((long)count * p / parts);
                var to = (int)((long)count * (p + 1) / parts);
                for (var i = from; i < to; i++)
                {
                    if ((i & 0xFFFF) == 0 && cancel.IsCancellationRequested) break;
                    if (!Matches(i, terms)) continue;
                    matched++;
                    if (kept.Count < limit) kept.Enqueue(i, i);
                    else if (limit > 0 && compare(i, kept.Peek()) < 0) kept.DequeueEnqueue(i, i);
                }
                totals[p] = matched;
                best[p] = kept.UnorderedItems.Select(x => x.Element).ToList();
            });
            cancel.ThrowIfCancellationRequested();
            var all = best.SelectMany(b => b).ToList();
            all.Sort(compare);
            if (all.Count > limit) all.RemoveRange(limit, all.Count - limit);
            var hits = all.Select(i => new NameHit(i, Name(i).ToString(), (_flags[i] & Folder) != 0, _size[i], new DateTime(_modified[i], DateTimeKind.Utc))).ToList();
            return new(hits, totals.Sum());
        }
        finally { _gate.ExitReadLock(); }
    }

    private bool Matches(int i, Terms terms)
    {
        var flags = _flags[i];
        if ((flags & Deleted) != 0 || _parent[i] < 0) return false;
        var folder = (flags & Folder) != 0;
        if (terms.OnlyFiles && folder) return false;
        if (terms.OnlyFolders && !folder) return false;
        var name = Name(i);
        if (terms.Extensions.Count > 0)
        {
            if (folder) return false;
            var dot = name.LastIndexOf('.');
            if (dot < 0) return false;
            var ext = name[(dot + 1)..];
            var any = false;
            foreach (var e in terms.Extensions)
                if (ext.Equals(e, StringComparison.OrdinalIgnoreCase)) { any = true; break; }
            if (!any) return false;
        }
        foreach (var word in terms.Words)
            if (name.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0) return false;
        foreach (var pattern in terms.Wildcards)
            if (!Wildcard(name, pattern)) return false;
        if (terms.PathWords.Count > 0)
        {
            var path = PathLocked(i);
            foreach (var word in terms.PathWords)
                if (path.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0) return false;
        }
        return true;
    }

    private Comparison<int> Comparer(Terms terms, NameSort sort, bool descending)
    {
        Comparison<int> compare = sort switch
        {
            NameSort.Name => (a, b) => Name(a).CompareTo(Name(b), StringComparison.OrdinalIgnoreCase),
            NameSort.Path => (a, b) => string.Compare(PathLocked(_parent[a] < 0 ? a : _parent[a]), PathLocked(_parent[b] < 0 ? b : _parent[b]), StringComparison.OrdinalIgnoreCase) is var c && c != 0
                ? c : Name(a).CompareTo(Name(b), StringComparison.OrdinalIgnoreCase),
            NameSort.Size => (a, b) => _size[a].CompareTo(_size[b]),
            NameSort.Modified => (a, b) => _modified[a].CompareTo(_modified[b]),
            _ => (a, b) => Rank(a, terms).CompareTo(Rank(b, terms)),
        };
        // Equal ones in a steady order.
        return descending
            ? (a, b) => compare(b, a) is var d && d != 0 ? d : a.CompareTo(b)
            : (a, b) => compare(a, b) is var d && d != 0 ? d : a.CompareTo(b);
    }

    /// <summary>Smaller is better: the name is the word itself, then starts with it, then has it; shorter names first.</summary>
    private long Rank(int i, Terms terms)
    {
        var name = Name(i);
        var first = terms.Words.Count > 0 ? terms.Words[0] : "";
        long level = first.Length == 0 ? 2
            : name.Equals(first, StringComparison.OrdinalIgnoreCase) || WithoutExtension(name).Equals(first, StringComparison.OrdinalIgnoreCase) ? 0
            : name.StartsWith(first, StringComparison.OrdinalIgnoreCase) ? 1
            : 2;
        // Folders a little before files of the same kind; then shorter names, then less deep ones.
        var depth = 0;
        for (var e = _parent[i]; e >= 0 && depth < 63; e = _parent[e]) depth++;
        return (level << 40) | ((long)Math.Min(name.Length, 0xFFFF) << 16) | ((long)depth << 8) | ((_flags[i] & Folder) != 0 ? 0L : 1L);
    }

    private static ReadOnlySpan<char> WithoutExtension(ReadOnlySpan<char> name)
    {
        var dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    /// <summary>* is any run of characters, ? one character; the whole name must fit (any case).</summary>
    public static bool Wildcard(ReadOnlySpan<char> name, string pattern)
    {
        int n = 0, p = 0, star = -1, mark = 0;
        while (n < name.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(name[n]))) { n++; p++; }
            else if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = n; }
            else if (star >= 0) { p = star + 1; n = ++mark; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    /// <summary>A search, read into its kinds of words.</summary>
    private sealed class Terms
    {
        public List<string> Words { get; } = [];
        public List<string> Wildcards { get; } = [];
        public List<string> PathWords { get; } = [];
        public List<string> Extensions { get; } = [];
        public bool OnlyFiles { get; private set; }
        public bool OnlyFolders { get; private set; }
        public bool IsEmpty => Words.Count + Wildcards.Count + PathWords.Count + Extensions.Count == 0 && !OnlyFiles && !OnlyFolders;

        public static Terms Parse(string query)
        {
            var terms = new Terms();
            foreach (var raw in Split(query))
            {
                var word = raw;
                if (word.StartsWith("ext:", StringComparison.OrdinalIgnoreCase))
                {
                    terms.Extensions.AddRange(word[4..].Split(';', ',').Select(e => e.Trim().TrimStart('.', '*')).Where(e => e.Length > 0));
                    continue;
                }
                if (word.Equals("file:", StringComparison.OrdinalIgnoreCase) || word.Equals("files:", StringComparison.OrdinalIgnoreCase)) { terms.OnlyFiles = true; continue; }
                if (word.Equals("folder:", StringComparison.OrdinalIgnoreCase) || word.Equals("folders:", StringComparison.OrdinalIgnoreCase)) { terms.OnlyFolders = true; continue; }
                if (word.Contains('\\') || word.Contains('/'))
                {
                    terms.PathWords.Add(word.Replace('/', '\\').Replace('\\', Separator));
                    continue;
                }
                if (word.Contains('*') || word.Contains('?'))
                {
                    terms.Wildcards.Add(word);
                    continue;
                }
                terms.Words.Add(word);
            }
            return terms;
        }

        private static IEnumerable<string> Split(string query)
        {
            var current = new StringBuilder();
            var quoted = false;
            foreach (var c in query)
            {
                if (c == '"') { quoted = !quoted; continue; }
                if (char.IsWhiteSpace(c) && !quoted)
                {
                    if (current.Length > 0) yield return current.ToString();
                    current.Clear();
                    continue;
                }
                current.Append(c);
            }
            if (current.Length > 0) yield return current.ToString();
        }
    }

    // ---- Saving ----

    private const int Magic = 0x5844494E; // "NIDX"
    private const int Version = 1;

    /// <summary>Writes the index (without removed items) so the next start has it at once.</summary>
    public void Save(Stream stream)
    {
        _gate.EnterReadLock();
        try
        {
            // New numbers without the removed entries; a parent always comes before its children.
            var map = new int[_count];
            var kept = 0;
            for (var i = 0; i < _count; i++) map[i] = (_flags[i] & Deleted) != 0 ? -1 : kept++;
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(Magic);
            writer.Write(Version);
            writer.Write(kept);
            for (var i = 0; i < _count; i++)
            {
                if (map[i] < 0) continue;
                var parent = _parent[i] < 0 ? -1 : map[_parent[i]];
                writer.Write(parent);
                writer.Write(_flags[i]);
                writer.Write(_size[i]);
                writer.Write(_modified[i]);
                var name = Name(i);
                writer.Write((ushort)name.Length);
                foreach (var c in name) writer.Write((ushort)c);
            }
        }
        finally { _gate.ExitReadLock(); }
    }

    /// <summary>Reads an index written by <see cref="Save"/>; null if the data is not one.</summary>
    public static NameIndex? Load(Stream stream)
    {
        try
        {
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            if (reader.ReadInt32() != Magic || reader.ReadInt32() != Version) return null;
            var count = reader.ReadInt32();
            if (count < 0) return null;
            var index = new NameIndex();
            var buffer = new char[ushort.MaxValue];
            for (var i = 0; i < count; i++)
            {
                var parent = reader.ReadInt32();
                var flags = reader.ReadByte();
                var size = reader.ReadInt64();
                var modified = reader.ReadInt64();
                var length = reader.ReadUInt16();
                for (var c = 0; c < length; c++) buffer[c] = (char)reader.ReadUInt16();
                if (parent >= i) return null;
                if (parent < -1 || (parent >= 0 && (index._flags[parent] & Deleted) != 0)) return null;
                index.AddLocked(parent, new string(buffer, 0, length), (flags & Folder) != 0, size, modified);
            }
            return index;
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException or ArgumentException)
        {
            return null;
        }
    }
}
