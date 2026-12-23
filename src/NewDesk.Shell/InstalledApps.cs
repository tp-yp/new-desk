using System.IO;
using System.Windows.Threading;
using NewDesk.Core;
using NewDesk.Platform;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace NewDesk.Shell;

/// <summary>
/// The program list as it is right now. Windows' own list (the Apps folder) is kept up to date by Explorer:
/// with Explorer running a new program is in it within a few seconds, but while NewDesk is the only shell it
/// never changes. Then the Start menu's shortcuts and the installed Store packages fill in what is new and
/// take out what was removed.
/// </summary>
internal static class InstalledApps
{
    private static readonly Dictionary<string, List<StartApp>> StoreEntries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Call from the Start menu's STA worker (never the UI thread).</summary>
    public static List<StartApp> Read(IReadOnlyList<StartLink> links)
    {
        var apps = StartLayout.Assign(AppsFolder.List(), links);
        if (ExplorerShell.IsRunning()) return apps;
        var now = StartLayout.CatchUp(apps, links, StorePackages(apps), File.Exists);
        var added = now.Where(a => !apps.Contains(a)).Select(a => a.Name).ToList();
        var removed = apps.Where(a => !now.Contains(a)).Select(a => a.Name).ToList();
        if (added.Count + removed.Count > 0)
            Log.Write($"Start: without Explorer, added {added.Count} ({string.Join(", ", added.Take(8))}), removed {removed.Count} ({string.Join(", ", removed.Take(8))}).");
        return now;
    }

    /// <summary>
    /// The installed Store packages by family name, with their programs when Windows' list has none of that
    /// package. Null when Windows does not say.
    /// </summary>
    private static Dictionary<string, List<StartApp>>? StorePackages(List<StartApp> known)
    {
        try
        {
            var listed = known.Where(a => a.IsStoreApp).Select(a => a.Id[..a.Id.IndexOf('!')]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var result = new Dictionary<string, List<StartApp>>(StringComparer.OrdinalIgnoreCase);
            foreach (var package in new PackageManager().FindPackagesForUserWithPackageTypes(string.Empty, PackageTypes.Main))
            {
                var family = package.Id.FamilyName;
                result[family] = listed.Contains(family) ? [] : EntriesOf(package);
            }
            return result.Count > 0 ? result : null;
        }
        catch (Exception ex)
        {
            Log.Write($"Start: the Store package list could not be read: {ex.Message}");
            return null;
        }
    }

    private static List<StartApp> EntriesOf(Package package)
    {
        var key = package.Id.FullName;
        if (StoreEntries.TryGetValue(key, out var seen)) return seen;
        var entries = new List<StartApp>();
        try
        {
            foreach (var entry in package.GetAppListEntries())
                if (entry.AppUserModelId is { Length: > 0 } id && entry.DisplayInfo.DisplayName is { Length: > 0 } name)
                    entries.Add(new StartApp(id, name, null, id));
        }
        catch (Exception ex)
        {
            // Not ready yet (still installing): asked again next time.
            Log.Write($"Start: {key} did not list its programs: {ex.Message}");
            return entries;
        }
        return StoreEntries[key] = entries;
    }
}

/// <summary>
/// Notices that programs were installed or removed: a change in the Start menu's shortcut folders, or a Store
/// package. Calls back on the UI thread once things calm down, and twice more a little later, because
/// installers go on for a while and Explorer takes a few seconds to list what is new.
/// </summary>
internal sealed class InstallWatcher
{
    private static readonly TimeSpan[] Checks = [TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20)];

    private readonly Dispatcher _ui;
    private readonly Action _changed;
    private readonly DispatcherTimer _timer;
    private readonly List<FileSystemWatcher> _watchers = [];
    private PackageCatalog? _packages;
    private int _check;

    public InstallWatcher(Dispatcher ui, Action changed)
    {
        _ui = ui;
        _changed = changed;
        _timer = new DispatcherTimer(DispatcherPriority.Background, ui);
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            _changed();
            if (++_check >= Checks.Length) return;
            _timer.Interval = Checks[_check];
            _timer.Start();
        };

        foreach (var root in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            var folder = Environment.GetFolderPath(root);
            try
            {
                if (!Directory.Exists(folder)) continue;
                var watcher = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                };
                watcher.Created += (_, _) => Noticed();
                watcher.Deleted += (_, _) => Noticed();
                watcher.Renamed += (_, _) => Noticed();
                watcher.Changed += (_, _) => Noticed();
                watcher.Error += (_, _) => Noticed();
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                Log.Write($"Start: {folder} is not watched for new programs: {ex.Message}");
            }
        }

        // Asks a Windows service, so not on the UI thread.
        Task.Run(() =>
        {
            try
            {
                var packages = PackageCatalog.OpenForCurrentUser();
                packages.PackageInstalling += (_, e) => { if (e.IsComplete) Noticed(); };
                packages.PackageUninstalling += (_, e) => { if (e.IsComplete) Noticed(); };
                packages.PackageUpdating += (_, e) => { if (e.IsComplete) Noticed(); };
                _packages = packages;
            }
            catch (Exception ex) { Log.Write($"Start: Store apps are not watched: {ex.Message}"); }
        });
    }

    private void Noticed() => _ui.BeginInvoke(() =>
    {
        _check = 0;
        _timer.Stop();
        _timer.Interval = Checks[0];
        _timer.Start();
    });
}
