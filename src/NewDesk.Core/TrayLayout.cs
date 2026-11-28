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
    public static string? KeyOf(string? programPath, Guid guid)
    {
        if (!string.IsNullOrWhiteSpace(programPath)) return programPath.Trim().ToLowerInvariant();
        return guid == Guid.Empty ? null : guid.ToString("D", CultureInfo.InvariantCulture);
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
