using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NewDesk.Core;

/// <summary>A program pinned to NewDesk's taskbar.</summary>
/// <param name="LaunchPath">What to open: a shortcut, a program, or "shell:AppsFolder\..." for Store apps.</param>
/// <param name="AppUserModelId">The program's ID, used to match its open windows to the pin.</param>
/// <param name="TargetPath">The program's executable, used to match windows of programs without an ID.</param>
public sealed record PinnedApp(string LaunchPath, string? AppUserModelId, string? TargetPath, string Name);

public static partial class PinList
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Reads the pin file; null if there is none yet (so the caller can import Windows' pins).</summary>
    public static List<PinnedApp>? Load(string file)
    {
        if (!File.Exists(file)) return null;
        try
        {
            return JsonSerializer.Deserialize<List<PinnedApp>>(File.ReadAllText(file), Json) ?? [];
        }
        catch (JsonException)
        {
            // A damaged file must not take the bar down: keep a copy for diagnosis and start empty.
            File.Copy(file, file + ".bad", overwrite: true);
            return [];
        }
    }

    /// <summary>Writes the whole list to a temporary file first, so a crash never leaves half a file.</summary>
    public static void Save(string file, IEnumerable<PinnedApp> pins)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(pins.ToList(), Json));
        File.Move(temp, file, overwrite: true);
    }

    /// <summary>
    /// Which pin a window belongs to, or -1. The program's ID decides when there is one; the executable
    /// is only compared when the window or the pin has no ID (so a browser's web apps, which share the
    /// browser's executable but have their own IDs, don't land on the browser's pin).
    /// </summary>
    public static int IndexOf(IReadOnlyList<PinnedApp> pins, string? appUserModelId, string? exePath)
    {
        for (var i = 0; i < pins.Count; i++)
            if (!string.IsNullOrEmpty(appUserModelId) && string.Equals(pins[i].AppUserModelId, appUserModelId, StringComparison.OrdinalIgnoreCase))
                return i;
        for (var i = 0; i < pins.Count; i++)
        {
            var pin = pins[i];
            if ((string.IsNullOrEmpty(appUserModelId) || string.IsNullOrEmpty(pin.AppUserModelId))
                && !string.IsNullOrEmpty(exePath)
                && string.Equals(pin.TargetPath, exePath, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Store apps Windows has pinned without a shortcut file appear in its pin data only as their IDs
    /// ("Package.Family_publisherid!App"). Returns them with their position in the data.
    /// </summary>
    public static IEnumerable<(int Position, string AppUserModelId)> StoreAppIds(byte[] pinData)
    {
        var found = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (text, shift) in AsText(pinData))
            foreach (Match m in StoreAppId().Matches(text))
                if (!found.TryGetValue(m.Value, out var at) || at > m.Index * 2 + shift)
                    found[m.Value] = m.Index * 2 + shift;
        return found.Select(f => (f.Value, f.Key)).OrderBy(f => f.Value);
    }

    /// <summary>Where a shortcut's file name appears in Windows' pin data (which is in bar order), or -1.</summary>
    public static int PositionOf(byte[] pinData, string fileName)
    {
        var best = -1;
        foreach (var (text, shift) in AsText(pinData))
        {
            var i = text.IndexOf(fileName, StringComparison.OrdinalIgnoreCase);
            if (i >= 0 && (best < 0 || i * 2 + shift < best)) best = i * 2 + shift;
        }
        return best;
    }

    /// <summary>The data read as UTF-16 from an even and from an odd start, since strings may sit at either.</summary>
    private static IEnumerable<(string Text, int Shift)> AsText(byte[] data)
    {
        for (var shift = 0; shift < 2 && shift < data.Length; shift++)
            yield return (Encoding.Unicode.GetString(data, shift, (data.Length - shift) & ~1), shift);
    }

    [GeneratedRegex(@"[A-Za-z0-9][A-Za-z0-9.\-]*_[a-z0-9]{13}![A-Za-z0-9.\-]+")]
    private static partial Regex StoreAppId();
}

/// <summary>Where a taskbar button dragged by the user may land.</summary>
public static class TaskOrder
{
    /// <summary>
    /// The place a dragged button goes. Pinned buttons come first on the bar (their order is saved);
    /// the other running programs follow them. A button moves only inside its own part.
    /// </summary>
    public static int DropIndex(int from, int to, int pinnedCount, int count)
    {
        var pinned = from < pinnedCount;
        var first = pinned ? 0 : pinnedCount;
        var last = pinned ? pinnedCount - 1 : count - 1;
        return Math.Clamp(to, first, Math.Max(first, last));
    }

    public static List<T> Move<T>(IReadOnlyList<T> items, int from, int to)
    {
        var list = items.ToList();
        var item = list[from];
        list.RemoveAt(from);
        list.Insert(Math.Clamp(to, 0, list.Count), item);
        return list;
    }
}
