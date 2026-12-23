using System.Text.Json;
using System.Text.Json.Serialization;

namespace NewDesk.Core;

/// <summary>How a background picture fills the screen.</summary>
public enum WallpaperFit
{
    /// <summary>Covers the whole screen, cropping the edges (Windows' "Fill").</summary>
    Fill,
    /// <summary>The whole picture, with bars at the sides if needed ("Fit").</summary>
    Fit,
    /// <summary>Stretched to the screen's shape ("Stretch").</summary>
    Stretch,
    /// <summary>Actual size in the middle ("Center").</summary>
    Center,
    /// <summary>Repeated ("Tile").</summary>
    Tile,
}

/// <summary>
/// One desktop page, like one Android home screen: a folder whose contents are shown as icons,
/// and optionally its own background picture. <see cref="Folder"/> null means Windows' own Desktop.
/// <see cref="Wallpaper"/> null means Windows' current background. <see cref="Id"/> never changes,
/// even when the page is renamed or moved; the page's own taskbar pins are kept under it.
/// </summary>
public sealed record DesktopPage(string Name, string? Folder = null, string? Wallpaper = null, WallpaperFit Fit = WallpaperFit.Fill, string? Id = null)
{
    /// <summary>A folder whose pictures take turns as the background (instead of <see cref="Wallpaper"/>).</summary>
    public string? PicturesFolder { get; init; }

    /// <summary>How often the picture changes, in minutes.</summary>
    public int PicturesMinutes { get; init; } = PictureRotation.DefaultMinutes;

    /// <summary>The pictures come in a mixed order, not by name.</summary>
    public bool PicturesShuffle { get; init; }

    /// <summary>How many times the user asked for the next picture.</summary>
    public int PicturesSkip { get; init; }

    /// <summary>The page has a background of its own, not Windows'.</summary>
    [JsonIgnore]
    public bool HasOwnBackground => Wallpaper is not null || PicturesFolder is not null;

    public bool IsWindowsDesktop => string.IsNullOrWhiteSpace(Folder);
}

/// <summary>
/// The user's desktop pages and which one is showing. Always holds at least one page and a valid
/// current index, whatever the file it was read from contains. Kept in NewDesk's own file;
/// nothing here touches Windows' settings.
/// </summary>
public sealed class DesktopSet
{
    public const string DefaultName = "שולחן העבודה";

    private readonly List<DesktopPage> _pages;

    public DesktopSet(IEnumerable<DesktopPage>? pages = null, int current = 0, bool enabled = true)
    {
        var given = (pages ?? []).Where(p => p is not null).ToList();
        IdsAdded = given.Any(p => string.IsNullOrWhiteSpace(p.Id));
        _pages = given.Select(Clean).ToList();
        if (_pages.Count == 0)
        {
            _pages.Add(Clean(new DesktopPage(DefaultName)));
            IdsAdded = true;
        }
        Current = Math.Clamp(current, 0, _pages.Count - 1);
        Enabled = enabled;
    }

    public IReadOnlyList<DesktopPage> Pages => _pages;

    /// <summary>Some page had no ID yet (an older file, or a new set) and got one: save, so it keeps it.</summary>
    public bool IdsAdded { get; }

    public int Current { get; private set; }

    public DesktopPage CurrentPage => _pages[Current];

    /// <summary>NewDesk's desktop is shown (off: Windows' own desktop shows, as before).</summary>
    public bool Enabled { get; set; }

    public int Count => _pages.Count;

    /// <summary>Shows another page. Past either end it wraps around, like a carousel. Returns whether it changed.</summary>
    public bool Step(int direction)
    {
        if (_pages.Count < 2 || direction == 0) return false;
        Current = ((Current + Math.Sign(direction)) % _pages.Count + _pages.Count) % _pages.Count;
        return true;
    }

    public bool Show(int index)
    {
        if (index < 0 || index >= _pages.Count || index == Current) return false;
        Current = index;
        return true;
    }

    /// <summary>Adds a page right after the current one and shows it.</summary>
    public void Add(DesktopPage page)
    {
        _pages.Insert(Current + 1, Clean(page));
        Current++;
    }

    public void ReplaceCurrent(DesktopPage page) => _pages[Current] = Clean(page);

    /// <summary>Removes the current page (never the last one left); the page before it shows.</summary>
    public bool RemoveCurrent()
    {
        if (_pages.Count < 2) return false;
        _pages.RemoveAt(Current);
        Current = Math.Max(0, Current - 1);
        return true;
    }

    /// <summary>Moves the current page one place earlier or later; it stays the current page.</summary>
    public bool MoveCurrent(int direction)
    {
        var target = Current + Math.Sign(direction);
        if (direction == 0 || target < 0 || target >= _pages.Count) return false;
        (_pages[Current], _pages[target]) = (_pages[target], _pages[Current]);
        Current = target;
        return true;
    }

