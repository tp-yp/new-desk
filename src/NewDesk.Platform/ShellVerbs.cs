using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>A program Windows offers in "Open with" for a file type.</summary>
/// <param name="Id">Windows' name for the handler (used to run it later).</param>
public sealed record OpenWithApp(string Id, string Name, string? IconPath, int IconIndex);

/// <summary>
/// Windows' own "Open with" and "Properties", done the way Explorer does them: through the shell's
/// association handlers and the items' context menu, so they work for every file type and for
/// several items together.
/// </summary>
public static partial class ShellVerbs
{
    private static readonly Guid IidContextMenu = new("000214E4-0000-0000-C000-000000000046");
    private static readonly Guid IidShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    private static readonly Guid IidDataObject = new("0000010E-0000-0000-C000-000000000046");
    private static readonly Guid BhidSfUiObject = new("3981E225-F559-11D3-8E3A-00C04F6837D5");
    private static readonly Guid BhidDataObject = new("B8C0BD9F-ED24-455C-83E6-D5390C4FE8C4");

    // ---- Properties ----

    /// <summary>
    /// Windows' Properties window for one or more items. Items of one folder share one window (for
    /// several folders it shows their total size, as in Explorer); items of different folders get one window per folder.
    /// </summary>
    public static void ShowProperties(IReadOnlyList<string> paths, nint owner)
    {
        if (paths.Count == 0) return;
        if (paths.Count == 1)
        {
            FileOps.ShowProperties(paths[0]);
            return;
        }
        foreach (var group in paths.GroupBy(p => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(p)) ?? "", StringComparer.OrdinalIgnoreCase))
        {
            var list = group.ToList();
            if (list.Count == 1) FileOps.ShowProperties(list[0]);
            else if (!InvokeVerb(list, "properties", owner)) Log.Write($"Properties of {list.Count} items failed.");
        }
    }

    /// <summary>Runs a verb of the items' shell context menu, as if picked from Explorer's menu. The items must share a folder.</summary>
    private static bool InvokeVerb(IReadOnlyList<string> paths, string verb, nint owner)
    {
        var ids = new List<nint>();
        object? array = null, menuObject = null;
        nint menu = 0, verbAnsi = 0, verbWide = 0;
        try
        {
            foreach (var path in paths)
            {
                if (SHParseDisplayName(path, 0, out var id, 0, out _) == 0 && id != 0) ids.Add(id);
                else Log.Write($"Shell verb: could not find {path}.");
            }
            if (ids.Count == 0) return false;
            if (SHCreateShellItemArrayFromIDLists((uint)ids.Count, [.. ids], out array) != 0 || array is not IShellItemArray items) return false;
            items.BindToHandler(0, BhidSfUiObject, IidContextMenu, out menuObject);
            if (menuObject is not IContextMenu contextMenu) return false;
            menu = CreatePopupMenu();
            // Handlers only fill in their verbs once asked for the menu.
            contextMenu.QueryContextMenu(menu, 0, 1, 0x7FFF, 0 /* CMF_NORMAL */);
            verbAnsi = Marshal.StringToHGlobalAnsi(verb);
            verbWide = Marshal.StringToHGlobalUni(verb);
            var info = new CMINVOKECOMMANDINFOEX
            {
                cbSize = (uint)Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
                fMask = 0x4000, // CMIC_MASK_UNICODE
                hwnd = owner,
                lpVerb = verbAnsi,
                lpVerbW = verbWide,
                nShow = 1, // SW_SHOWNORMAL
            };
            var result = contextMenu.InvokeCommand(ref info);
            if (result != 0) Log.Write($"Shell verb {verb} failed: 0x{result:X}.");
            return result == 0;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            Log.Write($"Shell verb {verb} failed: {ex.Message}");
            return false;
        }
        finally
        {
            if (menu != 0) DestroyMenu(menu);
            if (verbAnsi != 0) Marshal.FreeHGlobal(verbAnsi);
            if (verbWide != 0) Marshal.FreeHGlobal(verbWide);
            if (menuObject is not null) Marshal.ReleaseComObject(menuObject);
            if (array is not null) Marshal.ReleaseComObject(array);
            foreach (var id in ids) Marshal.FreeCoTaskMem(id);
        }
    }

    // ---- Open with ----

    /// <summary>The programs Windows recommends for this file's type, as in Explorer's "Open with" list.</summary>
    public static List<OpenWithApp> OpenWithApps(string path)
    {
        var result = new List<OpenWithApp>();
        var extension = Path.GetExtension(path);
        if (string.IsNullOrEmpty(extension)) return result;
        IEnumAssocHandlers? handlers = null;
        try
        {
            if (SHAssocEnumHandlers(extension, 1 /* ASSOC_FILTER_RECOMMENDED */, out handlers) != 0 || handlers is null) return result;
            while (handlers.Next(1, out var handler, out var fetched) == 0 && fetched == 1 && handler is not null)
            {
                try
                {
                    handler.GetName(out var id);
                    handler.GetUIName(out var name);
                    string? iconPath = null;
                    var iconIndex = 0;
                    try { handler.GetIconLocation(out iconPath, out iconIndex); }
                    catch (COMException) { }
                    if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(name) && !result.Any(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)))
                        result.Add(new OpenWithApp(id, name, string.IsNullOrEmpty(iconPath) ? null : iconPath, iconIndex));
                }
                catch (COMException) { }
                finally { Marshal.ReleaseComObject(handler); }
                if (result.Count >= 12) break;
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            Log.Write($"Open with: could not list programs for {extension}: {ex.Message}");
        }
        finally
        {
            if (handlers is not null) Marshal.ReleaseComObject(handlers);
        }
        return result;
    }

    /// <summary>Opens the file with one of the programs from <see cref="OpenWithApps"/>.</summary>
    public static bool OpenWith(string path, string appId)
    {
        IEnumAssocHandlers? handlers = null;
        try
        {
            if (SHAssocEnumHandlers(Path.GetExtension(path), 1, out handlers) != 0 || handlers is null) return false;
            while (handlers.Next(1, out var handler, out var fetched) == 0 && fetched == 1 && handler is not null)
            {
                try
                {
                    handler.GetName(out var id);
                    if (!string.Equals(id, appId, StringComparison.OrdinalIgnoreCase)) continue;
                    var data = DataObjectOf(path);
                    if (data == 0) return false;
                    try
                    {
                        Popups.AllowAnyForeground();
                        var result = handler.Invoke(data);
                        if (result != 0) Log.Write($"Open with {appId} failed: 0x{result:X}.");
                        return result == 0;
                    }
                    finally { Marshal.Release(data); }
                }
                finally { Marshal.ReleaseComObject(handler); }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            Log.Write($"Open with {appId} failed: {ex.Message}");
        }
        finally
        {
            if (handlers is not null) Marshal.ReleaseComObject(handlers);
        }
        return false;
    }

    /// <summary>Windows' "How do you want to open this file?" box; the file opens with the program picked there.</summary>
    public static void ChooseOpenWith(string path, nint owner)
    {
        var file = Marshal.StringToCoTaskMemUni(path);
        try
        {
            var info = new OPENASINFO
            {
                pcszFile = file,
                // OAIF_ALLOW_REGISTRATION | OAIF_REGISTER_EXT | OAIF_EXEC: "always use this app" works, then the file opens.
                oaifInFlags = 0x1 | 0x2 | 0x4,
            };
            Popups.AllowAnyForeground();
            var result = SHOpenWithDialog(owner, ref info);
            // Cancelling the box is not a failure.
            if (result != 0 && result != unchecked((int)0x800704C7)) Log.Write($"Open with box for {path} failed: 0x{result:X}.");
        }
        finally { Marshal.FreeCoTaskMem(file); }
    }

    /// <summary>A small icon from "file,index" (the caller destroys it with <see cref="DestroyIcon"/>), or 0.</summary>
    public static nint SmallIcon(string file, int index)
    {
        try
        {
            var path = Environment.ExpandEnvironmentVariables(file.Trim('"'));
            var small = new nint[1];
            return ExtractIconEx(path, index, null, small, 1) > 0 ? small[0] : 0;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException)
        {
            return 0;
        }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DestroyIcon(nint icon);

    private static nint DataObjectOf(string path)
    {
        if (SHCreateItemFromParsingName(path, 0, IidShellItem, out var obj) != 0 || obj is not IShellItemRaw item) return 0;
        try
        {
            return item.BindToHandler(0, BhidDataObject, IidDataObject, out var data) == 0 ? data : 0;
        }
        finally { Marshal.ReleaseComObject(obj); }
    }

    // ---- Declarations ----

    [StructLayout(LayoutKind.Sequential)]
    private struct CMINVOKECOMMANDINFOEX
    {
        public uint cbSize;
        public uint fMask;
        public nint hwnd;
        public nint lpVerb;
        public nint lpParameters;
        public nint lpDirectory;
        public int nShow;
        public uint dwHotKey;
        public nint hIcon;
        public nint lpTitle;
        public nint lpVerbW;
        public nint lpParametersW;
        public nint lpDirectoryW;
        public nint lpTitleW;
        public int ptX;
        public int ptY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OPENASINFO
    {
        public nint pcszFile;
        public nint pcszClass;
        public int oaifInFlags;
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(nint idCmd, uint type, nint reserved, nint name, uint max);
    }

    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        void BindToHandler(nint bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid handler, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, [MarshalAs(UnmanagedType.Interface)] out object result);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemRaw
    {
        [PreserveSig] int BindToHandler(nint bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid handler, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, out nint result);
    }

    [ComImport, Guid("973810AE-9599-4B88-9E4D-6EE98C9552DA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumAssocHandlers
    {
        [PreserveSig] int Next(uint count, out IAssocHandler handler, out uint fetched);
    }

    [ComImport, Guid("F04061AC-1659-4A3F-A954-775AA57FC083"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAssocHandler
    {
        void GetName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void GetUIName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] out string path, out int index);
        [PreserveSig] int IsRecommended();
        [PreserveSig] int MakeDefault([MarshalAs(UnmanagedType.LPWStr)] string description);
        [PreserveSig] int Invoke(nint dataObject);
    }

#pragma warning disable SYSLIB1054 // COM interface marshalling needs DllImport, not LibraryImport.
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, nint bindContext, out nint pidl, uint attributesIn, out uint attributesOut);

    [DllImport("shell32.dll")]
    private static extern int SHCreateShellItemArrayFromIDLists(uint count, nint[] ids, [MarshalAs(UnmanagedType.Interface)] out object array);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, [MarshalAs(UnmanagedType.Interface)] out object item);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHAssocEnumHandlers(string extension, int filter, out IEnumAssocHandlers handlers);

    [DllImport("shell32.dll")]
    private static extern int SHOpenWithDialog(nint owner, ref OPENASINFO info);
#pragma warning restore SYSLIB1054

    [LibraryImport("shell32.dll", EntryPoint = "ExtractIconExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint ExtractIconEx(string file, int index, nint[]? large, nint[]? small, uint count);

    [LibraryImport("user32.dll")]
    private static partial nint CreatePopupMenu();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyMenu(nint menu);
}
