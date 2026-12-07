using System.Text.Json;
using System.Text.Json.Serialization;

namespace NewDesk.Core;

public enum ClipKind { Text, Image, Files }

/// <summary>One thing that was copied.</summary>
public sealed class ClipItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    [JsonConverter(typeof(JsonStringEnumConverter<ClipKind>))]
    public ClipKind Kind { get; set; }

    /// <summary>The text (for text), or the files one per line (for files).</summary>
    public string? Text { get; set; }

    /// <summary>The same text with its formatting, when the program that copied it gave one (HTML clipboard format).</summary>
    public string? Html { get; set; }

    /// <summary>The same text with its formatting in Rich Text, when given.</summary>
    public string? Rtf { get; set; }

    /// <summary>The picture's file name in the history's pictures folder (for pictures).</summary>
    public string? ImageFile { get; set; }

    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }

    /// <summary>A fingerprint of the content, so the same thing copied again moves up instead of appearing twice.</summary>
    public string Hash { get; set; } = "";

    /// <summary>Where it came from: "copy", or "screenshot" for a picture found in the screenshots folder.</summary>
    public string? Source { get; set; }

    public DateTimeOffset Copied { get; set; }
    public bool Pinned { get; set; }

    /// <summary>Place among the pinned items (the user's own order; smaller first).</summary>
    public int PinOrder { get; set; }

    [JsonIgnore]
    public IReadOnlyList<string> Files => Kind == ClipKind.Files && Text is { } t
        ? t.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        : [];
}

/// <summary>
/// The clipboard history: newest first, pinned items kept until unpinned, the rest kept for a number of
/// days the user chooses. Pure bookkeeping; reading the clipboard and the files is done by the shell.
/// </summary>
public sealed class ClipHistory
{
    /// <summary>How many unpinned items are kept at most, however many days are chosen.</summary>
    public const int MaxItems = 500;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly List<ClipItem> _items = [];

    /// <summary>Every item, newest first.</summary>
    public IReadOnlyList<ClipItem> Items => _items;

    /// <summary>The pinned items in the user's order.</summary>
    public List<ClipItem> Pinned => _items.Where(i => i.Pinned).OrderBy(i => i.PinOrder).ThenByDescending(i => i.Copied).ToList();

    public ClipItem? Find(string id) => _items.FirstOrDefault(i => i.Id == id);

    /// <summary>
    /// Adds a newly copied item. The same content copied again is not added twice: the existing item moves to
    /// the top (and stays pinned if it was). Returns the item that is now on top, and an item that was replaced
    /// (whose picture file may be deleted), if any.
    /// </summary>
    public (ClipItem Top, ClipItem? Replaced) Add(ClipItem item)
    {
        var same = _items.FirstOrDefault(i => i.Kind == item.Kind && i.Hash == item.Hash && item.Hash.Length > 0);
        if (same is not null)
        {
            _items.Remove(same);
            same.Copied = item.Copied;
            // Formatting that came with the new copy and was missing before.
            same.Html ??= item.Html;
            same.Rtf ??= item.Rtf;
            _items.Insert(0, same);
            return (same, same.ImageFile != item.ImageFile ? item : null);
        }
        _items.Insert(0, item);
        return (item, null);
    }

    /// <summary>Removes an item (pinned or not). Returns it, or null when it is not there.</summary>
    public ClipItem? Remove(string id)
    {
        var item = Find(id);
        if (item is not null) _items.Remove(item);
        return item;
    }

    /// <summary>Removes every unpinned item; returns them (their pictures can be deleted).</summary>
    public List<ClipItem> ClearUnpinned()
    {
        var gone = _items.Where(i => !i.Pinned).ToList();
        _items.RemoveAll(i => !i.Pinned);
        return gone;
    }

    public void SetPinned(string id, bool pinned)
    {
        if (Find(id) is not { } item || item.Pinned == pinned) return;
        item.Pinned = pinned;
        // A newly pinned item goes to the top of the pinned list.
        if (pinned)
        {
            foreach (var other in _items.Where(i => i.Pinned && i != item)) other.PinOrder++;
            item.PinOrder = 0;
        }
        Renumber();
    }

    /// <summary>Moves a pinned item to a new place among the pinned items (the user dragged it).</summary>
    public void MovePinned(string id, int newIndex)
    {
        var pinned = Pinned;
        var item = pinned.FirstOrDefault(i => i.Id == id);
        if (item is null) return;
        pinned.Remove(item);
        pinned.Insert(Math.Clamp(newIndex, 0, pinned.Count), item);
        for (var i = 0; i < pinned.Count; i++) pinned[i].PinOrder = i;
    }

    private void Renumber()
    {
        var pinned = Pinned;
        for (var i = 0; i < pinned.Count; i++) pinned[i].PinOrder = i;
    }

    /// <summary>
    /// Drops unpinned items older than <paramref name="keepDays"/> days (0: kept with no time limit) and those
    /// beyond <see cref="MaxItems"/>. Returns what was dropped (their pictures can be deleted).
    /// </summary>
    public List<ClipItem> Prune(int keepDays, DateTimeOffset now)
    {
        var gone = new List<ClipItem>();
        var unpinned = 0;
        foreach (var item in _items.ToList())
        {
            if (item.Pinned) continue;
            unpinned++;
            if ((keepDays > 0 && now - item.Copied > TimeSpan.FromDays(keepDays)) || unpinned > MaxItems)
            {
                _items.Remove(item);
                gone.Add(item);
            }
        }
        return gone;
    }

    /// <summary>Items whose text or file names contain all the words searched for (any case).</summary>
    public static IEnumerable<ClipItem> Search(IEnumerable<ClipItem> items, string? query)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return items;
        return items.Where(i => i.Text is { } text && words.All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase)));
    }

    /// <summary>A short fingerprint of text (or of a picture's pixels, as bytes).</summary>
    public static string HashOf(string text) => HashOf(System.Text.Encoding.UTF8.GetBytes(text));

    public static string HashOf(ReadOnlySpan<byte> bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..32];

    // ---- Kept in a file, so the history survives signing out and restarting the computer ----

    public static ClipHistory Load(string file)
    {
        var history = new ClipHistory();
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<List<ClipItem>>(File.ReadAllText(file), Json) is { } items)
                history._items.AddRange(items.Where(i => i is not null).OrderByDescending(i => i.Copied));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // A damaged file must not take the history down: keep a copy for diagnosis and start empty.
            try { File.Copy(file, file + ".bad", overwrite: true); } catch (IOException) { }
        }
        history.Renumber();
        return history;
    }

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_items, Json));
        File.Move(temp, file, overwrite: true);
    }
}
