using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NewDesk.Core;

/// <summary>Everything the user can show, hide and move on the taskbar.</summary>
public enum BarItem
{
    Start,
    /// <summary>The program buttons. Always shown, always next to the other "main" items.</summary>
    Apps,
    /// <summary>The arrow that opens the hidden tray icons.</summary>
    TrayArrow,
    /// <summary>The tray icons kept on the bar (and the microphone / location "in use" icons).</summary>
    TrayIcons,
    Language,
    Network,
    Volume,
    Battery,
    Time,
    Date,
    /// <summary>A button that opens quick settings by itself (the Mac look's "control centre").</summary>
    ControlCenter,
    /// <summary>A button with NewDesk's menu: its settings, Windows' settings, the task manager, exit.</summary>
    Settings,
    /// <summary>The widgets board (NewDesk's own: time, notes, the computer's state, notifications).</summary>
    Widgets,
    /// <summary>A line of text of the user's own, always shown (empty: nothing shown).</summary>
    CustomText,
    /// <summary>The newest notifications in short, one after the other when there are several.</summary>
    Notifications,
    /// <summary>A thin button at the very end of the bar that shows the desktop (and brings the windows back), as in Windows.</summary>
    ShowDesktop,
    /// <summary>A button that closes every open program window (after asking).</summary>
    CloseAll,
    /// <summary>A button with a magnifying glass that opens NewDesk's file search.</summary>
    FileSearch,
}

/// <summary>
/// The parts of the bar, three in every look. Windows 11 and Android: the start of the bar, the program
/// buttons (centre or side), and the far corner. Mac: the dock (<see cref="Main"/>) and the bar at the
/// top of the screen in three: its left end, its middle and its right end.
/// </summary>
public enum BarZone
{
    Main,
    Corner,
    /// <summary>Mac look: the top bar's left end (left to right, whatever the language).</summary>
    TopLeft,
    /// <summary>Mac look: the top bar's right end (left to right, whatever the language).</summary>
    TopRight,
    /// <summary>Windows 11 and Android: the start of the bar (left, or right in Hebrew), where Windows 11 has its widgets.</summary>
    Start,
    /// <summary>Mac look: the middle of the top bar.</summary>
    TopCenter,
}

/// <summary>One item's place on the bar.</summary>
public sealed record BarSlot(BarItem Item, BarZone Zone, bool Visible);

/// <summary>Where the program buttons sit: in the middle (Windows 11) or at the start of the bar.</summary>
public enum AppsAlignment
{
    Center,
    Start,
}

/// <summary>Which date the taskbar shows.</summary>
/// <summary>The screen edge a bar sits on.</summary>
public enum BarEdge
{
    Bottom,
    Top,
    Left,
    Right,
}

public enum BarDateMode
{
    /// <summary>The Hebrew date when the calendar panel is set to the Hebrew calendar, else the usual date.</summary>
    FollowCalendar,
    Gregorian,
    Hebrew,
    /// <summary>Both, short, without the year.</summary>
    Both,
}

/// <summary>A run of neighbouring items drawn as one button (network+volume+battery, time+date).</summary>
public sealed record BarSegment(BarItem[] Items)
{
    public bool IsQuickSettings => Items.All(TaskbarLayout.IsQuickSettings);
    public bool IsClock => Items.All(TaskbarLayout.IsClock);
}

/// <summary>The order and visibility of the taskbar's items, as the user arranged them in settings.</summary>
public static class TaskbarLayout
{
    /// <summary>Windows 11's own order.</summary>
    public static IReadOnlyList<BarSlot> Default { get; } =
    [
        new(BarItem.Widgets, BarZone.Start, true),
        new(BarItem.CustomText, BarZone.Start, false),
        new(BarItem.Start, BarZone.Main, true),
        new(BarItem.FileSearch, BarZone.Main, false),
        new(BarItem.Apps, BarZone.Main, true),
        new(BarItem.Notifications, BarZone.Corner, true),
        new(BarItem.TrayArrow, BarZone.Corner, true),
        new(BarItem.TrayIcons, BarZone.Corner, true),
        new(BarItem.Language, BarZone.Corner, true),
        new(BarItem.Network, BarZone.Corner, true),
        new(BarItem.Volume, BarZone.Corner, true),
        new(BarItem.Battery, BarZone.Corner, true),
        new(BarItem.Time, BarZone.Corner, true),
        new(BarItem.Date, BarZone.Corner, true),
        new(BarItem.ControlCenter, BarZone.Corner, false),
        new(BarItem.Settings, BarZone.Corner, false),
        new(BarItem.CloseAll, BarZone.Corner, false),
        new(BarItem.ShowDesktop, BarZone.Corner, false),
    ];

