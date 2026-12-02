using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>One item of an item's own shell menu: its text, Windows' name for it, its picture, and its sub-items.</summary>
public sealed record ShellMenuEntry(uint Id, string Text, string? Verb, nint Bitmap, bool Enabled, bool IsSeparator, IReadOnlyList<ShellMenuEntry> Children);

/// <summary>
/// The shell menu Explorer shows for files (with the items other programs add to it, such as 7-Zip,
/// antivirus scans or "Send to"), read into a list so NewDesk can show it in its own menu and run the
/// item the user picks. Keep it alive until the menu closes, then dispose it.
/// </summary>
public sealed partial class ShellMenu : IDisposable
{
    private const uint FirstId = 1, LastId = 0x7FFF;
    private readonly List<nint> _ids = [];
    private object? _array, _menuObject;
    private nint _menu;
    private readonly nint _owner;

    public IReadOnlyList<ShellMenuEntry> Entries { get; private set; } = [];

    private ShellMenu(nint owner) => _owner = owner;

    /// <summary>The menu of these items (all in one folder), or null when Windows has none.</summary>
    public static ShellMenu? For(IReadOnlyList<string> paths, nint owner)
    {
        var shellMenu = new ShellMenu(owner);
        try
        {
            foreach (var path in paths)
                if (SHParseDisplayName(path, 0, out var id, 0, out _) == 0 && id != 0) shellMenu._ids.Add(id);
            if (shellMenu._ids.Count == 0) { shellMenu.Dispose(); return null; }
            if (SHCreateShellItemArrayFromIDLists((uint)shellMenu._ids.Count, [.. shellMenu._ids], out shellMenu._array) != 0
                || shellMenu._array is not IShellItemArray items) { shellMenu.Dispose(); return null; }
            items.BindToHandler(0, BhidSfUiObject, IidContextMenu, out shellMenu._menuObject);
            if (shellMenu._menuObject is not IContextMenu contextMenu) { shellMenu.Dispose(); return null; }
            shellMenu._menu = CreatePopupMenu();
            contextMenu.QueryContextMenu(shellMenu._menu, 0, FirstId, LastId, 0 /* CMF_NORMAL */);
            shellMenu.Entries = shellMenu.Read(shellMenu._menu, depth: 0);
            return shellMenu;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            Log.Write($"Shell menu: could not read: {ex.Message}");
            shellMenu.Dispose();
            return null;
        }
    }

    /// <summary>Runs an item the user picked.</summary>
    public void Invoke(ShellMenuEntry entry)
    {
        if (_menuObject is not IContextMenu contextMenu) return;
        var info = new CMINVOKECOMMANDINFOEX
        {
            cbSize = (uint)Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
            fMask = 0x4000, // CMIC_MASK_UNICODE
            hwnd = _owner,
            lpVerb = (nint)(entry.Id - FirstId),
            lpVerbW = (nint)(entry.Id - FirstId),
            nShow = 1,
        };
        var result = contextMenu.InvokeCommand(ref info);
        if (result != 0) Log.Write($"Shell menu: \"{entry.Text}\" failed: 0x{result:X}.");
    }

