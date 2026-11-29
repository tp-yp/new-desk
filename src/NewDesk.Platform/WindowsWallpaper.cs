using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace NewDesk.Platform;

/// <summary>
/// Reads (never changes) Windows' current desktop background, so NewDesk's desktop can show the
/// same picture on pages that have no background of their own.
/// </summary>
public static partial class WindowsWallpaper
{
    /// <summary>The setting Windows broadcasts (WM_SETTINGCHANGE wParam) when the background changes.</summary>
    public const int SettingChanged = 0x0014; // SPI_SETDESKWALLPAPER

    /// <summary>The picture file, or null for a plain colour.</summary>
    public static string? PicturePath()
    {
        try
        {
            var path = CurrentSetting();
            if (path.Length > 0 && File.Exists(path)) return path;
            // Slide shows, Spotlight and pictures that were deleted after being chosen: Windows keeps
            // the picture it shows in this file.
            var transcoded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
            return File.Exists(transcoded) ? transcoded : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Write($"Wallpaper: could not read Windows' background: {ex.Message}");
            return null;
        }
    }

    /// <summary>Windows' "Choose a fit" setting: fill, fit, stretch, tile, center or span ("fill" for unknown values).</summary>
    public static string Fit()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            var style = key?.GetValue("WallpaperStyle") as string;
            var tile = key?.GetValue("TileWallpaper") as string;
            return style switch
            {
                "0" when tile == "1" => "tile",
                "0" => "center",
                "2" => "stretch",
                "6" => "fit",
                _ => "fill", // 10 = fill, 22 = span (one screen: same as fill)
            };
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return "fill";
        }
    }

    /// <summary>Windows' background colour (shown around a picture that does not fill the screen) as 0xRRGGBB.</summary>
    public static int Color()
    {
        var bgr = GetSysColor(1 /* COLOR_DESKTOP */);
        return (int)(((bgr & 0xFF) << 16) | (bgr & 0xFF00) | ((bgr >> 16) & 0xFF));
    }

    private static unsafe string CurrentSetting()
    {
        const int size = 1024;
        var buffer = stackalloc char[size];
        buffer[0] = '\0';
        return SystemParametersInfo(0x0073 /* SPI_GETDESKWALLPAPER */, size, buffer, 0) ? new string(buffer) : "";
    }

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SystemParametersInfo(uint action, uint param, char* buffer, uint winIni);

    [LibraryImport("user32.dll")]
    private static partial uint GetSysColor(int index);
}

/// <summary>Reads (never changes) Windows' "Desktop icon settings": which system icons Explorer shows on the desktop.</summary>
public static class DesktopIconSettings
{
    /// <summary>CLSID ("{...}") to 0 (shown) or 1 (hidden), for the icons the user has set.</summary>
    public static Dictionary<string, int> Read()
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel");
            if (key is null) return result;
            foreach (var name in key.GetValueNames())
                if (key.GetValue(name) is int value) result[name] = value;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"Desktop: could not read Windows' desktop icon settings: {ex.Message}");
        }
        return result;
    }
}