    /// <summary>
    /// The Mac look: Start and the programs in the dock; at the top, the date and time at the right end
    /// and everything else at the left end, NewDesk's menu first (like the menu at the corner of a Mac).
    /// </summary>
    public static IReadOnlyList<BarSlot> MacDefault { get; } =
    [
        new(BarItem.Start, BarZone.Main, true),
        new(BarItem.Apps, BarZone.Main, true),
        new(BarItem.Settings, BarZone.TopLeft, true),
        new(BarItem.ControlCenter, BarZone.TopLeft, true),
        new(BarItem.Widgets, BarZone.TopLeft, true),
        new(BarItem.Network, BarZone.TopLeft, true),
        new(BarItem.Volume, BarZone.TopLeft, true),
        new(BarItem.Battery, BarZone.TopLeft, true),
        new(BarItem.Language, BarZone.TopLeft, true),
        new(BarItem.TrayIcons, BarZone.TopLeft, true),
        new(BarItem.TrayArrow, BarZone.TopLeft, true),
        new(BarItem.CloseAll, BarZone.TopLeft, false),
        new(BarItem.FileSearch, BarZone.TopLeft, false),
        new(BarItem.Date, BarZone.TopRight, true),
        new(BarItem.Time, BarZone.TopRight, true),
        new(BarItem.ShowDesktop, BarZone.TopRight, false),
        new(BarItem.CustomText, BarZone.TopCenter, false),
        new(BarItem.Notifications, BarZone.TopCenter, true),
    ];

    /// <summary>The parts each look has, in the order settings lists them.</summary>
    public static IReadOnlyList<BarZone> Zones(bool mac) => mac ? [BarZone.Main, BarZone.TopLeft, BarZone.TopCenter, BarZone.TopRight] : [BarZone.Start, BarZone.Main, BarZone.Corner];

    public static bool IsQuickSettings(BarItem item) => item is BarItem.Network or BarItem.Volume or BarItem.Battery;

    public static bool IsClock(BarItem item) => item is BarItem.Time or BarItem.Date;

    /// <summary>
    /// A saved layout made whole: unknown or repeated items dropped, missing ones added where Windows has
    /// them, and the program buttons always shown in the main part.
    /// </summary>
    public static List<BarSlot> Normalize(IEnumerable<BarSlot>? saved) => Normalize(saved, mac: false);

    /// <summary>The same for one look's layout (the Mac look keeps its own, with its own parts).</summary>
    public static List<BarSlot> Normalize(IEnumerable<BarSlot>? saved, bool mac)
    {
        var defaults = mac ? MacDefault : Default;
        var zones = Zones(mac);
        var result = new List<BarSlot>();
        foreach (var slot in saved ?? [])
        {
            if (!Enum.IsDefined(slot.Item) || !Enum.IsDefined(slot.Zone) || result.Any(s => s.Item == slot.Item)) continue;
            // A part this look doesn't have: the item goes where this look keeps it by default.
            var fixedSlot = zones.Contains(slot.Zone) ? slot : slot with { Zone = defaults.First(d => d.Item == slot.Item).Zone };
            result.Add(fixedSlot.Item == BarItem.Apps ? fixedSlot with { Zone = BarZone.Main, Visible = true } : fixedSlot);
        }
        foreach (var missing in defaults.Where(d => result.All(s => s.Item != d.Item)))
        {
            // After the item that comes before it in the default order, if that one is in the same part.
            var before = defaults.TakeWhile(d => d.Item != missing.Item).Reverse()
                .Select(d => result.FindIndex(s => s.Item == d.Item && s.Zone == missing.Zone))
                .FirstOrDefault(i => i >= 0, -1);
            // Else before the item that follows it there (an item new to the user lands where it belongs).
            var next = defaults.SkipWhile(d => d.Item != missing.Item).Skip(1)
                .Select(d => result.FindIndex(s => s.Item == d.Item && s.Zone == missing.Zone))
                .FirstOrDefault(i => i >= 0, -1);
            var lastOfZone = result.FindLastIndex(s => s.Zone == missing.Zone);
            var at = before >= 0 ? before + 1 : next >= 0 ? next : lastOfZone >= 0 ? lastOfZone + 1 : result.Count;
            result.Insert(at, missing);
        }
        return result;
    }

    /// <summary>The items of one part, in order.</summary>
    public static List<BarSlot> InZone(IEnumerable<BarSlot> layout, BarZone zone) => layout.Where(s => s.Zone == zone).ToList();

