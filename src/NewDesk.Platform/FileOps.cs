using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>
/// Copy, move, rename and delete through Windows' own file operation, so the user gets Windows'
/// usual progress window, "replace or skip" questions, the Recycle Bin and Ctrl+Z undo in Explorer.
/// Each operation runs on its own thread, so a long copy never freezes NewDesk.
/// </summary>
public static partial class FileOps
{
    private const uint FO_MOVE = 1, FO_COPY = 2, FO_DELETE = 3, FO_RENAME = 4;
    private const ushort FOF_RENAMEONCOLLISION = 0x8, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_WANTNUKEWARNING = 0x4000;

    public static void Copy(IReadOnlyList<string> paths, string folder) =>
        Run(FO_COPY, paths, folder,
            // Copying into the folder the files are already in makes "name - Copy", as in Explorer.
            paths.All(p => SameFolder(Path.GetDirectoryName(p), folder)) ? (ushort)(FOF_ALLOWUNDO | FOF_RENAMEONCOLLISION) : FOF_ALLOWUNDO);

    public static void Move(IReadOnlyList<string> paths, string folder)
    {
        var moving = paths.Where(p => !SameFolder(Path.GetDirectoryName(p), folder)).ToList();
        if (moving.Count > 0) Run(FO_MOVE, moving, folder, FOF_ALLOWUNDO);
    }

    /// <summary>To the Recycle Bin, or gone for good (Shift+Delete, with Windows' question first).</summary>
    public static void Delete(IReadOnlyList<string> paths, bool permanently) =>
        Run(FO_DELETE, paths, null, permanently ? (ushort)0 : (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING));

    public static void Rename(string path, string newName)
    {
        var folder = Path.GetDirectoryName(path);
        if (folder is null) return;
        Run(FO_RENAME, [path], Path.Combine(folder, newName), FOF_ALLOWUNDO);
    }

    /// <summary>Whether a name can be used for a file (no \ / : * ? " &lt; &gt; |, not empty or dots only).</summary>
    public static bool IsValidName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Trim('.').Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) < 0;

    public static bool SameFolder(string? a, string? b) =>
        a is not null && b is not null
        && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    public static bool SameDrive(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>Windows' Properties window for a file or folder.</summary>
    public static void ShowProperties(string path)
    {
        if (!SHObjectProperties(0, 2 /* SHOP_FILEPATH */, path, null)) Log.Write($"Could not show properties of {path}.");
    }

    /// <summary>Windows' Properties window for several items together (their shell item IDs, from the desktop).</summary>
    public static void ShowProperties(nint[] absoluteIds)
    {
        if (absoluteIds.Length == 0) return;
        var iid = new Guid("0000010e-0000-0000-C000-000000000046"); // IDataObject
        if (SHCreateDataObject(0, (uint)absoluteIds.Length, absoluteIds, 0, in iid, out var data) != 0 || data == 0)
        {
            Log.Write("Could not show properties of the selection.");
            return;
        }
        try
        {
            var result = SHMultiFileProperties(data, 0);
            if (result != 0) Log.Write($"Properties of the selection failed: 0x{result:X}.");
        }
        finally { Marshal.Release(data); }
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHCreateDataObject(nint folder, uint count, nint[] ids, nint inner, in Guid iid, out nint data);

    [LibraryImport("shell32.dll")]
    private static partial int SHMultiFileProperties(nint data, uint flags);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SHObjectProperties(nint hwnd, uint type, string name, string? page);

    /// <summary>A name for a new item in the folder that is not taken: "New folder", "New folder (2)"...</summary>
    public static string FreeName(string folder, string name)
    {
        var candidate = name;
        for (var n = 2; File.Exists(Path.Combine(folder, candidate)) || Directory.Exists(Path.Combine(folder, candidate)); n++)
            candidate = $"{name} ({n})";
        return candidate;
    }

    /// <summary>Orders names the way Explorer does ("file 2" before "file 10").</summary>
    public static int CompareNames(string? a, string? b) => StrCmpLogicalW(a ?? "", b ?? "");

    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int StrCmpLogicalW(string a, string b);

    private static void Run(uint func, IReadOnlyList<string> paths, string? to, ushort flags)
    {
        if (paths.Count == 0) return;
        var from = string.Join('\0', paths) + "\0\0";
        var target = to is null ? null : to + "\0\0";
        var thread = new Thread(() =>
        {
            try
            {
                var op = new SHFILEOPSTRUCT { wFunc = func, pFrom = from, pTo = target, fFlags = flags };
                var result = SHFileOperation(ref op);
                if (result != 0 && !op.fAnyOperationsAborted)
                    Log.Write($"File operation {func} on {paths.Count} item(s) failed: 0x{result:X}.");
            }
            catch (Exception ex)
            {
                Log.Write($"File operation {func} failed: {ex.Message}");
            }
        }) { IsBackground = true, Name = "NewDesk file operation" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public nint hwnd;
        public uint wFunc;
        public string? pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public nint hNameMappings;
        public string? lpszProgressTitle;
    }

#pragma warning disable SYSLIB1054 // the struct holds strings, which needs classic marshalling
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
#pragma warning restore SYSLIB1054
}
