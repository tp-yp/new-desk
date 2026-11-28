using System.Runtime.InteropServices;
using Microsoft.Win32;
using NewDesk.Core;

namespace NewDesk.Platform;

/// <summary>
/// Reads which tray icons the user chose to show on Windows' own bar (Settings &gt; Personalization &gt;
/// Taskbar &gt; Other system tray icons), so NewDesk can start with the same choice. Read only.
/// </summary>
public static partial class TraySettings
{
    public static string LayoutFile { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "tray.json");

    /// <summary>The program files of the icons Windows shows on its bar, as layout keys.</summary>
    public static List<string> WindowsPromoted()
    {
        var result = new List<string>();
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
            if (root is null) return result;
            foreach (var name in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(name);
                if (key?.GetValue("IsPromoted") is not int promoted || promoted == 0) continue;
                var path = TrayLayout.ExpandKnownFolder(key.GetValue("ExecutablePath") as string, KnownFolder);
                if (TrayLayout.KeyOf(path, Guid.Empty) is { } k) result.Add(k);
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Log.Write($"Tray: could not read Windows' tray settings: {ex.Message}");
        }
        return result;
    }

    private static string? KnownFolder(Guid id) => KnownFolders.Resolve(id);
}

/// <summary>Windows' special folders by their ID (Program Files, System32...).</summary>
public static partial class KnownFolders
{
    public static string? Resolve(Guid id)
    {
        if (SHGetKnownFolderPath(ref id, 0, 0, out var path) != 0) return null;
        try { return Marshal.PtrToStringUni(path); }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(ref Guid id, uint flags, nint token, out nint path);
}
