using System.Globalization;

namespace NewDesk.Core;

/// <summary>
/// The order of the Android-style app drawer: every program and folder in the place the user dragged
/// it to. Saved in the same format as the Start pins (see <see cref="StartPinList"/>): a program's ID,
/// or a folder {"name", "apps"}. Folders are the user's own and, at first, Start menu folders
/// (a vendor's folder, Windows Tools) made for them.
/// </summary>
public static class DrawerLayout
{
    /// <summary>
    /// The first layout: programs and folders by name. A Start menu folder with two or more programs
    /// becomes a folder; the programs Windows 11 keeps in Windows Tools go into one folder of that name.
    /// </summary>
    public static List<StartPin> Defaults(IReadOnlyList<StartApp> apps, string toolsName)
    {
        var entries = new List<(string Name, StartPin Pin)>();
        var tools = apps.Where(a => a.Hidden).Select(a => a.Id).ToList();
        if (tools.Count > 0) entries.Add((toolsName, StartPin.Folder(toolsName, Sorted(apps, tools))));
        foreach (var group in apps.Where(a => !a.Hidden).GroupBy(a => a.Folder ?? "", StringComparer.CurrentCultureIgnoreCase))
        {
            if (group.Key.Length > 0 && group.Count() >= 2)
            {
                entries.Add((group.Key, StartPin.Folder(group.First().Folder!, Sorted(apps, group.Select(a => a.Id)))));
                continue;
            }
            foreach (var app in group) entries.Add((app.Name, StartPin.App(app.Id)));
        }
        return entries.OrderBy(e => e.Name, StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true)).Select(e => e.Pin).ToList();
    }

    /// <summary>
    /// Brings a saved layout up to date with the installed programs. Programs that are gone stay in the
    /// file (they come back if the program is installed again; the drawer just doesn't show them).
    /// A new program joins the folder of its Start menu folder's name (Windows Tools programs join that
    /// folder), or else gets its own place in name order.
    /// </summary>
    public static List<StartPin> Merge(List<StartPin> layout, IReadOnlyList<StartApp> apps, string toolsName)
    {
        var known = new HashSet<string>(layout.SelectMany(p => p.IsFolder ? p.Apps! : [p.AppId!]), StringComparer.OrdinalIgnoreCase);
        var added = apps.Where(a => !known.Contains(a.Id)).ToList();
        if (added.Count == 0) return layout;

        var names = apps.GroupBy(a => a.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);
        var compare = StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true);
        string NameOf(StartPin p) => p.IsFolder ? p.FolderName ?? "" : names.TryGetValue(p.AppId!, out var n) ? n : p.AppId!;

        var result = layout.ToList();
        foreach (var app in added)
        {
            var folderName = app.Hidden ? toolsName : app.Folder;
            var at = folderName is null ? -1 : result.FindIndex(p => p.IsFolder && compare.Equals(p.FolderName, folderName));
            if (at >= 0)
            {
                result[at] = result[at] with { Apps = [.. result[at].Apps!, app.Id] };
                continue;
            }
            var place = result.FindIndex(p => compare.Compare(NameOf(p), app.Name) > 0);
            result.Insert(place < 0 ? result.Count : place, StartPin.App(app.Id));
        }
        return result;
    }

    /// <summary>
    /// Drag and drop: moves an entry (a program or a folder) next to another one, before it or after it
    /// in reading order. A program dragged out of a folder leaves the folder (a folder left with one
    /// program turns back into that program).
    /// </summary>
    public static List<StartPin> Move(List<StartPin> layout, string? appId, StartPin? folder, StartPin target, bool after)
    {
        List<StartPin> result;
        StartPin moving;
        if (folder is not null)
        {
            if (folder == target || !layout.Contains(folder)) return layout;
            result = layout.Where(p => p != folder).ToList();
            moving = folder;
        }
        else if (appId is not null)
        {
            if (target.Holds(appId) && !target.IsFolder) return layout;
            var inFolder = layout.Any(p => p.IsFolder && p.Holds(appId));
            var targetIndex = layout.IndexOf(target);
            result = StartPinList.Unpin(layout, appId);
            moving = StartPin.App(appId);
            // Taking the program out may have changed the target entry (a folder of two turns into a program).
            if (!result.Contains(target))
            {
                if (!inFolder || targetIndex < 0) return layout;
                target = result[Math.Min(targetIndex, result.Count - 1)];
            }
        }
        else return layout;

        var at = result.IndexOf(target);
        if (at < 0) return layout;
        result.Insert(after ? at + 1 : at, moving);
        return result;
    }

    private static List<string> Sorted(IReadOnlyList<StartApp> apps, IEnumerable<string> ids)
    {
        var wanted = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
        return apps.Where(a => wanted.Contains(a.Id))
            .OrderBy(a => a.Name, StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true))
            .Select(a => a.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
