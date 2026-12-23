using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>
/// The text Windows shows when the mouse rests on a file on its own desktop (type, size, date changed; for a
/// shortcut its comment or place; for a picture its dimensions...), in Windows' language. Read-only.
/// Can be slow (a network drive, a file's own handler): call from an STA worker thread.
/// </summary>
public static class InfoTips
{
    private static readonly Guid IidShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    private static readonly Guid IidQueryInfo = new("00021500-0000-0000-C000-000000000046");
    private static readonly Guid BhidUiObject = new("3981E225-F559-11D3-8E3A-00C04F6837D5"); // BHID_SFUIObject
    private const uint UseSlowTip = 0x8; // QITIPF_USESLOWTIP: whatever takes longer to read as well

    /// <summary>The user's choice in Windows' folder options ("show pop-up description for folder and desktop items").</summary>
    public static bool Wanted
    {
        get
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
                return key?.GetValue("ShowInfoTip") is not 0;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return true; }
        }
    }

    /// <summary>The tip for a file, a folder or a system icon ("::{...}"), or null when Windows has none.</summary>
    public static string? Read(string path)
    {
        object? item = null, info = null;
        try
        {
            if (SHCreateItemFromParsingName(path, 0, IidShellItem, out item) != 0) return null;
            if (((IShellItem)item).BindToHandler(0, BhidUiObject, IidQueryInfo, out info) != 0) return null;
            if (((IQueryInfo)info).GetInfoTip(UseSlowTip, out var text) != 0 || text == 0) return null;
            try { return Marshal.PtrToStringUni(text)?.Trim() is { Length: > 0 } tip ? tip : null; }
            finally { Marshal.FreeCoTaskMem(text); }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"Desktop: no info tip for an item: {ex.Message}");
            return null;
        }
        finally
        {
            if (info is not null) Marshal.ReleaseComObject(info);
            if (item is not null) Marshal.ReleaseComObject(item);
        }
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid handler, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, [MarshalAs(UnmanagedType.Interface)] out object result);
    }

    [ComImport, Guid("00021500-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IQueryInfo
    {
        [PreserveSig] int GetInfoTip(uint flags, out nint text);
        [PreserveSig] int GetInfoFlags(out uint flags);
    }

#pragma warning disable SYSLIB1054 // COM interface marshalling needs DllImport, not LibraryImport.
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, [MarshalAs(UnmanagedType.Interface)] out object item);
#pragma warning restore SYSLIB1054
}
