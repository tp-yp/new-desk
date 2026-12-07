using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace NewDesk.Platform;

/// <summary>Windows' own light or dark mode (Settings, Personalization, Colors), for apps and the system together.</summary>
public static partial class WindowsColors
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static void SetLight(bool light)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key, writable: true);
            key.SetValue("AppsUseLightTheme", light ? 1 : 0, RegistryValueKind.DWord);
            key.SetValue("SystemUsesLightTheme", light ? 1 : 0, RegistryValueKind.DWord);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Log.Write($"Colors: could not switch Windows to {(light ? "light" : "dark")}: {ex.Message}");
            return;
        }
        // Programs that are open switch now, as when the change is made in Windows' settings.
        SendMessageTimeout(0xFFFF /* HWND_BROADCAST */, 0x001A /* WM_SETTINGCHANGE */, 0, "ImmersiveColorSet", 0x2 /* SMTO_ABORTIFHUNG */, 1000, out _);
        Log.Write($"Colors: Windows switched to {(light ? "light" : "dark")}.");
    }

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint SendMessageTimeout(nint hwnd, uint msg, nuint wParam, string lParam, uint flags, uint timeout, out nuint result);
}
