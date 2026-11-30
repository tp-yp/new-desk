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

    /// <summary>Files' command (an app execution alias), or null when Files is not installed.</summary>
    public static string? CommandPath
    {
        get
        {
            var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "files.exe");
            return File.Exists(alias) ? alias : null;
        }
    }

    public static bool IsInstalled => CommandPath is not null;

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
        try
        {
            var start = new ProcessStartInfo(CommandPath!) { UseShellExecute = true };
            if (folder is not null) start.ArgumentList.Add(folder);
            Process.Start(start)?.Dispose();
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Files could not open {folder ?? "its start page"}; using File Explorer: {ex.Message}");
            return false;
        }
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