    /// <summary>A name for a new page that no page has yet ("Desktop 2", "Desktop 3"...).</summary>
    public string NextName()
    {
        for (var n = _pages.Count + 1; ; n++)
        {
            var name = $"{DefaultName} {n}";
            if (!_pages.Any(p => string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase))) return name;
        }
    }

    private static DesktopPage Clean(DesktopPage page) => page with
    {
        Name = string.IsNullOrWhiteSpace(page.Name) ? DefaultName : page.Name.Trim(),
        Folder = string.IsNullOrWhiteSpace(page.Folder) ? null : page.Folder.Trim(),
        Wallpaper = string.IsNullOrWhiteSpace(page.Wallpaper) ? null : page.Wallpaper.Trim(),
        PicturesFolder = string.IsNullOrWhiteSpace(page.PicturesFolder) ? null : page.PicturesFolder.Trim(),
        PicturesMinutes = Math.Clamp(page.PicturesMinutes, 1, 7 * 1440),
        PicturesSkip = Math.Max(0, page.PicturesSkip),
        Fit = Enum.IsDefined(page.Fit) ? page.Fit : WallpaperFit.Fill,
        Id = string.IsNullOrWhiteSpace(page.Id) ? Guid.NewGuid().ToString("N") : page.Id.Trim(),
    };

    // ---- File ----

    private sealed record FileModel(bool Enabled, int Current, List<DesktopPage>? Pages);

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Reads the file. Missing or damaged gives null (the caller then starts with defaults).</summary>
    public static DesktopSet? Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var model = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(file), Json);
            return model is null ? null : new DesktopSet(model.Pages, model.Current, model.Enabled);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Writes the file through a temporary copy, so a crash mid-write never leaves half a file.</summary>
    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(new FileModel(Enabled, Current, _pages), Json));
        File.Move(temp, file, overwrite: true);
    }
}

/// <summary>
/// Turns a touchpad's two-finger sideways swipe (a stream of small horizontal scroll steps) into
/// at most one page change per swipe, like flipping Android home screens.
/// </summary>
public sealed class SwipeTracker
{
    /// <summary>Scroll amount that counts as a swipe: two mouse-wheel notches' worth.</summary>
    public const int Threshold = 240;

    /// <summary>After a page change, a new swipe is not taken for at least this long.</summary>
    public static readonly TimeSpan Cooldown = TimeSpan.FromMilliseconds(400);

    /// <summary>A pause this long between scroll steps ends a swipe (touchpads keep sending steps while it glides on).</summary>
    public static readonly TimeSpan Idle = TimeSpan.FromMilliseconds(250);

    private int _sum;
    private bool _armed = true;
    private DateTime _last = DateTime.MinValue;
    private DateTime _blockedUntil = DateTime.MinValue;

    /// <summary>Feeds one horizontal scroll step. Returns +1 (scrolled right), -1 (left) or 0 (no page change).</summary>
    public int Add(int delta, DateTime now)
    {
        if (now - _last > Idle)
        {
            // A new swipe. The one that just changed the page (and its glide) is over.
            _sum = 0;
            _armed = now >= _blockedUntil;
        }
        _last = now;
        if (!_armed) return 0;
        _sum += delta;
        if (Math.Abs(_sum) < Threshold) return 0;
        var result = Math.Sign(_sum);
        _sum = 0;
        _armed = false; // one page per swipe
        _blockedUntil = now + Cooldown;
        return result;
    }
}

/// <summary>
/// Which items of Windows' desktop namespace belong on the desktop. Windows' own Desktop folder also
/// holds This PC, Libraries, Control Panel, the user's folder and more; Explorer shows only the files
/// in the two Desktop folders plus the system icons chosen in "Desktop icon settings" (by default just
/// the Recycle Bin). NewDesk shows the same.
/// </summary>
public static class DesktopItems
{
    public const string RecycleBin = "{645FF040-5081-101B-9F08-00AA002F954E}";
    public const string UserFolder = "{59031A47-3F72-44A7-89C5-5595FE6B30EE}";

    /// <param name="path">The item's parsing name: a file path, or "::{CLSID}" for a system item.</param>
    /// <param name="desktopFolders">The user's and the public Desktop folder.</param>
    /// <param name="hidden">Windows' "Desktop icon settings" value for a CLSID: 0 shown, 1 hidden, null not set.</param>
    public static bool Show(string path, IEnumerable<string> desktopFolders, string? userProfile, Func<string, int?> hidden)
    {
        if (string.IsNullOrEmpty(path)) return false;
        if (path.StartsWith("::{", StringComparison.Ordinal))
        {
            var end = path.IndexOf('}', 3);
            if (end < 0 || end + 1 != path.Length) return false; // nested system items never sit on the desktop
            var clsid = path[2..(end + 1)];
            return hidden(clsid) is { } value ? value == 0 : string.Equals(clsid, RecycleBin, StringComparison.OrdinalIgnoreCase);
        }
        var trimmed = Trim(path);
        if (userProfile is not null && string.Equals(trimmed, Trim(userProfile), StringComparison.OrdinalIgnoreCase))
            return hidden(UserFolder) == 0;
        // Windows paths, whatever system the tests run on.
        var slash = trimmed.LastIndexOfAny(['\\', '/']);
        if (slash <= 0) return false;
        var parent = trimmed[..slash];
        return desktopFolders.Any(d => string.Equals(Trim(d), parent, StringComparison.OrdinalIgnoreCase));
    }

    private static string Trim(string path) => path.TrimEnd('\\', '/');
}
