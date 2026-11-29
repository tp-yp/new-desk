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
}

/// <summary>The two parts of the bar: with the program buttons (centre or side), and the far corner.</summary>
public enum BarZone
{
    Main,
    Corner,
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
        new(BarItem.Start, BarZone.Main, true),
        new(BarItem.Apps, BarZone.Main, true),
        new(BarItem.TrayArrow, BarZone.Corner, true),
        new(BarItem.TrayIcons, BarZone.Corner, true),
        new(BarItem.Language, BarZone.Corner, true),
        new(BarItem.Network, BarZone.Corner, true),
        new(BarItem.Volume, BarZone.Corner, true),
        new(BarItem.Battery, BarZone.Corner, true),
        new(BarItem.Time, BarZone.Corner, true),
        new(BarItem.Date, BarZone.Corner, true),
    ];

    public static bool IsQuickSettings(BarItem item) => item is BarItem.Network or BarItem.Volume or BarItem.Battery;

    public static bool IsClock(BarItem item) => item is BarItem.Time or BarItem.Date;

    /// <summary>
    /// A saved layout made whole: unknown or repeated items dropped, missing ones added where Windows has
    /// them, and the program buttons always shown in the main part.
    /// </summary>
    public static List<BarSlot> Normalize(IEnumerable<BarSlot>? saved)
    {
        var result = new List<BarSlot>();
        foreach (var slot in saved ?? [])
        {
            if (!Enum.IsDefined(slot.Item) || !Enum.IsDefined(slot.Zone) || result.Any(s => s.Item == slot.Item)) continue;
            result.Add(slot.Item == BarItem.Apps ? slot with { Zone = BarZone.Main, Visible = true } : slot);
        }
        foreach (var missing in Default.Where(d => result.All(s => s.Item != d.Item)))
        {
            // After the item that comes before it in Windows' order, if that one is in the same part.
            var before = Default.TakeWhile(d => d.Item != missing.Item).Reverse()
                .Select(d => result.FindIndex(s => s.Item == d.Item && s.Zone == missing.Zone))
                .FirstOrDefault(i => i >= 0, -1);
            var lastOfZone = result.FindLastIndex(s => s.Zone == missing.Zone);
            var at = before >= 0 ? before + 1 : lastOfZone >= 0 ? lastOfZone + 1 : result.Count;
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

    /// <summary>Moves an item to the other part of the bar (it lands at that part's end).</summary>
    public static List<BarSlot> SwitchZone(IReadOnlyList<BarSlot> layout, BarItem item)
    {
        var list = layout.ToList();
        var at = list.FindIndex(s => s.Item == item);
        if (at < 0 || item == BarItem.Apps) return list;
        var slot = list[at] with { Zone = list[at].Zone == BarZone.Main ? BarZone.Corner : BarZone.Main };
        list.RemoveAt(at);
        var end = list.FindLastIndex(s => s.Zone == slot.Zone);
        list.Insert(end + 1, slot);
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
    public static IReadOnlyList<int> Heights { get; } = [32, 40, 48, 56, 64];

    public static int ClampHeight(int height) => Math.Clamp(height, Heights[0], Heights[^1]);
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

    [GeneratedRegex(@"[\s/.\-,]*y+[\s/.\-,]*(?=$)|^y+[\s/.\-,]*|(?<=[/.\-])y+[/.\-]")]
    private static partial Regex YearPart();
}