    /// <summary>Moves an item one place up (-1) or down (+1) among the items of its own part.</summary>
    public static List<BarSlot> Move(IReadOnlyList<BarSlot> layout, BarItem item, int direction)
    {
        var list = layout.ToList();
        var at = list.FindIndex(s => s.Item == item);
        if (at < 0) return list;
        var zone = list[at].Zone;
        var swap = at;
        do swap += Math.Sign(direction);
        while (swap >= 0 && swap < list.Count && list[swap].Zone != zone);
        if (swap < 0 || swap >= list.Count) return list;
        (list[at], list[swap]) = (list[swap], list[at]);
        return list;
    }


    /// <summary>Moves an item to the given part of the bar (it lands at that part's end).</summary>
    public static List<BarSlot> MoveToZone(IReadOnlyList<BarSlot> layout, BarItem item, BarZone zone)
    {
        var list = layout.ToList();
        var at = list.FindIndex(s => s.Item == item);
        if (at < 0 || item == BarItem.Apps || list[at].Zone == zone) return list;
        var slot = list[at] with { Zone = zone };
        list.RemoveAt(at);
        var end = list.FindLastIndex(s => s.Zone == slot.Zone);
        list.Insert(end + 1, slot);
        return list;
    }

    /// <summary>
    /// Moves items (kept together, in their order) into a part of the bar, just before another item of that
    /// part, or to its end when <paramref name="before"/> is null. The program buttons stay in the main part.
    /// </summary>
    public static List<BarSlot> MoveBefore(IReadOnlyList<BarSlot> layout, IReadOnlyList<BarItem> items, BarZone zone, BarItem? before)
    {
        var list = layout.ToList();
        if (items.Contains(BarItem.Apps) && list.FirstOrDefault(s => s.Item == BarItem.Apps) is { } apps && apps.Zone != zone) return list;
        if (before is { } b && items.Contains(b)) return list;
        var moving = items.Select(i => list.FirstOrDefault(s => s.Item == i)).Where(s => s is not null).Select(s => s! with { Zone = zone }).ToList();
        if (moving.Count == 0) return list;
        list.RemoveAll(s => items.Contains(s.Item));
        var at = before is { } target ? list.FindIndex(s => s.Item == target && s.Zone == zone) : -1;
        if (at < 0) at = list.FindLastIndex(s => s.Zone == zone) + 1;
        if (at <= 0 && list.Count > 0 && list.FindLastIndex(s => s.Zone == zone) < 0) at = list.Count;
        list.InsertRange(at, moving);
        return list;
    }

    public static List<BarSlot> SetVisible(IReadOnlyList<BarSlot> layout, BarItem item, bool visible) =>
        layout.Select(s => s.Item == item && item != BarItem.Apps ? s with { Visible = visible } : s).ToList();

    /// <summary>
    /// The visible items of one part as buttons: network, volume and battery next to each other share one
    /// button (as on Windows 11), and so do the time and the date. Items not available on this computer
    /// (no battery, one keyboard language) are left out before grouping, so their neighbours still join.
    /// </summary>
    public static List<BarSegment> Segments(IEnumerable<BarSlot> layout, BarZone zone, Func<BarItem, bool>? available = null)
    {
        var segments = new List<BarSegment>();
        var run = new List<BarItem>();
        void Flush()
        {
            if (run.Count > 0) segments.Add(new BarSegment([.. run]));
            run.Clear();
        }
        foreach (var slot in layout.Where(s => s.Zone == zone && s.Visible && (available?.Invoke(s.Item) ?? true)))
        {
            var item = slot.Item;
            var joins = run.Count > 0
                && ((IsQuickSettings(item) && IsQuickSettings(run[0])) || (IsClock(item) && IsClock(run[0])));
            if (!joins) Flush();
            run.Add(item);
            if (!IsQuickSettings(item) && !IsClock(item)) Flush();
        }
        Flush();
        return segments;
    }

    /// <summary>The bar heights offered in settings (Windows 11's is 48).</summary>
    public static IReadOnlyList<int> Heights { get; } = [32, 36, 40, 44, 48, 56, 64];

    public static int ClampHeight(int height) => Math.Clamp(height, Heights[0], Heights[^1]);

    /// <summary>Mac look: the dock's heights (the space at the bottom of the screen it takes; 72 is usual).</summary>
    public static IReadOnlyList<int> DockHeights { get; } = [56, 64, 72, 80, 88];

    public const int DefaultDockHeight = 72;

    public static int ClampDockHeight(int height) => Math.Clamp(height, DockHeights[0], DockHeights[^1]);

