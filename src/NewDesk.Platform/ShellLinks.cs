using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace NewDesk.Platform;

/// <summary>What one jump list entry points to, read from its shortcut.</summary>
/// <param name="FilePath">The target on disk, if it is a file or folder.</param>
/// <param name="IdList">Windows' own address of the target (works for non-file places too).</param>
public sealed record ShellLinkInfo(
    string? Title, string? Description, string? FilePath, string? Arguments, string? WorkingDirectory,
    string? IconPath, int IconIndex, byte[]? IdList, bool IsSeparator, string? AppUserModelId = null);

/// <summary>
/// Reads serialized shortcuts with Windows' own shortcut object (CLSID_ShellLink), so every detail of
/// the format is handled by Windows itself. Read-only: nothing is written or resolved on disk.
/// </summary>
public static class ShellLinks
{
    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");
    private static PropertyKey TitleKey = new(new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), 2);
    private static PropertyKey SeparatorKey = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 6);
    private static PropertyKey AppIdKey = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);

    public static ShellLinkInfo? Read(byte[] link)
    {
        object? obj = null;
        try
        {
            obj = Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidShellLink, throwOnError: true)!)!;
            ((IPersistStream)obj).Load(SHCreateMemStream(link, (uint)link.Length));
            var shellLink = (IShellLinkW)obj;

            var path = new StringBuilder(1024);
            shellLink.GetPath(path, path.Capacity, 0, 0);
            var args = new StringBuilder(4096);
            shellLink.GetArguments(args, args.Capacity);
            var dir = new StringBuilder(1024);
            shellLink.GetWorkingDirectory(dir, dir.Capacity);
            var icon = new StringBuilder(1024);
            shellLink.GetIconLocation(icon, icon.Capacity, out var iconIndex);
            var description = new StringBuilder(1024);
            try { shellLink.GetDescription(description, description.Capacity); } catch (COMException) { }

            byte[]? idList = null;
            string? displayName = null;
            shellLink.GetIDList(out var pidl);
            if (pidl != 0)
            {
                try
                {
                    idList = new byte[ILGetSize(pidl)];
                    Marshal.Copy(pidl, idList, 0, idList.Length);
                    if (SHGetNameFromIDList(pidl, 0 /* SIGDN_NORMALDISPLAY */, out var name) == 0)
                    {
                        displayName = Marshal.PtrToStringUni(name);
                        Marshal.FreeCoTaskMem(name);
                    }
                }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }

            string? title = null, appId = null;
            var separator = false;
            if (obj is IPropertyStore store)
            {
                title = ReadString(store, ref TitleKey);
                separator = ReadBool(store, ref SeparatorKey);
                appId = ReadString(store, ref AppIdKey);
            }

            return new ShellLinkInfo(
                Title: IndirectString(NullIfEmpty(title)) ?? NullIfEmpty(displayName) ?? Path.GetFileNameWithoutExtension(NullIfEmpty(path.ToString())),
                Description: IndirectString(NullIfEmpty(description.ToString())),
                FilePath: NullIfEmpty(path.ToString()),
                Arguments: NullIfEmpty(args.ToString()),
                WorkingDirectory: NullIfEmpty(dir.ToString()),
                IconPath: NullIfEmpty(icon.ToString()),
                IconIndex: iconIndex,
                IdList: idList,
                IsSeparator: separator,
                AppUserModelId: NullIfEmpty(appId));
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException or InvalidOperationException)
        {
            Log.Write($"Jump list: could not read a shortcut: {ex.Message}");
            return null;
        }
        finally
        {
            if (obj is not null) Marshal.FinalReleaseComObject(obj);
        }
    }

    /// <summary>Turns "@dll,-123" style references into the text they stand for.</summary>
    public static string? IndirectString(string? text)
    {
        if (text is null || !text.StartsWith('@')) return text;
        var buffer = new StringBuilder(1024);
        return SHLoadIndirectString(text, buffer, buffer.Capacity, 0) == 0 ? buffer.ToString() : text;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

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

    private static bool ReadBool(IPropertyStore store, ref PropertyKey key)
    {
        var value = default(PropVariant);
        try
        {
            // VT_BOOL keeps VARIANT_TRUE (-1) in the low 16 bits.
            return store.GetValue(ref key, out value) == 0 && value.Type == 11 && (short)value.Pointer != 0;
        }
        finally { PropVariantClear(ref value); }
    }

    // ---- COM and Win32 declarations ----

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

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, nint findData, uint flags);
        void GetIDList(out nint pidl);
        void SetIDList(nint pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int cch, out int iconIndex);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int iconIndex);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(nint hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, Guid("00000109-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistStream
    {
        void GetClassID(out Guid clsid);
        [PreserveSig] int IsDirty();
        void Load(IStream stream);
        void Save(IStream stream, [MarshalAs(UnmanagedType.Bool)] bool clearDirty);
        void GetSizeMax(out long size);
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
    [DllImport("shlwapi.dll")]
    private static extern IStream SHCreateMemStream(byte[] data, uint size);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder output, int cch, nint reserved);

    [DllImport("shell32.dll")]
    private static extern uint ILGetSize(nint pidl);

    [DllImport("shell32.dll")]
    private static extern int SHGetNameFromIDList(nint pidl, int sigdn, out nint name);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);
#pragma warning restore SYSLIB1054
}
