using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>Small (16-pixel) icons of files and folders, as Explorer's list shows them. Free the handle with DestroyIcon.</summary>
public static partial class FileTypeIcons
{
    private const uint SHGFI_ICON = 0x100, SHGFI_SMALLICON = 0x1, SHGFI_USEFILEATTRIBUTES = 0x10;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10, FILE_ATTRIBUTE_NORMAL = 0x80;

    /// <summary>
    /// The icon of a file type (by its name only, without opening the file), or of the file itself
    /// when <paramref name="ownIcon"/> (programs, shortcuts and icons carry their own). 0 when there is none.
    /// </summary>
    public static nint Small(string path, bool folder, bool ownIcon)
    {
        var info = new FileInfo();
        var flags = SHGFI_ICON | SHGFI_SMALLICON | (ownIcon ? 0 : SHGFI_USEFILEATTRIBUTES);
        var result = SHGetFileInfo(path, folder ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL, ref info, (uint)Marshal.SizeOf<FileInfo>(), flags);
        return result != 0 ? info.hIcon : 0;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfo
    {
        public nint hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

#pragma warning disable SYSLIB1054 // the struct has strings
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
    private static extern nint SHGetFileInfo(string path, uint attributes, ref FileInfo info, uint size, uint flags);
#pragma warning restore SYSLIB1054
}
