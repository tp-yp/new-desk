using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using NewDesk.Core;

namespace NewDesk.Platform;

/// <summary>
/// Reads the programs pinned to Windows' taskbar, once, to start NewDesk's own pin list from them.
/// Only reads: Windows' pins are never changed, and NewDesk keeps its pins in its own file.
/// </summary>
public static class WindowsPins
{
    public static string PinFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "pinned.json");

    private static readonly string ShortcutFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

    public static List<PinnedApp> Import()
    {
        var found = new List<(int Position, PinnedApp Pin)>();
        byte[]? order = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband", writable: false);
            order = key?.GetValue("Favorites") as byte[];
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"Pins: could not read Windows' pin order: {ex.Message}");
        }

        if (Directory.Exists(ShortcutFolder))
        {
            foreach (var file in Directory.EnumerateFiles(ShortcutFolder, "*.lnk"))
            {
                var link = ShellLinks.Read(File.ReadAllBytes(file));
                var name = Path.GetFileNameWithoutExtension(file);
                var target = link?.FilePath is { } p && p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p : null;
                var position = order is null ? -1 : PinList.PositionOf(order, Path.GetFileName(file));
                found.Add((position < 0 ? int.MaxValue : position, new PinnedApp(file, link?.AppUserModelId, target, name)));
            }
        }
        if (order is not null)
        {
            foreach (var (position, appId) in PinList.StoreAppIds(order))
            {
                if (found.Any(f => string.Equals(f.Pin.AppUserModelId, appId, StringComparison.OrdinalIgnoreCase))) continue;
                found.Add((position, new PinnedApp(StoreAppPath(appId), appId, null, StoreAppName(appId))));
            }
        }
        var pins = found.OrderBy(f => f.Position).Select(f => f.Pin).ToList();
        Log.Write($"Pins: imported {pins.Count} from Windows: {string.Join(", ", pins.Select(p => p.Name))}");
        return pins;
    }

    public static string StoreAppPath(string appUserModelId) => @"shell:AppsFolder\" + appUserModelId;

    /// <summary>The name Windows shows for an app in its Apps folder.</summary>
    public static string StoreAppName(string appUserModelId)
    {
        if (SHParseDisplayName(StoreAppPath(appUserModelId), 0, out var pidl, 0, out _) == 0 && pidl != 0)
        {
            try
            {
                if (SHGetNameFromIDList(pidl, 0, out var name) == 0)
                {
                    var text = Marshal.PtrToStringUni(name);
                    Marshal.FreeCoTaskMem(name);
                    if (!string.IsNullOrEmpty(text)) return text;
                }
            }
            finally { Marshal.FreeCoTaskMem(pidl); }
        }
        return appUserModelId.Split('_')[0].Split('.').Last();
    }

    /// <summary>A pin for a running program, built from what its window tells us.</summary>
    public static PinnedApp ForWindow(string? appUserModelId, string? exePath, bool isStoreApp)
    {
        if (!string.IsNullOrEmpty(appUserModelId) && (isStoreApp || appUserModelId.Contains('!')))
            return new PinnedApp(StoreAppPath(appUserModelId), appUserModelId, null, StoreAppName(appUserModelId));
        var exe = exePath ?? "";
        string? description = null;
        try { description = FileVersionInfo.GetVersionInfo(exe).FileDescription; } catch (FileNotFoundException) { }
        return new PinnedApp(exe, string.IsNullOrEmpty(appUserModelId) ? null : appUserModelId, exe,
            string.IsNullOrWhiteSpace(description) ? Path.GetFileNameWithoutExtension(exe) : description);
    }

    public static void Launch(PinnedApp pin)
    {
        try
        {
            var start = pin.LaunchPath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                ? new ProcessStartInfo("explorer.exe", pin.LaunchPath)
                : new ProcessStartInfo(pin.LaunchPath) { UseShellExecute = true };
            Process.Start(start)?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write($"Pins: could not open {pin.LaunchPath}: {ex.Message}");
        }
    }

    /// <summary>The 32 px icon Windows shows for a pin, as an HICON to free with <see cref="JumpLists.DestroyIcon"/>, or 0.</summary>
    public static nint LargeIcon(PinnedApp pin)
    {
        if (SHParseDisplayName(pin.LaunchPath, 0, out var pidl, 0, out _) != 0 || pidl == 0) return 0;
        try
        {
            var info = default(FileInfo);
            return SHGetFileInfo(pidl, 0, ref info, (uint)Marshal.SizeOf<FileInfo>(), 0x100 | 0x0 | 0x8 /* ICON | LARGEICON | PIDL */) != 0 ? info.Icon : 0;
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfo
    {
        public nint Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

#pragma warning disable SYSLIB1054
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, nint bindContext, out nint pidl, uint attributesIn, out uint attributesOut);

    [DllImport("shell32.dll")]
    private static extern int SHGetNameFromIDList(nint pidl, int sigdn, out nint name);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfo(nint pidl, uint attributes, ref FileInfo info, uint size, uint flags);
#pragma warning restore SYSLIB1054
}
