using System.Diagnostics;
using System.Runtime.InteropServices;
using NewDesk.Core.JumpLists;

namespace NewDesk.Platform;

public enum JumpListSectionKind
{
    Pinned,
    Recent,
    Frequent,
    Custom,
    Tasks,
}

public sealed record JumpListItem(ShellLinkInfo Link, bool IsDocument);

/// <param name="Name">The program's own name for a Custom section; null for the others.</param>
public sealed record JumpListSection(JumpListSectionKind Kind, string? Name, IReadOnlyList<JumpListItem> Items);

/// <summary>
/// A program's jump list, read the way Windows' taskbar shows it: pinned items, then the program's
/// own sections (or Windows' Recent list if it has none), then its tasks. Everything here only
/// reads Windows' jump list files; nothing is changed.
/// </summary>
public static class JumpLists
{
    public const int MaxItemsPerSection = 10;

    private static readonly string RecentFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Recent");

    private static readonly Guid[] KnownFolderIds =
    [
        new("1AC14E77-02E7-4E5D-B744-2EB1AE5198B7"), // System
        new("D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27"), // SystemX86
        new("F38BF404-1D43-42F2-9305-67DE0B28FC23"), // Windows
        new("6D809377-6AF0-444B-8957-A3773F02200E"), // ProgramFilesX64
        new("7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E"), // ProgramFilesX86
        new("905E63B6-C1BF-494E-B29C-65B732D3D21A"), // ProgramFiles
        new("6365D5A7-0F0D-45E5-87F6-0DA56B6A4F7D"), // ProgramFilesCommonX64
        new("DE974D24-D9C6-4D3E-BF91-F4455120B917"), // ProgramFilesCommonX86
        new("5CD7AEE2-2219-4A67-B85D-6C9CE15660CB"), // UserProgramFiles
        new("F1B32785-6FBA-4FCF-9D55-7B8E7F157091"), // LocalAppData
        new("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D"), // RoamingAppData
        new("62AB5D82-FDC1-4DC3-A9DD-070D1D495D97"), // ProgramData
        new("5E6C858F-0E22-4760-9AFE-EA3317B67173"), // Profile
    ];

    private static IReadOnlyList<(Guid, string)>? _knownFolders;

    /// <summary>Reads the jump list of a program, identified by its AppUserModelID and/or executable.</summary>
    public static IReadOnlyList<JumpListSection> Read(string? appUserModelId, string? exePath)
    {
        try
        {
            var found = FindAppId(appUserModelId, exePath);
            if (found is not { } appId) return [];
            var hash = AppIdHash.Of(appId);
            var automatic = ReadAutomatic(hash);
            var custom = ReadCustom(hash);
            Log.Write($"Jump list: {exePath} -> \"{appId}\" ({hash}): {automatic.Count} remembered item(s), {custom.Count} section(s) of its own.");
            return Compose(automatic, custom, appId);
        }
        catch (Exception ex)
        {
            // A jump list is a convenience: any problem means the menu shows without it.
            Log.Write($"Jump list for {appUserModelId ?? exePath}: {ex.GetType().Name}: {ex.Message}");
            return [];
        }
    }

    public const string ExplorerAppId = "Microsoft.Windows.Explorer";

