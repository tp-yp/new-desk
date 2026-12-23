using System.Globalization;
using System.Text.Json;

namespace NewDesk.Core;

/// <summary>One program in the Start menu, as Windows lists it in its Apps folder.</summary>
/// <param name="Id">
/// The item's name inside shell:AppsFolder: a Store app's ID, or Windows' ID for a desktop program. For a program
/// Windows' list does not have yet (see <see cref="StartLayout.CatchUp"/>), its shortcut's full path.
/// </param>
/// <param name="Name">The name Windows shows.</param>
/// <param name="TargetPath">For desktop programs, the file the shortcut points to (when Windows says).</param>
/// <param name="AppUserModelId">The program's own ID, if it has one; used to match its windows on the taskbar.</param>
/// <param name="LinkPath">The Start menu shortcut behind a desktop program, if one was found.</param>
/// <param name="Folder">The Start menu folder it is listed in ("Accessibility", a vendor's folder...), or null.</param>
/// <param name="Hidden">Windows 11 leaves it out of "All apps" (it lives in Windows Tools); search still finds it.</param>
public sealed record StartApp(string Id, string Name, string? TargetPath, string? AppUserModelId,
    string? LinkPath = null, string? Folder = null, bool Hidden = false)
{
    public string LaunchPath => IsShortcutId(Id) ? Id : @"shell:AppsFolder\" + Id;

    /// <summary>True for an ID that is a shortcut's path, not one of Windows' own.</summary>
    public static bool IsShortcutId(string id) =>
        id.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && (id[1] == ':' || id.StartsWith(@"\\", StringComparison.Ordinal));

    /// <summary>Store apps have IDs like "Package_publisherid!App".</summary>
    public bool IsStoreApp => Id.Contains('!');

    /// <summary>The entry for NewDesk's taskbar pins, built so its windows can be matched to it.</summary>
    public PinnedApp ToPin()
    {
        var target = TargetPath is { } t && t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? t : null;
        // A desktop program's Apps-folder ID can be a path ("{folder}\app.exe"); that is not an ID its windows carry.
        var appId = AppUserModelId ?? (IsStoreApp || !Id.Contains('\\') ? Id : null);
        return new PinnedApp(LaunchPath, appId, target, Name);
    }
}

/// <summary>A shortcut in one of the Start menu's Programs folders (the user's or everyone's).</summary>
/// <param name="TopFolder">The folder's name on disk right under Programs, or null for a shortcut directly in Programs.</param>
/// <param name="FolderName">That folder's name as Windows shows it (translated where Windows has a translation).</param>
/// <param name="Name">The shortcut's name as Windows shows it.</param>
public sealed record StartLink(string Path, string? TopFolder, string? FolderName, string Name, string? TargetPath, string? AppUserModelId);

