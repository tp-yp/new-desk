using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NewDesk.Core;

// ---- Folders on the desktop that exist only on screen (like Android's home screen) ----

/// <summary>
/// A group of desktop icons shown as one folder tile. Nothing moves on disk: the members stay in the
/// page's folder and are only hidden from the desktop while they are in the group.
/// </summary>
public sealed class DesktopGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "";

    /// <summary>The members' icon keys (file names), in the order they show in the folder.</summary>
    public List<string> Members { get; set; } = [];

    /// <summary>The key the tile uses on the icon grid (never a file name: those can't hold ':').</summary>
    [JsonIgnore]
    public string Key => "group:" + Id;
}

/// <summary>The groups of one desktop folder, and the rules for making, filling and emptying them.</summary>
public sealed class DesktopGroupSet
{
    private readonly List<DesktopGroup> _groups;

    public DesktopGroupSet(IEnumerable<DesktopGroup>? saved = null)
    {
        _groups = [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in saved ?? [])
        {
            // An icon belongs to one group at most; a group needs two icons to be one.
            group.Members = group.Members.Where(m => !string.IsNullOrWhiteSpace(m) && seen.Add(m)).ToList();
            if (group.Members.Count >= 2) _groups.Add(group);
        }
    }

    public IReadOnlyList<DesktopGroup> Groups => _groups;

    /// <summary>Raised after any change, so the caller can save and redraw.</summary>
    public event Action? Changed;

    public DesktopGroup? GroupOf(string key) => _groups.FirstOrDefault(g => g.Members.Contains(key, StringComparer.OrdinalIgnoreCase));

    public DesktopGroup? Find(string id) => _groups.FirstOrDefault(g => g.Id == id);

    public bool IsGrouped(string key) => GroupOf(key) is not null;

    /// <summary>
    /// Puts <paramref name="keys"/> into one new group (taking them out of any group they were in).
    /// Fewer than two distinct icons make no group.
    /// </summary>
    public DesktopGroup? Create(IEnumerable<string> keys, string name)
    {
        var members = keys.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (members.Count < 2) return null;
        foreach (var key in members) TakeOut(key, notify: false);
        var group = new DesktopGroup { Name = name, Members = members };
        _groups.Add(group);
        Changed?.Invoke();
        return group;
    }

    /// <summary>Adds icons to an existing group (at its end).</summary>
    public void Add(DesktopGroup group, IEnumerable<string> keys)
    {
        if (!_groups.Contains(group)) return;
        foreach (var key in keys.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (group.Members.Contains(key, StringComparer.OrdinalIgnoreCase)) continue;
            TakeOut(key, notify: false);
            group.Members.Add(key);
        }
        Changed?.Invoke();
    }

    /// <summary>Takes an icon out of its group. A group left with one icon is undone, as on Android.</summary>
    public void Remove(string key) => TakeOut(key, notify: true);

    /// <summary>Undoes a group: all its icons show on the desktop again.</summary>
    public void Ungroup(DesktopGroup group)
    {
        if (_groups.Remove(group)) Changed?.Invoke();
    }

    public void Rename(DesktopGroup group, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == group.Name) return;
        group.Name = name;
        Changed?.Invoke();
    }

    /// <summary>An icon's file was renamed: the group keeps it under its new name.</summary>
    public void Renamed(string oldKey, string newKey)
    {
        if (GroupOf(oldKey) is not { } group) return;
        var at = group.Members.FindIndex(m => string.Equals(m, oldKey, StringComparison.OrdinalIgnoreCase));
        group.Members[at] = newKey;
        Changed?.Invoke();
    }

    private void TakeOut(string key, bool notify)
    {
        if (GroupOf(key) is not { } group) return;
        group.Members.RemoveAll(m => string.Equals(m, key, StringComparison.OrdinalIgnoreCase));
        if (group.Members.Count < 2) _groups.Remove(group);
        if (notify) Changed?.Invoke();
    }
}

// ---- Widgets on the desktop ----

public enum WidgetKind
{
    Clock,
    Today,
    Weather,
    Headlines,
    Computer,
    Notifications,
    Notes,
    Reminders,
    Timer,
    Zmanim,
    Pictures,
    Media,
    Battery,
    Web,
    Mail,
    Currency,
}

public enum WidgetSize
{
    Small,
    Large,
    Medium,
}