    private static string? FindAppId(string? appUserModelId, string? exePath)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrEmpty(appUserModelId)) candidates.Add(appUserModelId);
        // File Explorer windows don't report an ID, but Explorer keeps its list (Quick access pins and
        // frequent folders) under this fixed one. The ID from its path holds only a stale leftover list.
        if (IsExplorer(exePath)) candidates.Add(ExplorerAppId);
        if (!string.IsNullOrEmpty(exePath)) candidates.AddRange(AppIdHash.ImplicitCandidates(exePath, KnownFolders()));

        foreach (var candidate in candidates)
        {
            var hash = AppIdHash.Of(candidate);
            if (File.Exists(AutomaticPath(hash)) || File.Exists(CustomPath(hash))) return candidate;
        }
        return null;
    }

    public static bool IsExplorer(string? exePath) =>
        !string.IsNullOrEmpty(exePath)
        && string.Equals(exePath, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), StringComparison.OrdinalIgnoreCase);

    private static string AutomaticPath(string hash) => Path.Combine(RecentFolder, "AutomaticDestinations", hash + ".automaticDestinations-ms");
    private static string CustomPath(string hash) => Path.Combine(RecentFolder, "CustomDestinations", hash + ".customDestinations-ms");

    /// <summary>Reads the whole file into memory, sharing it, because Windows may be writing it.</summary>
    private static byte[]? ReadShared(string path)
    {
        if (!File.Exists(path)) return null;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > 16 * 1024 * 1024) return null;
        using var copy = new MemoryStream();
        file.CopyTo(copy);
        return copy.ToArray();
    }

    private static IReadOnlyList<DestListEntry> ReadAutomatic(string hash)
    {
        try
        {
            var bytes = ReadShared(AutomaticPath(hash));
            if (bytes is null) return [];
            using var stream = new MemoryStream(bytes, writable: false);
            return AutomaticDestinations.Read(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or InvalidDataException or EndOfStreamException or ArgumentException)
        {
            Log.Write($"Jump list: could not read recent items ({hash}): {ex.Message}");
            return [];
        }
    }

    private static IReadOnlyList<CustomCategory> ReadCustom(string hash)
    {
        try
        {
            var bytes = ReadShared(CustomPath(hash));
            return bytes is null ? [] : CustomDestinations.Parse(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Jump list: could not read the program's list ({hash}): {ex.Message}");
            return [];
        }
    }

    private static IReadOnlyList<JumpListSection> Compose(IReadOnlyList<DestListEntry> automatic, IReadOnlyList<CustomCategory> custom, string appId)
    {
        var sections = new List<JumpListSection>();
        void Add(JumpListSectionKind kind, string? name, IEnumerable<JumpListItem> items)
        {
            var list = items.Take(MaxItemsPerSection).ToList();
            if (list.Count > 0) sections.Add(new JumpListSection(kind, name, list));
        }
        IEnumerable<JumpListItem> Documents(IEnumerable<DestListEntry> entries) =>
            entries.Select(ToItem).OfType<JumpListItem>();
        IEnumerable<JumpListItem> Links(IEnumerable<byte[]> links) =>
            links.Select(ShellLinks.Read).OfType<ShellLinkInfo>().Where(l => !l.IsSeparator).Select(l => new JumpListItem(l, IsDocument: false));

        Add(JumpListSectionKind.Pinned, null, Documents(AutomaticDestinations.Pinned(automatic)));

        var known = custom.Where(c => c.Kind != CategoryKind.Tasks).ToList();
        if (known.Count == 0)
        {
            // No list of its own: Windows shows its Recent list (Frequent for File Explorer).
            known.Add(new CustomCategory(CategoryKind.Known, null,
                appId == ExplorerAppId ? KnownCategory.Frequent : KnownCategory.Recent, []));
        }
        foreach (var category in known)
        {
            switch (category.Kind, category.Known)
            {
                case (CategoryKind.Known, KnownCategory.Frequent):
                    Add(JumpListSectionKind.Frequent, null, Documents(AutomaticDestinations.Frequent(automatic)));
                    break;
                case (CategoryKind.Known, _):
                    Add(JumpListSectionKind.Recent, null, Documents(AutomaticDestinations.Recent(automatic)));
                    break;
                default:
                    Add(JumpListSectionKind.Custom, ShellLinks.IndirectString(category.Name), Links(category.Items));
                    break;
            }
        }
        foreach (var tasks in custom.Where(c => c.Kind == CategoryKind.Tasks))
            Add(JumpListSectionKind.Tasks, null, Links(tasks.Items));
        return sections;
    }

    private static JumpListItem? ToItem(DestListEntry entry)
    {
        var link = entry.Link is null ? null : ShellLinks.Read(entry.Link);
        if (link is null)
        {
            if (string.IsNullOrEmpty(entry.Path) || entry.Path.StartsWith("::", StringComparison.Ordinal)) return null;
            link = new ShellLinkInfo(Path.GetFileName(entry.Path.TrimEnd('\\')) is { Length: > 0 } n ? n : entry.Path,
                null, entry.Path, null, null, null, 0, null, false);
        }
        return new JumpListItem(link, IsDocument: true);
    }

    private static IReadOnlyList<(Guid, string)> KnownFolders()
    {
        if (_knownFolders is not null) return _knownFolders;
        var list = new List<(Guid, string)>();
        foreach (var id in KnownFolderIds)
        {
            var folderId = id;
            if (SHGetKnownFolderPath(ref folderId, 0, 0, out var path) == 0)
            {
                list.Add((id, Marshal.PtrToStringUni(path) ?? ""));
                Marshal.FreeCoTaskMem(path);
            }
        }
        return _knownFolders = list;
    }

    // ---- Opening an item ----

    /// <summary>
    /// Opens an item as Windows' taskbar would: a document opens in the program the list belongs to,
    /// a task or other link runs what its shortcut says.
    /// </summary>
    public static void Open(JumpListItem item, string? programPath)
    {
        var link = item.Link;
        try
        {
            if (item.IsDocument && link.FilePath is { } document && CanOpenWith(programPath))
            {
                var start = new ProcessStartInfo(programPath!) { UseShellExecute = false };
                start.ArgumentList.Add(document);
                Process.Start(start)?.Dispose();
                return;
            }
            if (link.IdList is { } idList)
            {
                ShellExecute(idList, link.Arguments, link.WorkingDirectory);
                return;
            }
            if (link.FilePath is { } path)
            {
                Process.Start(new ProcessStartInfo(path, link.Arguments ?? "")
                {
                    UseShellExecute = true,
                    WorkingDirectory = link.WorkingDirectory ?? "",
                })?.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Jump list: could not open \"{link.Title}\": {ex.Message}");
        }
    }

    /// <summary>Store apps run inside a host process; their documents open through Windows instead.</summary>
    private static bool CanOpenWith(string? programPath) =>
        !string.IsNullOrEmpty(programPath)
        && File.Exists(programPath)
        && !Path.GetFileName(programPath).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);

    private static void ShellExecute(byte[] idList, string? arguments, string? directory)
    {
        var pidl = Marshal.AllocCoTaskMem(idList.Length);
        try
        {
            Marshal.Copy(idList, 0, pidl, idList.Length);
            var info = new ShellExecuteInfo
            {
                Size = Marshal.SizeOf<ShellExecuteInfo>(),
                Mask = 0x4 /* SEE_MASK_IDLIST */,
                Parameters = arguments,
                Directory = directory,
                Show = 1 /* SW_SHOWNORMAL */,
                IdList = pidl,
            };
            if (!ShellExecuteEx(ref info))
                Log.Write($"Jump list: ShellExecuteEx failed ({Marshal.GetLastWin32Error()}).");
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    // ---- Icons ----

    /// <summary>
    /// A small icon for the item, as an HICON the caller must free with <see cref="DestroyIcon"/>,
    /// or 0. Network paths are skipped so a slow or missing server cannot freeze the menu.
    /// </summary>
    public static nint SmallIcon(JumpListItem item)
    {
        var link = item.Link;
        try
        {
            if (link.FilePath?.StartsWith(@"\\", StringComparison.Ordinal) == true) return 0;
            if (!item.IsDocument && link.IconPath is { } iconPath)
            {
                var expanded = Environment.ExpandEnvironmentVariables(iconPath);
                if (!expanded.StartsWith(@"\\", StringComparison.Ordinal)
                    && ExtractIconEx(expanded, link.IconIndex, 0, out var small, 1) > 0 && small != 0)
                    return small;
            }
            if (link.IdList is { } idList)
            {
                var pidl = Marshal.AllocCoTaskMem(idList.Length);
                try
                {
                    Marshal.Copy(idList, 0, pidl, idList.Length);
                    var info = default(FileInfo);
                    if (SHGetFileInfo(pidl, 0, ref info, (uint)Marshal.SizeOf<FileInfo>(), 0x100 | 0x1 | 0x8 /* ICON | SMALLICON | PIDL */) != 0)
                        return info.Icon;
                }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or ExternalException)
        {
            Log.Write($"Jump list: no icon for \"{link.Title}\": {ex.Message}");
        }
        return 0;
    }

    public static void DestroyIcon(nint icon)
    {
        if (icon != 0) DestroyIconNative(icon);
    }

    // ---- Win32 declarations ----

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public int Size;
        public uint Mask;
        public nint Window;
        public string? Verb;
        public string? File;
        public string? Parameters;
        public string? Directory;
        public int Show;
        public nint InstApp;
        public nint IdList;
        public string? Class;
        public nint ClassKey;
        public uint HotKey;
        public nint IconOrMonitor;
        public nint Process;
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

#pragma warning disable SYSLIB1054 // Structs with strings are simpler with DllImport here.
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellExecuteEx(ref ShellExecuteInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfo(nint pidl, uint attributes, ref FileInfo info, uint size, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconExW")]
    private static extern uint ExtractIconEx(string file, int index, nint large, out nint small, uint count);

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, nint token, out nint path);

    [DllImport("user32.dll", EntryPoint = "DestroyIcon")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIconNative(nint icon);
#pragma warning restore SYSLIB1054
}
