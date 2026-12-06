using System.IO;
using Microsoft.Win32;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>A Store app's startup task, with what Windows and the user say about it.</summary>
internal sealed record StoreStartupEntry(StoreStartupTask Task, string Name, int? WindowsState, bool AppUsed)
{
    public bool OnInWindows => StoreStartup.IsOnInWindows(WindowsState, Task.EnabledInManifest, AppUsed);
    public bool ByPolicy => WindowsState is StoreStartup.DisabledByPolicy or StoreStartup.EnabledByPolicy;

    public bool WillStart => StoreStartup.ShouldStart(WindowsState, Task.EnabledInManifest, AppUsed,
        UiSettings.Current.StoreStartup.TryGetValue(Task.Key, out var choice) ? choice : null);
}

/// <summary>
/// Starts the Store apps that start with the computer (Explorer does this when it is the shell). Reads each
/// installed package's manifest for its startup tasks and Windows' record of whether each is on; changes
/// nothing in Windows. The user can turn each one on or off for NewDesk in the settings.
/// </summary>
internal static class StoreStartupApps
{
    private const string StateKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

    /// <summary>Every Store app with a startup task, by name. Slow (reads every package): call off the UI thread.</summary>
    public static List<StoreStartupEntry> Find()
    {
        var list = new List<StoreStartupEntry>();
        IEnumerable<Windows.ApplicationModel.Package> packages;
        try { packages = new Windows.Management.Deployment.PackageManager().FindPackagesForUser(string.Empty).ToList(); }
        catch (Exception ex)
        {
            Log.Write($"Store startup apps: the package list could not be read: {ex.Message}");
            return list;
        }
        using var states = Registry.CurrentUser.OpenSubKey(StateKey);
        foreach (var package in packages)
        {
            try
            {
                if (package.IsFramework || package.IsResourcePackage) continue;
                var location = package.InstalledLocation?.Path;
                var manifest = location is null ? null : Path.Combine(location, "AppxManifest.xml");
                if (manifest is null || !File.Exists(manifest)) continue;
                var xml = File.ReadAllText(manifest);
                if (!xml.Contains("windows.startupTask", StringComparison.OrdinalIgnoreCase)) continue;
                var family = package.Id.FamilyName;
                using var appData = states?.OpenSubKey(family);
                foreach (var task in StoreStartup.FromManifest(family, xml))
                {
                    int? state = null;
                    using (var key = appData?.OpenSubKey(task.TaskId))
                        if (key?.GetValue("State") is int value) state = value;
                    var name = task.DisplayName is { Length: > 0 } own && !own.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)
                        ? own : SafeName(package);
                    list.Add(new StoreStartupEntry(task, name, state, appData is not null));
                }
            }
            catch (Exception ex)
            {
                // One damaged or locked package must not stop the others.
                Log.Write($"Store startup apps: skipped a package ({ex.Message}).");
            }
        }
        return list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static string SafeName(Windows.ApplicationModel.Package package)
    {
        try { return package.DisplayName is { Length: > 0 } name ? name : package.Id.Name; }
        catch (Exception) { return package.Id.Name; }
    }

    /// <summary>Starts every Store app that should start, one after the other, in the background.</summary>
    public static void RunAll()
    {
        if (!UiSettings.Current.StartStoreApps)
        {
            Log.Write("Store startup apps: turned off in NewDesk's settings.");
            return;
        }
        Task.Run(() =>
        {
            var entries = Find();
            var started = 0;
            foreach (var entry in entries.Where(e => e.WillStart))
            {
                Log.Write($"Store startup apps: starting {entry.Name} ({entry.Task.AppUserModelId}).");
                StartupQuiet.Expect(entry.Task.AppUserModelId);
                if (AppActivation.TryStart(entry.Task.AppUserModelId)) started++;
                Thread.Sleep(400); // one at a time, as Windows does, so the sign-in stays smooth
            }
            Log.Write($"Store startup apps: {entries.Count} found, {started} started.");
        });
    }
}