    private List<ShellMenuEntry> Read(nint menu, int depth)
    {
        var list = new List<ShellMenuEntry>();
        var count = GetMenuItemCount(menu);
        for (var i = 0; i < count; i++)
        {
            var buffer = Marshal.AllocHGlobal(1024);
            try
            {
                var info = new MENUITEMINFO
                {
                    cbSize = (uint)Marshal.SizeOf<MENUITEMINFO>(),
                    fMask = MIIM_FTYPE | MIIM_ID | MIIM_STATE | MIIM_SUBMENU | MIIM_STRING | MIIM_BITMAP,
                    dwTypeData = buffer,
                    cch = 511,
                };
                if (!GetMenuItemInfo(menu, (uint)i, true, ref info)) continue;
                if ((info.fType & MFT_SEPARATOR) != 0)
                {
                    list.Add(new ShellMenuEntry(0, "", null, 0, false, true, []));
                    continue;
                }
                var text = Marshal.PtrToStringUni(buffer) ?? "";
                var children = new List<ShellMenuEntry>();
                if (info.hSubMenu != 0 && depth < 3)
                {
                    // Some handlers fill a sub-menu only when it is about to open (as "Send to" does).
                    if (_menuObject is IContextMenu2 menu2)
                    {
                        try { menu2.HandleMenuMsg(0x0117 /* WM_INITMENUPOPUP */, info.hSubMenu, i); }
                        catch (Exception ex) when (ex is COMException or InvalidCastException) { }
                    }
                    children = Read(info.hSubMenu, depth + 1);
                }
                var verb = info.hSubMenu == 0 && info.wID >= FirstId && info.wID <= LastId ? VerbOf(info.wID - FirstId) : null;
                var enabled = (info.fState & MFS_DISABLED) == 0;
                list.Add(new ShellMenuEntry(info.wID, text, verb, info.hbmpItem, enabled, false, children));
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return list;
    }

    private string? VerbOf(uint offset)
    {
        if (_menuObject is not IContextMenu contextMenu) return null;
        var buffer = Marshal.AllocHGlobal(512);
        try
        {
            Marshal.WriteInt16(buffer, 0);
            return contextMenu.GetCommandString((nint)offset, 4 /* GCS_VERBW */, 0, buffer, 255) == 0 ? Marshal.PtrToStringUni(buffer) : null;
        }
        catch (Exception ex) when (ex is COMException or AccessViolationException) { return null; }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public void Dispose()
    {
        if (_menu != 0) { DestroyMenu(_menu); _menu = 0; }
        if (_menuObject is not null) { Marshal.ReleaseComObject(_menuObject); _menuObject = null; }
        if (_array is not null) { Marshal.ReleaseComObject(_array); _array = null; }
        foreach (var id in _ids) Marshal.FreeCoTaskMem(id);
        _ids.Clear();
    }

    // ---- Declarations ----

    private static readonly Guid IidContextMenu = new("000214E4-0000-0000-C000-000000000046");
    private static readonly Guid BhidSfUiObject = new("3981E225-F559-11D3-8E3A-00C04F6837D5");
    private const uint MIIM_STATE = 0x1, MIIM_ID = 0x2, MIIM_SUBMENU = 0x4, MIIM_STRING = 0x40, MIIM_BITMAP = 0x80, MIIM_FTYPE = 0x100;
    private const uint MFT_SEPARATOR = 0x800, MFS_DISABLED = 0x3;

    [StructLayout(LayoutKind.Sequential)]
    private struct MENUITEMINFO
    {
        public uint cbSize;
        public uint fMask;
        public uint fType;
        public uint fState;
        public uint wID;
        public nint hSubMenu;
        public nint hbmpChecked;
        public nint hbmpUnchecked;
        public nint dwItemData;
        public nint dwTypeData;
        public uint cch;
        public nint hbmpItem;
    }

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

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(nint idCmd, uint type, nint reserved, nint name, uint max);
    }

    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(nint idCmd, uint type, nint reserved, nint name, uint max);
        [PreserveSig] int HandleMenuMsg(uint msg, nint wParam, nint lParam);
    }

    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        void BindToHandler(nint bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid handler, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, [MarshalAs(UnmanagedType.Interface)] out object result);
    }

#pragma warning disable SYSLIB1054 // COM interface marshalling needs DllImport, not LibraryImport.
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, nint bindContext, out nint pidl, uint attributesIn, out uint attributesOut);

    [DllImport("shell32.dll")]
    private static extern int SHCreateShellItemArrayFromIDLists(uint count, nint[] ids, [MarshalAs(UnmanagedType.Interface)] out object array);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMenuItemInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMenuItemInfo(nint menu, uint item, [MarshalAs(UnmanagedType.Bool)] bool byPosition, ref MENUITEMINFO info);
#pragma warning restore SYSLIB1054

    [LibraryImport("user32.dll")]
    private static partial int GetMenuItemCount(nint menu);

    [LibraryImport("user32.dll")]
    private static partial nint CreatePopupMenu();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyMenu(nint menu);
}