/// <summary>Puts the programs into the Start menu's folders, the way Windows 11's "All apps" does.</summary>
public static class StartLayout
{
    /// <summary>
    /// Folders Windows 11 no longer shows in Start: their shortcuts (Run, Command Prompt, Control Panel,
    /// Event Viewer...) are reached through the single "Windows Tools" entry instead.
    /// </summary>
    public static readonly HashSet<string> WindowsToolsFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Administrative Tools", "System Tools", "Accessories", "Windows PowerShell",
        "Windows Accessories", "Windows System", "Windows Administrative Tools",
    };

    /// <summary>Gives each program the shortcut it comes from, and with it its folder and whether Start hides it.</summary>
    public static List<StartApp> Assign(IEnumerable<StartApp> apps, IReadOnlyList<StartLink> links)
    {
        var byAppId = new Dictionary<string, StartLink>(StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, List<StartLink>>(StringComparer.OrdinalIgnoreCase);
        foreach (var link in links)
        {
            if (link.AppUserModelId is { } id) byAppId.TryAdd(id, link);
            if (!byName.TryGetValue(link.Name, out var list)) byName[link.Name] = list = [];
            list.Add(link);
        }

        var result = new List<StartApp>();
        foreach (var app in apps)
        {
            if (app.IsStoreApp) { result.Add(app); continue; }
            StartLink? match = null;
            if ((app.AppUserModelId ?? app.Id) is { } appId) byAppId.TryGetValue(appId, out match);
            if (match is null && byName.TryGetValue(app.Name, out var named))
                match = named.FirstOrDefault(l => SamePath(l.TargetPath, app.TargetPath))
                        ?? named.FirstOrDefault(l => l.TargetPath is null || app.TargetPath is null)
                        ?? (named.Count == 1 ? named[0] : null);
            if (match is null) { result.Add(app); continue; }

            var hidden = match.TopFolder is { } top && WindowsToolsFolders.Contains(top);
            result.Add(app with
            {
                LinkPath = match.Path,
                TargetPath = app.TargetPath ?? match.TargetPath,
                Folder = hidden ? null : match.FolderName,
                Hidden = hidden,
            });
        }
        return result;
    }

    /// <summary>
    /// Brings Windows' list up to date while Explorer is not there to do it: adds programs whose Start menu
    /// shortcut or Store package is new, and takes out the ones that were removed.
    /// </summary>
    /// <param name="apps">Windows' list, after <see cref="Assign"/>.</param>
    /// <param name="packages">Installed Store packages by family name, with their programs; null when not known.</param>
    public static List<StartApp> CatchUp(IReadOnlyList<StartApp> apps, IReadOnlyList<StartLink> links,
        IReadOnlyDictionary<string, List<StartApp>>? packages, Func<string, bool> fileExists)
    {
        var result = apps.Where(a => !Gone(a)).ToList();
        var used = result.Select(a => a.LinkPath).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = result.Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = result.Select(a => a.TargetPath).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var link in links)
        {
            if (used.Contains(link.Path)) continue;
            if (link.TopFolder is { } top && WindowsToolsFolders.Contains(top)) continue;
            // Only programs, and only once they are really there. A shortcut without a target is a Windows Installer one.
            if (link.TargetPath is { } target
                && (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !fileExists(target) || targets.Contains(target))) continue;
            // Windows leaves uninstallers out of its list.
            if (IsUninstaller(link)) continue;
            // Windows lists this program already, under another shortcut.
            if (names.Contains(link.Name)) continue;
            result.Add(new StartApp(link.Path, link.Name, link.TargetPath, link.AppUserModelId, link.Path, link.FolderName));
        }
        if (packages is not null)
        {
            var ids = result.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            result.AddRange(packages.Values.SelectMany(p => p).Where(a => ids.Add(a.Id)));
        }
        return result;

        bool Gone(StartApp app) => app.IsStoreApp
            ? packages is not null && PackageFamily(app.Id) is { } family && !packages.ContainsKey(family)
            : app.LinkPath is null && app.TargetPath is { Length: > 2 } path && path[1] == ':'
              && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !fileExists(path);
    }

    private static bool IsUninstaller(StartLink link)
    {
        var file = link.TargetPath is { } target ? target[(target.LastIndexOf('\\') + 1)..] : "";
        return file.StartsWith("unins", StringComparison.OrdinalIgnoreCase)
               || link.Name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)
               || link.Name.StartsWith("הסר ", StringComparison.Ordinal) || link.Name.StartsWith("הסרת ", StringComparison.Ordinal);
    }

    /// <summary>"Name_publisherid" of a Store app's ID (the publisher part is always 13 characters), or null for another kind of ID.</summary>
    private static string? PackageFamily(string id)
    {
        var family = id[..id.IndexOf('!')];
        return family.LastIndexOf('_') is var at and > 0 && family.Length - at - 1 == 13 ? family : null;
    }

    /// <summary>
    /// Once Windows lists a program that was only known by its shortcut, pins and drawer places saved under the
    /// shortcut move to Windows' ID. Returns the same list when nothing changes.
    /// </summary>
    public static List<StartPin> AdoptIds(List<StartPin> pins, IReadOnlyList<StartApp> apps)
    {
        if (!pins.Any(p => p.IsFolder ? p.Apps!.Any(StartApp.IsShortcutId) : StartApp.IsShortcutId(p.AppId!))) return pins;
        var here = apps.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var byLink = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in apps)
            if (app.LinkPath is { } link && !here.Contains(link)) byLink.TryAdd(link, app.Id);
        var changed = false;
        string New(string id)
        {
            if (!byLink.TryGetValue(id, out var now)) return id;
            changed = true;
            return now;
        }
        var result = pins.Select(p => p.IsFolder ? p with { Apps = p.Apps!.Select(New).ToList() } : p with { AppId = New(p.AppId!) }).ToList();
        return changed ? result : pins;
    }

    private static bool SamePath(string? a, string? b) =>
        a is not null && b is not null && string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
}

