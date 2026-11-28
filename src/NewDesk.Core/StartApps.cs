using System.Globalization;
using System.Text.Json;

namespace NewDesk.Core;

/// <summary>One program in the Start menu, as Windows lists it in its Apps folder.</summary>
/// <param name="Id">The item's name inside shell:AppsFolder: a Store app's ID, or Windows' ID for a desktop program.</param>
/// <param name="Name">The name Windows shows.</param>
/// <param name="TargetPath">For desktop programs, the file the shortcut points to (when Windows says).</param>
/// <param name="AppUserModelId">The program's own ID, if it has one; used to match its windows on the taskbar.</param>
/// <param name="LinkPath">The Start menu shortcut behind a desktop program, if one was found.</param>
/// <param name="Folder">The Start menu folder it is listed in ("Accessibility", a vendor's folder...), or null.</param>
/// <param name="Hidden">Windows 11 leaves it out of "All apps" (it lives in Windows Tools); search still finds it.</param>
public sealed record StartApp(string Id, string Name, string? TargetPath, string? AppUserModelId,
    string? LinkPath = null, string? Folder = null, bool Hidden = false)
{
    public string LaunchPath => @"shell:AppsFolder\" + Id;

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

/// <summary>The programs pinned to NewDesk's Start menu: a list of Apps-folder IDs in NewDesk's own file.</summary>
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
    public static List<string> DefaultsFor(IReadOnlyList<StartApp> installed)
    {
        var result = new List<string>();
        if (installed.FirstOrDefault(a => a.IsStoreApp && string.Equals(a.Name, "Files", StringComparison.OrdinalIgnoreCase)) is { } files)
            result.Add(files.Id);
        foreach (var id in Defaults)
            if (installed.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)) is { } app)
                result.Add(app.Id);
        return result;
    }

    /// <summary>The saved IDs, or null if there is no file yet.</summary>
    public static List<string>? Load(string file)
    {
        if (!File.Exists(file)) return null;
        try
        {
            return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(file), Json) ?? [];
        }
        catch (JsonException)
        {
            File.Copy(file, file + ".bad", overwrite: true);
            return [];
        }
    }

    public static void Save(string file, IEnumerable<string> ids)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(ids.ToList(), Json));
        File.Move(temp, file, overwrite: true);
    }
}