/// <summary>A widget the user put on a desktop page: what it is, how big, where (from the reading-start side and the top).</summary>
public sealed class PlacedWidget
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

    [JsonConverter(typeof(JsonStringEnumConverter<WidgetKind>))]
    public WidgetKind Kind { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<WidgetSize>))]
    public WidgetSize Size { get; set; } = WidgetSize.Small;

    /// <summary>The desktop page it is on.</summary>
    public string PageId { get; set; } = "";

    public double X { get; set; }
    public double Y { get; set; }

    /// <summary>The card's width the user dragged it to; null for the width of <see cref="Size"/>.</summary>
    public double? Width { get; set; }

    /// <summary>The card's height the user dragged it to; null for as tall as its content.</summary>
    public double? Height { get; set; }

    /// <summary>The widget's own text (a note's words).</summary>
    public string? Text { get; set; }

    /// <summary>The pictures widget: the folder its pictures come from.</summary>
    public string? Folder { get; set; }

    /// <summary>The pictures widget: how long each picture stays, in seconds.</summary>
    public int Seconds { get; set; } = 10;

    /// <summary>The website widget: the address it shows.</summary>
    public string? Url { get; set; }

    /// <summary>The website widget: its zoom (1 = 100%).</summary>
    public double Zoom { get; set; } = 1;

    /// <summary>The website widget: asks sites for their phone layout, which fits a small card.</summary>
    public bool Mobile { get; set; } = true;

    /// <summary>The website widget: stays on its page; links go to the user's own browser instead.</summary>
    public bool LockToSite { get; set; }
}

/// <summary>Everything NewDesk keeps about the desktop besides icon places: virtual folders and widgets.</summary>
public sealed class DesktopExtrasFile
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Desktop folder path to its groups.</summary>
    public Dictionary<string, List<DesktopGroup>> Groups { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public List<PlacedWidget> Widgets { get; set; } = [];

    public static DesktopExtrasFile Load(string file)
    {
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<DesktopExtrasFile>(File.ReadAllText(file), Json) is { } loaded)
            {
                loaded.Groups = new Dictionary<string, List<DesktopGroup>>(loaded.Groups ?? [], StringComparer.OrdinalIgnoreCase);
                loaded.Widgets ??= [];
                // A test build saved widgets with no size and no place (its grid had empty cells): they show again.
                foreach (var w in loaded.Widgets)
                {
                    if (w.Width is { } width && (!double.IsFinite(width) || width < 60)) w.Width = null;
                    if (w.Height is { } height && (!double.IsFinite(height) || height < 50)) w.Height = null;
                    if (!double.IsFinite(w.X) || w.X < 0 || w.X > 20000) w.X = 20;
                    if (!double.IsFinite(w.Y) || w.Y < 0 || w.Y > 20000) w.Y = 20;
                }
                return loaded;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
        return new DesktopExtrasFile();
    }

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, file, overwrite: true);
    }
}

// ---- Reminders ----

/// <summary>A reminder the user set: what to say and when.</summary>
public sealed class Reminder
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Text { get; set; } = "";
    public DateTime When { get; set; }

    /// <summary>A fixed reminder that comes back every day at a time of the day (its name, e.g. "שקיעה"); null for a one-time reminder.</summary>
    public string? Zman { get; set; }

    /// <summary>For a fixed reminder: how many minutes before that time.</summary>
    public int MinutesBefore { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Daily => Zman is not null;
}

public static class ReminderTime
{
    /// <summary>
    /// Reads the time the user typed for a reminder: "21:30" (today, or tomorrow when that has passed),
    /// "+10" or "10" (minutes from now). False for anything else.
    /// </summary>
    public static bool TryParse(string? input, DateTime now, out DateTime when)
    {
        when = default;
        var text = (input ?? "").Trim();
        if (text.Length == 0) return false;
        var minutesText = text.StartsWith('+') ? text[1..].Trim() : text;
        if (!text.Contains(':') && double.TryParse(minutesText, NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes))
        {
            if (minutes <= 0 || minutes > 60 * 24 * 30) return false;
            when = now.AddMinutes(minutes);
            return true;
        }
        var parts = text.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var hour) || !int.TryParse(parts[1], out var minute)
            || hour is < 0 or > 23 || minute is < 0 or > 59 || parts[1].Length != 2) return false;
        when = now.Date.AddHours(hour).AddMinutes(minute);
        if (when <= now) when = when.AddDays(1);
        return true;
    }

    /// <summary>The reminders whose time came, earliest first.</summary>
    public static List<Reminder> Due(IEnumerable<Reminder> reminders, DateTime now) =>
        reminders.Where(r => r.When <= now).OrderBy(r => r.When).ToList();
}