    /// <summary>Mac look: the top bar's heights (30 is usual).</summary>
    public static IReadOnlyList<int> TopBarHeights { get; } = [26, 30, 34, 40];

    public const int DefaultTopBarHeight = 30;

    public static int ClampTopBarHeight(int height) => Math.Clamp(height, TopBarHeights[0], TopBarHeights[^1]);
}

/// <summary>The date line on the taskbar.</summary>
public static partial class BarDate
{
    /// <summary>
    /// The culture's short date without the year, e.g. "29/11" from "dd/MM/yyyy" or "11/29" from "M/d/yyyy".
    /// </summary>
    public static string WithoutYear(string shortDatePattern)
    {
        var pattern = YearPart().Replace(shortDatePattern, "");
        pattern = pattern.Trim(' ', '/', '.', '-', ',');
        return pattern.Length == 0 ? "d/M" : pattern;
    }

    /// <summary>A Hebrew date: "כ״ט כסלו" (short, no year) or "כ״ט כסלו תשפ״ז".</summary>
    public static string? Hebrew(DateTime date, bool withYear)
    {
        try
        {
            var culture = (CultureInfo)CultureInfo.GetCultureInfo("he-IL").Clone();
            culture.DateTimeFormat.Calendar = new HebrewCalendar();
            return date.ToString(withYear ? "d MMMM yyyy" : "d MMMM", culture);
        }
        catch (Exception ex) when (ex is CultureNotFoundException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The date line for the bar. <paramref name="hebrewCalendar"/> is the calendar panel's choice.</summary>
    public static string Format(DateTime date, BarDateMode mode, bool hebrewCalendar, CultureInfo culture, bool longStyle)
    {
        if (mode == BarDateMode.FollowCalendar) mode = hebrewCalendar ? BarDateMode.Hebrew : BarDateMode.Gregorian;
        // Windows can be set to show dates in the Hebrew calendar; the "Gregorian" parts must stay Gregorian,
        // or "both" shows the Hebrew date twice.
        culture = GregorianOf(culture);
        var gregorian = longStyle ? date.ToString("ddd, d MMM", culture) : date.ToString("d", culture);
        switch (mode)
        {
            case BarDateMode.Hebrew:
                return Hebrew(date, withYear: !longStyle) is { } h
                    ? (longStyle ? date.ToString("ddd", culture) + ", " + h : h)
                    : gregorian;
            case BarDateMode.Both:
                var shortGregorian = date.ToString(WithoutYear(culture.DateTimeFormat.ShortDatePattern), culture);
                return Hebrew(date, withYear: false) is { } hs ? hs + " · " + shortGregorian : shortGregorian;
            default:
                return gregorian;
        }
    }

    /// <summary>
    /// The date for a bar at a side of the screen, which is narrow: no year and no weekday, and with
    /// both calendars the Hebrew date above the Gregorian one ("כ״ב כסלו" / "2/12").
    /// </summary>
    public static string FormatNarrow(DateTime date, BarDateMode mode, bool hebrewCalendar, CultureInfo culture)
    {
        if (mode == BarDateMode.FollowCalendar) mode = hebrewCalendar ? BarDateMode.Hebrew : BarDateMode.Gregorian;
        culture = GregorianOf(culture);
        var gregorian = date.ToString(WithoutYear(culture.DateTimeFormat.ShortDatePattern), culture);
        var hebrew = mode is BarDateMode.Hebrew or BarDateMode.Both ? Hebrew(date, withYear: false) : null;
        return mode switch
        {
            BarDateMode.Hebrew => hebrew ?? gregorian,
            BarDateMode.Both => hebrew is null ? gregorian : hebrew + "\n" + gregorian,
            _ => gregorian,
        };
    }

    /// <summary>The culture as is when it uses the Gregorian calendar, else a copy that does.</summary>
    public static CultureInfo GregorianOf(CultureInfo culture)
    {
        if (culture.DateTimeFormat.Calendar is GregorianCalendar) return culture;
        var copy = (CultureInfo)culture.Clone();
        try
        {
            var gregorian = copy.OptionalCalendars.OfType<GregorianCalendar>().FirstOrDefault() ?? new GregorianCalendar();
            copy.DateTimeFormat.Calendar = gregorian;
        }
        catch (ArgumentException)
        {
            return CultureInfo.InvariantCulture;
        }
        return copy;
    }

    [GeneratedRegex(@"[\s/.\-,]*y+[\s/.\-,]*(?=$)|^y+[\s/.\-,]*|(?<=[/.\-])y+[/.\-]")]
    private static partial Regex YearPart();
}
