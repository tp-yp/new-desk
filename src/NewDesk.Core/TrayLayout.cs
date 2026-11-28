using System.Globalization;
using System.Text.Json;

namespace NewDesk.Core;

/// <summary>
/// Which tray icons stay on the bar. Like Windows 11, every other icon lives in the overflow pop-up
/// (the arrow). Kept in NewDesk's own file; the first time it starts as a copy of the icons Windows
/// shows on its own bar (read only, never written back).
/// </summary>
public static class TrayLayout
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>
    /// How an icon is remembered: by its program's file when there is one (survives restarts and
    /// title changes), else by the icon's GUID. Lower case, so comparisons are simple.
    /// </summary>
    public static string? KeyOf(string? programPath, Guid guid, string? title = null)
    {
        if (!string.IsNullOrWhiteSpace(programPath)) return programPath.Trim().ToLowerInvariant();
        if (guid != Guid.Empty) return guid.ToString("D", CultureInfo.InvariantCulture);
        // Some programs (often ones running as administrator) don't let Windows tell which file they
        // are; their tooltip's first line is then the only stable thing to remember them by.
        var first = title?.Split('\n')[0].Trim();
        return string.IsNullOrEmpty(first) ? null : "title:" + first.ToLowerInvariant();
    }

    /// <summary>Reads the list of icons kept on the bar; null if there is none yet (so the caller can import).</summary>
    public static HashSet<string>? Load(string file)
    {
        if (!File.Exists(file)) return null;
        try
        {
            var keys = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(file), Json) ?? [];
            return new HashSet<string>(keys.Select(k => k.ToLowerInvariant()), StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            File.Copy(file, file + ".bad", overwrite: true);
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    /// <summary>Writes to a temporary file first, so a crash never leaves half a file.</summary>
    public static void Save(string file, IEnumerable<string> keys)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(keys.Order(StringComparer.Ordinal).ToList(), Json));
        File.Move(temp, file, overwrite: true);
    }

    /// <summary>
    /// Windows writes program paths in its tray settings with a known-folder GUID in place of the
    /// folder ("{6D809377-...}\App\app.exe"). Replaces that GUID with the real folder, using the
    /// resolver given (null when the folder is unknown, then the path is skipped).
    /// </summary>
    public static string? ExpandKnownFolder(string? path, Func<Guid, string?> resolve)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (!path.StartsWith('{')) return path;
        var end = path.IndexOf('}');
        if (end < 0 || !Guid.TryParse(path.AsSpan(0, end + 1), out var folderId)) return null;
        var folder = resolve(folderId);
        if (string.IsNullOrEmpty(folder)) return null;
        var rest = path[(end + 1)..].TrimStart('\\', '/');
        return Path.Join(folder, rest).Replace('/', '\\');
    }
}

/// <summary>Turns raw readings into what the bar icons show.</summary>
public static class StatusLevels
{
    /// <summary>Sound waves next to the speaker: 0 (muted or silent) to 3.</summary>
    public static int VolumeWaves(double level, bool muted) =>
        muted || level <= 0.005 ? 0 : level < 0.34 ? 1 : level < 0.67 ? 2 : 3;

    /// <summary>Wi-Fi arcs lit, 1 to 4, from Windows' 0-5 signal bars (connected always shows at least one).</summary>
    public static int WifiArcs(int signalBars) => Math.Clamp((int)Math.Ceiling(signalBars * 4 / 5.0), 1, 4);

    /// <summary>Battery percentage is clamped to 0-100; Windows reports 255 when it does not know.</summary>
    public static int? BatteryPercent(byte reported) => reported > 100 ? null : reported;

    /// <summary>"3 hours 20 minutes" style remaining time, or null when Windows does not know it.</summary>
    public static (int Hours, int Minutes)? Remaining(int seconds) =>
        seconds <= 0 ? null : (seconds / 3600, seconds % 3600 / 60);
}