/// <summary>Finding programs by what the user types, the way Windows' Start search does for names.</summary>
public static class AppSearch
{
    /// <summary>
    /// The programs whose names match, best first: the whole name starts with the text, then a word in
    /// it does, then the initials do ("vsc" for Visual Studio Code), then the text appears anywhere.
    /// </summary>
    public static List<StartApp> Find(IEnumerable<StartApp> apps, string query, int limit = 8)
    {
        query = query.Trim();
        if (query.Length == 0) return [];
        return apps
            .Select(a => (App: a, Score: Score(a.Name, query)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.App.Name.Length)
            .ThenBy(x => x.App.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(limit)
            .Select(x => x.App)
            .ToList();
    }

    public static int Score(string name, string query)
    {
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth;
        if (compare.IsPrefix(name, query, options)) return 4;
        var words = Words(name);
        if (words.Any(w => compare.IsPrefix(w, query, options))) return 3;
        if (query.Length >= 2 && !query.Contains(' ')
            && compare.IsPrefix(string.Concat(words.Select(w => w[0])), query, options)) return 2;
        if (compare.IndexOf(name, query, options) >= 0) return 1;
        return 0;
    }

    private static string[] Words(string name) =>
        name.Split([' ', '-', '_', '.', '(', ')', '/', '\\', ':'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The heading an app is listed under in "All apps": its first letter, or "#" for digits and symbols.</summary>
    public static string GroupOf(string name)
    {
        foreach (var c in name)
        {
            if (char.IsLetter(c)) return char.ToUpper(c, CultureInfo.CurrentCulture).ToString();
            if (!char.IsWhiteSpace(c)) return "#";
        }
        return "#";
    }

    /// <summary>
    /// Removes repeats Windows sometimes lists twice (the same ID, or the same name and program),
    /// then sorts by name in the user's language.
    /// </summary>
    public static List<StartApp> Clean(IEnumerable<StartApp> apps)
    {
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<StartApp>();
        foreach (var app in apps)
        {
            if (string.IsNullOrWhiteSpace(app.Name) || !seenIds.Add(app.Id)) continue;
            if (!seenNames.Add(app.Name + "|" + (app.TargetPath ?? app.Id))) continue;
            result.Add(app);
        }
        result.Sort((a, b) => string.Compare(a.Name, b.Name, CultureInfo.CurrentCulture, CompareOptions.IgnoreCase));
        return result;
    }
}

/// <summary>One place in the pinned area: a program, or a folder of programs the user made.</summary>
public sealed record StartPin(string? AppId, string? FolderName = null, List<string>? Apps = null)
{
    public bool IsFolder => Apps is not null;
    public static StartPin App(string id) => new(id);
    public static StartPin Folder(string name, IEnumerable<string> apps) => new(null, name, apps.ToList());
    public bool Holds(string id) => IsFolder ? Apps!.Contains(id, StringComparer.OrdinalIgnoreCase) : string.Equals(AppId, id, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The programs pinned to NewDesk's Start menu, in NewDesk's own file. Each entry is a program's
/// Apps-folder ID, or a folder: {"name": "...", "apps": [IDs]}. Every change returns a new list.
/// </summary>
public static class StartPinList
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>What a new Start menu shows, in this order, for the ones that are installed.</summary>
    public static readonly string[] Defaults =
    [
        "MSEdge",
        "Microsoft.Windows.Explorer",
        "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
        "Microsoft.WindowsStore_8wekyb3d8bbwe!App",
        "Microsoft.Windows.Photos_8wekyb3d8bbwe!App",
        "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App",
        "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App",
        "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App",
        "Microsoft.Paint_8wekyb3d8bbwe!App",
        "Microsoft.ScreenSketch_8wekyb3d8bbwe!App",
    ];

    /// <summary>The default pins that exist among the installed apps. Files (the file manager) goes first when installed.</summary>
    public static List<StartPin> DefaultsFor(IReadOnlyList<StartApp> installed)
    {
        var result = new List<StartPin>();
        if (installed.FirstOrDefault(a => a.IsStoreApp && string.Equals(a.Name, "Files", StringComparison.OrdinalIgnoreCase)) is { } files)
            result.Add(StartPin.App(files.Id));
        foreach (var id in Defaults)
            if (installed.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)) is { } app)
                result.Add(StartPin.App(app.Id));
        return result;
    }

    /// <summary>The saved pins, or null if there is no file yet.</summary>
    public static List<StartPin>? Load(string file)
    {
        if (!File.Exists(file)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var pins = new List<StartPin>();
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.String) pins.Add(StartPin.App(entry.GetString()!));
                else if (entry.ValueKind == JsonValueKind.Object)
                {
                    var name = entry.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : "";
                    var apps = entry.TryGetProperty("apps", out var a) && a.ValueKind == JsonValueKind.Array
                        ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
                        : [];
                    if (apps.Count > 0) pins.Add(StartPin.Folder(name, apps));
                }
            }
            return pins;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            File.Copy(file, file + ".bad", overwrite: true);
            return [];
        }
    }

    public static void Save(string file, IEnumerable<StartPin> pins)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var json = pins.Select(p => p.IsFolder ? (object)new Dictionary<string, object> { ["name"] = p.FolderName ?? "", ["apps"] = p.Apps! } : p.AppId!).ToList();
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(json, Json));
        File.Move(temp, file, overwrite: true);
    }

    public static bool IsPinned(IEnumerable<StartPin> pins, string id) => pins.Any(p => p.Holds(id));

    public static List<StartPin> Pin(List<StartPin> pins, string id) => IsPinned(pins, id) ? pins : [.. pins, StartPin.App(id)];

    /// <summary>Takes the program out wherever it is; a folder left with one program or none turns back into that program.</summary>
    public static List<StartPin> Unpin(List<StartPin> pins, string id)
    {
        var result = new List<StartPin>();
        foreach (var pin in pins)
        {
            if (!pin.IsFolder) { if (!pin.Holds(id)) result.Add(pin); continue; }
            var rest = pin.Apps!.Where(a => !string.Equals(a, id, StringComparison.OrdinalIgnoreCase)).ToList();
            if (rest.Count == pin.Apps!.Count) result.Add(pin);
            else if (rest.Count == 1) result.Add(StartPin.App(rest[0]));
            else if (rest.Count > 1) result.Add(pin with { Apps = rest });
        }
        return result;
    }

    /// <summary>Moves an entry (a program or a whole folder) to the first place.</summary>
    public static List<StartPin> MoveToFront(List<StartPin> pins, StartPin entry) => [entry, .. pins.Where(p => p != entry)];

    /// <summary>
    /// Puts <paramref name="dragged"/> together with <paramref name="target"/>: dropped on a program, the two
    /// become a new folder where the target was; dropped on a folder, it joins that folder.
    /// </summary>
    public static List<StartPin> Group(List<StartPin> pins, string dragged, StartPin target, string newFolderName)
    {
        if (target.Holds(dragged)) return pins;
        var result = Unpin(pins, dragged); // the target itself is untouched, since it doesn't hold the program
        var at = result.IndexOf(target);
        if (at < 0) return pins;
        result[at] = target.IsFolder
            ? target with { Apps = [.. target.Apps!, dragged] }
            : StartPin.Folder(newFolderName, [target.AppId!, dragged]);
        return result;
    }

    /// <summary>Adds a program to a new folder of its own name at the program's place (it can be filled by dragging later).</summary>
    public static List<StartPin> NewFolder(List<StartPin> pins, string id, string name)
    {
        var at = pins.FindIndex(p => !p.IsFolder && p.Holds(id));
        var folder = StartPin.Folder(name, [id]);
        if (at >= 0) { var r = pins.ToList(); r[at] = folder; return r; }
        return [.. Unpin(pins, id), folder];
    }

    /// <summary>Takes a program out of its folder and puts it right after the folder.</summary>
    public static List<StartPin> TakeOut(List<StartPin> pins, string id)
    {
        var at = pins.FindIndex(p => p.IsFolder && p.Holds(id));
        if (at < 0) return pins;
        var folder = pins[at];
        var rest = folder.Apps!.Where(a => !string.Equals(a, id, StringComparison.OrdinalIgnoreCase)).ToList();
        var result = pins.ToList();
        result.RemoveAt(at);
        var insert = new List<StartPin>();
        if (rest.Count == 1) insert.Add(StartPin.App(rest[0]));
        else if (rest.Count > 1) insert.Add(folder with { Apps = rest });
        insert.Add(StartPin.App(id));
        result.InsertRange(at, insert);
        return result;
    }

    public static List<StartPin> Rename(List<StartPin> pins, StartPin folder, string name) =>
        pins.Select(p => p == folder ? p with { FolderName = name } : p).ToList();

    /// <summary>Removes the folder, leaving its programs pinned in its place.</summary>
    public static List<StartPin> Ungroup(List<StartPin> pins, StartPin folder)
    {
        var at = pins.IndexOf(folder);
        if (at < 0 || !folder.IsFolder) return pins;
        var result = pins.ToList();
        result.RemoveAt(at);
        result.InsertRange(at, folder.Apps!.Select(StartPin.App));
        return result;
    }
}
