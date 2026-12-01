using System.Diagnostics;

namespace NewDesk.Platform;

/// <summary>
/// Files (files-community/Files) as NewDesk's file manager. Folders NewDesk opens go to Files when it is
/// installed (found through the "files.exe" command it adds to Windows); otherwise, or when the user turns
/// it off, to File Explorer as before. Nothing of Files' or Windows' is changed.
/// </summary>
public static class FilesApp
{
    /// <summary>The user's choice in NewDesk's settings.</summary>
    public static bool Enabled { get; set; } = true;

    private static (string? Alias, string? AppId)? _found;
    private static DateTime _foundAt;

    /// <summary>
    /// Files' command (an app execution alias such as files.exe), or null. Looked for by listing
    /// Windows' alias folder rather than asking whether the file exists: aliases are special links that
    /// a plain "does it exist" check can miss.
    /// </summary>
    public static string? CommandPath => Find().Alias;

    /// <summary>Files' Store app id (package family + "!App"), for when its command is turned off in Windows' settings.</summary>
    public static string? AppId => Find().AppId;

    public static bool IsInstalled => Find() is { Alias: not null } or { AppId: not null };

    private static (string? Alias, string? AppId) Find()
    {
        // Looked up again at most once a minute (Files may be installed while NewDesk runs).
        if (_found is { } known && DateTime.UtcNow - _foundAt < TimeSpan.FromMinutes(1)) return known;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string? alias = null, appId = null;
        try
        {
            var aliases = Path.Combine(local, "Microsoft", "WindowsApps");
            if (Directory.Exists(aliases))
            {
                alias = Directory.EnumerateFiles(aliases, "files*.exe").OrderBy(f => f.Length).FirstOrDefault();
                // Each package also has its own folder of aliases, named by its package family.
                alias ??= Directory.EnumerateDirectories(aliases)
                    .Where(d => IsFilesPackage(Path.GetFileName(d)))
                    .SelectMany(d => Directory.EnumerateFiles(d, "files*.exe"))
                    .OrderBy(f => f.Length)
                    .FirstOrDefault();
            }
            var packages = Path.Combine(local, "Packages");
            if (Directory.Exists(packages))
                appId = Directory.EnumerateDirectories(packages)
                    .Select(Path.GetFileName)
                    .Where(n => n is not null && IsFilesPackage(n))
                    .OrderBy(n => n!.Contains("Preview", StringComparison.OrdinalIgnoreCase)) // the stable one first
                    .Select(n => n + "!App")
                    .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Looking for Files failed: {ex.Message}");
        }
        if (_found is null || _found.Value != (alias, appId))
            Log.Write($"Files: command {alias ?? "not found"}, app {appId ?? "not found"}.");
        _foundAt = DateTime.UtcNow;
        return (_found = (alias, appId)).Value;
    }

    /// <summary>
    /// Files' package families: the Store's "49306atecsolution.FilesUWP_…", and the website's
    /// "Files_…" and "FilesPreview_…" (also "FilesStable_…" / "FilesDev_…" in some builds).
    /// </summary>
    internal static bool IsFilesPackage(string? family)
    {
        if (string.IsNullOrEmpty(family)) return false;
        var name = family.Split('_')[0];
        var dot = name.LastIndexOf('.');
        var last = dot >= 0 ? name[(dot + 1)..] : name;
        return last.Equals("Files", StringComparison.OrdinalIgnoreCase)
               || last.Equals("FilesUWP", StringComparison.OrdinalIgnoreCase)
               || last.StartsWith("Files", StringComparison.OrdinalIgnoreCase) && last.Length <= 12
                  && (last.EndsWith("Preview", StringComparison.OrdinalIgnoreCase) || last.EndsWith("Stable", StringComparison.OrdinalIgnoreCase) || last.EndsWith("Dev", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True when folders open in Files right now.</summary>
    public static bool InUse => Enabled && IsInstalled;

    /// <summary>Opens a folder in Files. False (nothing done) when Files is not in use or the path is not a folder.</summary>
    public static bool TryOpenFolder(string path)
    {
        if (!InUse || string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return false;
        return Run(path);
    }

    /// <summary>Win+E: Files' start page, or File Explorer's.</summary>
    public static void OpenHome()
    {
        if (InUse && Run(null)) return;
        Launcher.Open("explorer.exe");
    }

    /// <summary>A file's folder, with the file selected in File Explorer (Files opens the folder).</summary>
    public static void ShowInFolder(string file)
    {
        if (InUse && Path.GetDirectoryName(file) is { } folder && Directory.Exists(folder) && Run(folder)) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write($"Could not show {file} in its folder: {ex.Message}");
        }
    }

    private static bool Run(string? folder)
    {
        var (alias, appId) = Find();
        if (alias is not null)
        {
            try
            {
                var start = new ProcessStartInfo(alias) { UseShellExecute = false };
                if (folder is not null) start.ArgumentList.Add(folder);
                Process.Start(start)?.Dispose();
                return true;
            }
            catch (Exception ex)
            {
                Log.Write($"Files' command could not open {folder ?? "its start page"}: {ex.Message}");
            }
        }
        if (appId is not null)
        {
            // Its command is turned off: start the app itself, with the folder for it to open.
            if (AppActivation.TryStart(appId, folder is null ? null : $"\"{folder}\"")) return true;
        }
        Log.Write($"Files could not open {folder ?? "its start page"}; using File Explorer.");
        return false;
    }
}

/// <summary>Opens things the way a double-click does, with folders going to Files when it is in use.</summary>
public static class Launcher
{
    public static void Open(string target, string? verb = null, string? arguments = null)
    {
        if (string.IsNullOrEmpty(verb) && arguments is null && FilesApp.TryOpenFolder(target)) return;
        try
        {
            var start = new ProcessStartInfo(target) { UseShellExecute = true, Verb = verb ?? "" };
            if (arguments is not null) start.Arguments = arguments;
            Process.Start(start)?.Dispose();
        }
        catch (Exception ex)
        {
            // Includes the user saying "no" to an admin prompt.
            Log.Write($"Could not open {target}: {ex.Message}");
        }
    }
}
