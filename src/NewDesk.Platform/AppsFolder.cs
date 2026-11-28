using System.Runtime.InteropServices;
using NewDesk.Core;

namespace NewDesk.Platform;

/// <summary>
/// Lists the programs in Windows' Apps folder (shell:AppsFolder), which is exactly what Windows'
/// own Start menu shows under "All apps": desktop programs and Store apps alike. Read-only.
/// Call from an STA thread.
/// </summary>
public static class AppsFolder
{
    private static readonly Guid IidShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    private static readonly Guid IidEnumShellItems = new("70629033-E363-4A28-A567-0DB78006E6D7");
    private static readonly Guid IidPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    private static readonly Guid BhidEnumItems = new("94F60519-2850-4924-AA5A-D15E84868039");
    private static PropertyKey TargetPathKey = new(new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), 2); // System.Link.TargetParsingPath
    private static PropertyKey AppIdKey = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);      // System.AppUserModel.ID

    private const uint SigdnNormalDisplay = 0;
    private const uint SigdnParentRelativeParsing = 0x80018001;

    public static List<StartApp> List()
    {
        var apps = new List<StartApp>();
        var hr = SHCreateItemFromParsingName("shell:AppsFolder", 0, IidShellItem, out var folderObj);
        if (hr != 0) throw new COMException("Could not open the Apps folder", hr);
        var folder = (IShellItem)folderObj;
        object? enumObj = null;
        try
        {
            folder.BindToHandler(0, BhidEnumItems, IidEnumShellItems, out enumObj);
            var items = (IEnumShellItems)enumObj;
            while (items.Next(1, out var item, out var fetched) == 0 && fetched == 1)
            {
                try
                {
                    if (Read(item) is { } app) apps.Add(app);
                }
                catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
                {
                    Log.Write($"Start: skipped an app that could not be read: {ex.Message}");
                }
                finally { Marshal.ReleaseComObject(item); }
            }
        }
        finally
        {
            if (enumObj is not null) Marshal.ReleaseComObject(enumObj);
            Marshal.ReleaseComObject(folder);
        }
        return apps;
    }

    /// <summary>
    /// The shortcuts in the Start menu's Programs folders (the user's and everyone's), with the folder
    /// each sits in, so programs can be shown in folders like Windows does. Read-only.
    /// </summary>
    public static List<StartLink> StartLinks()
    {
        var links = new List<StartLink>();
        var folderNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            var programs = Environment.GetFolderPath(root);
            if (!Directory.Exists(programs)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(programs, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Start: could not list {programs}: {ex.Message}"); continue; }

            foreach (var file in files)
            {
                var relative = Path.GetRelativePath(programs, file);
                var parts = relative.Split(Path.DirectorySeparatorChar);
                var top = parts.Length > 1 ? parts[0] : null;
                string? folderName = null;
                if (top is not null && !folderNames.TryGetValue(top, out folderName))
                    folderName = folderNames[top] = DisplayNameOf(Path.Combine(programs, top)) ?? top;

                ShellLinkInfo? info = null;
                try { info = ShellLinks.Read(File.ReadAllBytes(file)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                var name = DisplayNameOf(file) ?? Path.GetFileNameWithoutExtension(file);
                links.Add(new StartLink(file, top, folderName, name, info?.FilePath, info?.AppUserModelId));
            }
        }
        return links;
    }

    /// <summary>The name Windows shows for a file or folder (translated via desktop.ini where there is a translation).</summary>
    private static string? DisplayNameOf(string path)
    {
        if (SHCreateItemFromParsingName(path, 0, IidShellItem, out var obj) != 0) return null;
        try { return DisplayName((IShellItem)obj, SigdnNormalDisplay); }
        finally { Marshal.ReleaseComObject(obj); }
    }

    /// <summary>
    /// Files the user opened recently, newest first, from Windows' Recent folder (the same list
    /// Windows' Start and File Explorer show). Read-only; shortcuts to missing files are skipped.
    /// </summary>
    public static List<string> RecentFiles(int limit)
    {
        var recent = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        var result = new List<string>();
        if (!Directory.Exists(recent)) return result;
        try
        {
            var links = new DirectoryInfo(recent).EnumerateFiles("*.lnk")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(limit * 6);
            foreach (var link in links)
            {
                var target = ShellLinks.Read(File.ReadAllBytes(link.FullName))?.FilePath;
                if (target is null || !File.Exists(target) || result.Contains(target, StringComparer.OrdinalIgnoreCase)) continue;
                result.Add(target);
                if (result.Count == limit) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Start: could not read recent files: {ex.Message}");
        }
        return result;
    }

    private static StartApp? Read(IShellItem item)
    {
        var id = DisplayName(item, SigdnParentRelativeParsing);
        var name = DisplayName(item, SigdnNormalDisplay);
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) return null;

        string? target = null, appId = null;
        if (item is IShellItem2 item2 && item2.GetPropertyStore(0, IidPropertyStore, out var storeObj) == 0)
        {
            try
            {
                var store = (IPropertyStore)storeObj;
                target = ReadString(store, ref TargetPathKey);
                appId = ReadString(store, ref AppIdKey);
            }
            finally { Marshal.ReleaseComObject(storeObj); }
        }
        return new StartApp(id, name, string.IsNullOrWhiteSpace(target) ? null : target, string.IsNullOrWhiteSpace(appId) ? null : appId);
    }

    private static string? DisplayName(IShellItem item, uint sigdn)
    {
        if (item.GetDisplayName(sigdn, out var ptr) != 0 || ptr == 0) return null;
        try { return Marshal.PtrToStringUni(ptr); }
        finally { Marshal.FreeCoTaskMem(ptr); }
    }

    private static string? ReadString(IPropertyStore store, ref PropertyKey key)
    {
        var value = default(PropVariant);
        try
        {
            if (store.GetValue(ref key, out value) != 0) return null;
            return value.Type == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(value.Pointer) : null;
        }
        finally { PropVariantClear(ref value); }
    }

    // ---- COM declarations ----

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid format, uint id)
    {
        public Guid Format = format;
        public uint Id = id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type;
        public ushort Reserved1, Reserved2, Reserved3;
        public nint Pointer;
        public nint Pointer2;
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid handler, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, [MarshalAs(UnmanagedType.Interface)] out object result);
        void GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint sigdn, out nint name);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport, Guid("7E9FB0D3-919F-4307-AB2E-9B1860310C93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem2
    {
        void BindToHandler(nint bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid handler, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, [MarshalAs(UnmanagedType.Interface)] out object result);
        void GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint sigdn, out nint name);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(IShellItem other, uint hint, out int order);
        [PreserveSig] int GetPropertyStore(int flags, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, [MarshalAs(UnmanagedType.Interface)] out object store);
    }

    [ComImport, Guid("70629033-E363-4A28-A567-0DB78006E6D7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint count, out IShellItem item, out uint fetched);
        [PreserveSig] int Skip(uint count);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IEnumShellItems copy);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

#pragma warning disable SYSLIB1054 // COM interface marshalling needs DllImport, not LibraryImport.
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, [MarshalAs(UnmanagedType.Interface)] out object item);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);
#pragma warning restore SYSLIB1054
}
