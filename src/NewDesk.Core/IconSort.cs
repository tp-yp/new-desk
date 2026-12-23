namespace NewDesk.Core;

/// <summary>What the desktop's icons are sorted by.</summary>
public enum DesktopSort { Name, Type, Date, Size }

/// <summary>One icon, for sorting.</summary>
/// <param name="Key">Its key in the <see cref="IconGrid"/>.</param>
/// <param name="IsSystem">A system icon (the Recycle Bin, This PC): always first.</param>
/// <param name="IsFolder">Folders come before files, as in Windows.</param>
/// <param name="Type">The file's extension.</param>
public sealed record SortedIcon(string Key, string Name, bool IsSystem, bool IsFolder, string Type, DateTime Date, long Size);

public static class IconSort
{
    /// <summary>
    /// The icons' keys in order: system icons, then folders, then files. Names and types from the start of the
    /// alphabet, dates from the newest and sizes from the largest; <paramref name="reverse"/> turns that around.
    /// </summary>
    public static List<string> Order(IEnumerable<SortedIcon> icons, DesktopSort by, bool reverse, IComparer<string> names)
    {
        var parts = icons.OrderBy(i => i.IsSystem ? 0 : i.IsFolder ? 1 : 2);
        IOrderedEnumerable<SortedIcon> By<T>(Func<SortedIcon, T> of, bool down, IComparer<T>? comparer = null) =>
            down != reverse ? parts.ThenByDescending(of, comparer) : parts.ThenBy(of, comparer);
        var sorted = by switch
        {
            DesktopSort.Type => By(i => i.Type, down: false, StringComparer.OrdinalIgnoreCase),
            DesktopSort.Date => By(i => i.Date, down: true),
            DesktopSort.Size => By(i => i.Size, down: true),
            _ => By(i => i.Name, down: false, names),
        };
        return sorted.ThenBy(i => i.Name, names).Select(i => i.Key).ToList();
    }
}