/// <summary>The Hebrew date shown under the clock panel's date.</summary>
public static class HebrewDate
{
    /// <summary>For example "ח' בכסלו תשפ"ז". Null if the system has no Hebrew culture data.</summary>
    public static string? Format(DateTime date)
    {
        try
        {
            var culture = (CultureInfo)CultureInfo.GetCultureInfo("he-IL").Clone();
            culture.DateTimeFormat.Calendar = new HebrewCalendar();
            return date.ToString("d MMMM yyyy", culture);
        }
        catch (Exception ex) when (ex is CultureNotFoundException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>What NewDesk shows of a Windows toast notification, read from its XML.</summary>
public sealed record ToastContent(string Title, string Body, string? LaunchUri);

public static class ToastPayload
{
    /// <summary>
    /// Reads a toast's XML: the first text line is the title, the others the body. The launch value is
    /// returned only when the toast opens a link (activationType="protocol"), the only kind NewDesk can
    /// open itself. Null when the XML is not a toast or has no text.
    /// </summary>
    public static ToastContent? Parse(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try
        {
            var doc = System.Xml.Linq.XDocument.Parse(xml.Trim('\0', ' ', '\r', '\n', '﻿'));
            var toast = doc.Root;
            if (toast is null || toast.Name.LocalName != "toast") return null;
            var binding = toast.Descendants().FirstOrDefault(e => e.Name.LocalName == "binding");
            var texts = (binding ?? toast).Descendants()
                .Where(e => e.Name.LocalName == "text" && e.Parent?.Name.LocalName is "binding" or "group" or "subgroup")
                .Select(e => e.Value.Trim())
                .Where(t => t.Length > 0)
                .ToList();
            if (texts.Count == 0) return null;
            string? launch = null;
            if (string.Equals((string?)toast.Attribute("activationType"), "protocol", StringComparison.OrdinalIgnoreCase)
                && (string?)toast.Attribute("launch") is { Length: > 0 } uri
                && Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
                && parsed.Scheme is not ("file" or "javascript"))
                launch = uri;
            return new ToastContent(texts[0], string.Join(Environment.NewLine, texts.Skip(1)), launch);
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>Windows stores times as FILETIME (100 ns ticks since 1601, UTC).</summary>
    public static DateTime FromFileTime(long fileTime) =>
        fileTime > 0 && fileTime < DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTimeUtc(fileTime).ToLocalTime() : DateTime.Now;
}

/// <summary>One day in the month view.</summary>
public sealed record CalendarDay(DateTime Date, string Main, string Secondary, bool InMonth, bool IsToday);

/// <summary>
/// A month for the clock panel, in the Gregorian or the Hebrew calendar. In Hebrew mode the month,
/// its title and every day follow the Hebrew calendar, with the Gregorian day small underneath;
/// in Gregorian mode it is the other way round.
/// </summary>
public static class MonthGrid
{
    private static readonly HebrewCalendar Hebrew = new();

    private static CultureInfo? HebrewCulture()
    {
        try
        {
            var c = (CultureInfo)CultureInfo.GetCultureInfo("he-IL").Clone();
            c.DateTimeFormat.Calendar = Hebrew;
            return c;
        }
        catch (Exception ex) when (ex is CultureNotFoundException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The Hebrew calendar can only be shown if the system has Hebrew culture data.</summary>
    public static bool HebrewAvailable => HebrewCulture() is not null;

    /// <summary>First day of the month that contains <paramref name="date"/>.</summary>
    public static DateTime MonthStart(DateTime date, bool hebrew) =>
        hebrew ? date.Date.AddDays(1 - Hebrew.GetDayOfMonth(date)) : new DateTime(date.Year, date.Month, 1);

    public static DateTime NextMonth(DateTime monthStart, bool hebrew) =>
        hebrew ? monthStart.AddDays(Hebrew.GetDaysInMonth(Hebrew.GetYear(monthStart), Hebrew.GetMonth(monthStart))) : monthStart.AddMonths(1);

    public static DateTime PreviousMonth(DateTime monthStart, bool hebrew) => MonthStart(monthStart.AddDays(-1), hebrew);

    public static string Title(DateTime monthStart, bool hebrew, CultureInfo culture) =>
        hebrew && HebrewCulture() is { } he ? monthStart.ToString("MMMM yyyy", he) : monthStart.ToString("Y", culture);

    /// <summary>The Hebrew day of the month in letters (for example ט"ו).</summary>
    public static string HebrewDay(DateTime date) => HebrewCulture() is { } he ? date.ToString("%d", he) : "";

    /// <summary>Six weeks starting on the culture's first day of the week, covering the month.</summary>
    public static List<CalendarDay> Days(DateTime monthStart, bool hebrew, CultureInfo culture, DateTime today)
    {
        var first = culture.DateTimeFormat.FirstDayOfWeek;
        var offset = ((int)monthStart.DayOfWeek - (int)first + 7) % 7;
        var start = monthStart.AddDays(-offset);
        var next = NextMonth(monthStart, hebrew);
        var days = new List<CalendarDay>(42);
        for (var i = 0; i < 42; i++)
        {
            var d = start.AddDays(i);
            var gregorian = d.Day.ToString(culture);
            var hebrewDay = HebrewDay(d);
            days.Add(new CalendarDay(d,
                hebrew ? hebrewDay : gregorian,
                hebrew ? gregorian : hebrewDay,
                d >= monthStart && d < next,
                d == today.Date));
        }
        return days;
    }

    /// <summary>Short weekday names in display order.</summary>
    public static List<string> WeekdayNames(CultureInfo culture)
    {
        var first = (int)culture.DateTimeFormat.FirstDayOfWeek;
        var names = culture.DateTimeFormat.ShortestDayNames;
        return Enumerable.Range(0, 7).Select(i => names[(first + i) % 7]).ToList();
    }
}
