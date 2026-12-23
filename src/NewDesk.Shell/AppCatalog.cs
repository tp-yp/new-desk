using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>Something the Start menu shows with an icon that arrives a moment later.</summary>
public abstract class IconItem : INotifyPropertyChanged
{
    private ImageSource? _icon;
    public ImageSource? Icon
    {
        get => _icon;
        set { _icon = value; OnChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class AppItem(StartApp app) : IconItem
{
    public StartApp App { get; private set; } = app;
    public string Name => App.Name;

    /// <summary>The letter heading it is listed under: its own, or its folder's when it is inside an open folder.</summary>
    public string Group { get; internal set; } = AppSearch.GroupOf(app.Name);

    /// <summary>Indented when shown inside an open folder.</summary>
    public Thickness Indent { get; internal set; }

    internal void Update(StartApp app)
    {
        if (app == App) return;
        App = app;
        OnChanged(nameof(Name));
    }
}

/// <summary>A Start menu folder in "All apps" (a vendor's folder, Accessibility...). Click opens it in place.</summary>
public sealed class FolderItem(string name) : IconItem
{
    public string Name { get; } = name;
    public string Group => AppSearch.GroupOf(Name);
    public List<AppItem> Apps { get; } = [];

    private bool _isOpen;
    public bool IsOpen
    {
        get => _isOpen;
        set { _isOpen = value; OnChanged(); OnChanged(nameof(Chevron)); }
    }

    /// <summary>Segoe Fluent Icons chevron: down when open, up when closed (as in Windows 11).</summary>
    public string Chevron => IsOpen ? "\uE70E" : "\uE70D";
}

/// <summary>A folder the user made in the pinned area, shown as a tile with its first programs' icons.</summary>
public sealed class PinFolderItem(StartPin pin, List<AppItem> apps)
{
    public StartPin Pin { get; } = pin;
    public string Name => string.IsNullOrWhiteSpace(Pin.FolderName) ? Strings.StartNewFolder : Pin.FolderName;
    public List<AppItem> Apps { get; } = apps;
    public IEnumerable<AppItem> Preview => Apps.Take(4);
}

public sealed class FileItem(FoundFile file) : IconItem
{
    public FoundFile File { get; } = file;
    public string Name => File.Name;
    public string Detail => Path.GetDirectoryName(File.Path) ?? File.Path;
}

/// <summary>
/// The programs in the Start menu and NewDesk's Start pins, shared by every monitor. The list is read
/// from Windows' Apps folder on a background thread each time Start opens, so new and removed
/// programs show up without restarting NewDesk. Pins live in NewDesk's own file.
/// </summary>
internal sealed class AppCatalog
{
    public static string PinFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "start-pins.json");

    private readonly Dispatcher _ui;
    private readonly Dictionary<string, AppItem> _byId = new(StringComparer.OrdinalIgnoreCase);
    private readonly BlockingCollection<Action> _work = [];
    private List<StartPin>? _pins;
    private int _refreshing;
    private volatile bool _again;
    private InstallWatcher? _installs;

    private List<AppItem> _apps = [];
    /// <summary>What the lists were last built from (an <see cref="AppItem"/> is updated in place, so it can't tell).</summary>
    private List<StartApp> _shownApps = [];
    private readonly Dictionary<string, FolderItem> _folders = new(StringComparer.CurrentCultureIgnoreCase);

    /// <summary>Every program, including the ones "All apps" leaves out (search finds those too).</summary>
    public IReadOnlyList<AppItem> Apps => _apps;

    /// <summary>The rows of "All apps": programs and folders by name, with an open folder's programs under it.</summary>
    public ObservableCollection<object> All { get; } = [];
    /// <summary>The pinned area: programs (<see cref="AppItem"/>) and the user's folders (<see cref="PinFolderItem"/>).</summary>
    public ObservableCollection<object> Pinned { get; } = [];
    public ObservableCollection<FileItem> Recent { get; } = [];
    /// <summary>
    /// The Material app drawer: programs (<see cref="AppItem"/>) and folders (<see cref="PinFolderItem"/>)
    /// in the order the user dragged them to.
    /// </summary>
    public ObservableCollection<object> Drawer { get; } = [];
    public bool IsLoaded { get; private set; }
    public event Action? Loaded;

    public AppCatalog(Dispatcher ui)
    {
        _ui = ui;
        // A picture chosen (or taken back) for a program: every program's icon is fetched again.
        CustomIcons.Changed += () => { foreach (var item in _byId.Values.ToList()) LoadIcon(item, item.App.LaunchPath); };
        // Programs hidden or shown again (from Start or from the settings): the lists are laid out again.
        _hiddenSeen = HiddenKey();
        UiSettings.Changed += () =>
        {
            var key = HiddenKey();
            if (key == _hiddenSeen) return;
            _hiddenSeen = key;
            _ui.BeginInvoke(RebuildLists);
        };
        // One STA worker for the Apps folder and icons: Windows' shell objects want an STA thread,
        // and the UI thread must never wait on them.
        var worker = new Thread(() =>
        {
            foreach (var job in _work.GetConsumingEnumerable())
            {
                try { job(); }
                catch (Exception ex) { Log.Write($"Start: background job failed: {ex.GetType().Name}: {ex.Message}"); }
            }
        }) { IsBackground = true, Name = "NewDesk Start worker" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    /// <summary>From now on, programs that are installed or removed show up by themselves.</summary>
    public void WatchInstalls() => _installs ??= new InstallWatcher(_ui, Refresh);

    /// <summary>Reads the program list again in the background (once more afterwards if a read is already running).</summary>
    public void Refresh()
    {
        if (Interlocked.Exchange(ref _refreshing, 1) == 1)
        {
            _again = true;
            return;
        }
        _work.Add(() =>
        {
            try
            {
                var started = DateTime.UtcNow;
                var links = AppsFolder.StartLinks();
                var apps = AppSearch.Clean(InstalledApps.Read(links));
                var recent = AppsFolder.RecentFiles(6);
                Log.Write($"Start: {apps.Count} apps ({apps.Count(a => a.Hidden)} only in Windows Tools, {apps.Count(a => a.Folder is not null)} in folders), " +
                          $"{links.Count} shortcuts, {recent.Count} recent files, read in {(DateTime.UtcNow - started).TotalMilliseconds:0} ms.");
                _ui.BeginInvoke(() => { Apply(apps); ApplyRecent(recent); });
            }
            finally
            {
                Interlocked.Exchange(ref _refreshing, 0);
                if (_again)
                {
                    _again = false;
                    _ui.BeginInvoke(Refresh);
                }
            }
        });
    }

    private void Apply(List<StartApp> apps)
    {
        var items = new List<AppItem>(apps.Count);
        foreach (var app in apps)
        {
            if (_byId.TryGetValue(app.Id, out var item)) item.Update(app);
            else
            {
                item = _byId[app.Id] = new AppItem(app);
                LoadIcon(item, app.LaunchPath);
            }
            items.Add(item);
        }
        var changed = !apps.SequenceEqual(_shownApps);
        if (changed)
        {
            _apps = items;
            _shownApps = apps;
            BuildFolders();
            RebuildAll();
        }

        if (_pins is null)
        {
            try
            {
                _pins = StartPinList.Load(PinFile);
                if (_pins is null)
                {
                    _pins = StartPinList.DefaultsFor(apps);
                    StartPinList.Save(PinFile, _pins);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Write($"Start: could not read or save pins: {ex.Message}");
                _pins ??= [];
            }
        }
        var adopted = StartLayout.AdoptIds(_pins, apps);
        if (!ReferenceEquals(adopted, _pins)) SavePins(adopted);
        // Left alone when nothing changed: the user may be looking at it, or dragging in it.
        else if (changed || !IsLoaded) RebuildPinned();
        IsLoaded = true;
        Loaded?.Invoke();
    }

    private void RebuildPinned()
    {
        Pinned.Clear();
        foreach (var pin in _pins ?? [])
        {
            if (!pin.IsFolder)
            {
                if (Shown(pin.AppId!) is { } item) Pinned.Add(item);
                continue;
            }
            var apps = pin.Apps!.Select(Shown).OfType<AppItem>().ToList();
            if (apps.Count > 0) Pinned.Add(new PinFolderItem(pin, apps));
        }
        PinnedChanged?.Invoke();
    }

    private void BuildFolders()
    {
        var open = _folders.Values.Where(f => f.IsOpen).Select(f => f.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        _folders.Clear();
        foreach (var app in _apps.Where(a => !a.App.Hidden && !IsUserHidden(a) && a.App.Folder is not null))
        {
            if (!_folders.TryGetValue(app.App.Folder!, out var folder))
                folder = _folders[app.App.Folder!] = new FolderItem(app.App.Folder!) { IsOpen = open.Contains(app.App.Folder!) };
            folder.Apps.Add(app);
        }
    }

    /// <summary>Lays out "All apps" again, keeping open folders open.</summary>
    private void RebuildAll()
    {
        RebuildDrawer();
        var top = _apps.Where(a => !a.App.Hidden && !IsUserHidden(a) && a.App.Folder is null).Select(a => (Name: a.Name, Row: (object)a))
            .Concat(_folders.Values.Select(f => (Name: f.Name, Row: (object)f)))
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase);
        All.Clear();
        foreach (var (_, row) in top)
        {
            if (row is AppItem app) { app.Group = AppSearch.GroupOf(app.Name); app.Indent = default; }
            All.Add(row);
            if (row is FolderItem { IsOpen: true } folder)
                foreach (var child in folder.Apps)
                {
                    child.Group = folder.Group;
                    child.Indent = new Thickness(24, 0, 0, 0);
                    All.Add(child);
                }
        }
    }

    /// <summary>Opens or closes a folder in place: only its programs' rows are added or removed.</summary>
    public void ToggleFolder(FolderItem folder)
    {
        var at = All.IndexOf(folder);
        if (at < 0) return;
        folder.IsOpen = !folder.IsOpen;
        if (folder.IsOpen)
        {
            foreach (var child in folder.Apps)
            {
                child.Group = folder.Group;
                child.Indent = new Thickness(24, 0, 0, 0);
                All.Insert(++at, child);
            }
        }
        else
        {
            foreach (var child in folder.Apps) All.Remove(child);
        }
    }

    private void ApplyRecent(List<string> files)
    {
        if (files.SequenceEqual(Recent.Select(r => r.File.Path), StringComparer.OrdinalIgnoreCase)) return;
        Recent.Clear();
        foreach (var path in files)
        {
            var item = new FileItem(new FoundFile(path, Path.GetFileName(path), false));
            Recent.Add(item);
            LoadIcon(item, path);
        }
    }

    private AppItem? Installed(string id) => _byId.TryGetValue(id, out var item) && _apps.Contains(item) ? item : null;

    /// <summary>An installed program that the user did not hide from Start.</summary>
    private AppItem? Shown(string id) => Installed(id) is { } item && !IsUserHidden(item) ? item : null;

    // ---- Programs the user hid from Start (NewDesk's lists only; Windows' Start folder is not touched) ----

    private string _hiddenSeen;

    private static string HiddenKey() => string.Join("|", UiSettings.Current.StartHiddenApps.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase));

    public static bool IsUserHidden(AppItem item) => UiSettings.Current.StartHiddenApps.ContainsKey(item.App.Id);

    /// <summary>Hides a program from "All apps", the drawer and the pinned ones. Search still finds it.</summary>
    public void Hide(AppItem item)
    {
        UiSettings.Current.StartHiddenApps[item.App.Id] = item.Name;
        UiSettings.Save();
    }

    private void RebuildLists()
    {
        if (_apps.Count == 0) return;
        BuildFolders();
        RebuildAll();
        RebuildPinned();
    }

    public event Action? PinnedChanged;

    public bool IsPinned(AppItem item) => _pins is not null && StartPinList.IsPinned(_pins, item.App.Id);

    /// <summary>The user's folder the program is in, if any.</summary>
    public PinFolderItem? FolderOf(AppItem item) => Pinned.OfType<PinFolderItem>().FirstOrDefault(f => f.Apps.Contains(item));

    public IEnumerable<PinFolderItem> PinFolders => Pinned.OfType<PinFolderItem>();

    public void Pin(AppItem item) { if (_pins is not null) SavePins(StartPinList.Pin(_pins, item.App.Id)); }

    public void Unpin(AppItem item) { if (_pins is not null) SavePins(StartPinList.Unpin(_pins, item.App.Id)); }

    public void MoveToFront(object entry)
    {
        if (_pins is null || EntryOf(entry) is not { } pin) return;
        SavePins(StartPinList.MoveToFront(_pins, pin));
    }

    /// <summary>Drag and drop: the program joins the folder, or makes a new folder with the program it was dropped on.</summary>
    public void Group(AppItem dragged, object target)
    {
        if (_pins is null || EntryOf(target) is not { } pin || target == dragged) return;
        var pins = IsPinned(dragged) ? _pins : StartPinList.Pin(_pins, dragged.App.Id);
        SavePins(StartPinList.Group(pins, dragged.App.Id, pin, Strings.StartNewFolder));
    }

    /// <summary>
    /// Drag and drop: puts a pinned program or folder before or after another pinned entry. A program that
    /// wasn't pinned (dragged from the drawer) is pinned at that place; one dragged out of a folder leaves it.
    /// </summary>
    public void PinnedMove(object dragged, object target, bool after)
    {
        if (_pins is null || EntryOf(target) is not { } to || dragged == target) return;
        var pins = dragged is AppItem a && !IsPinned(a) ? StartPinList.Pin(_pins, a.App.Id) : _pins;
        SavePins(dragged switch
        {
            AppItem app => DrawerLayout.Move(pins, app.App.Id, null, to, after),
            PinFolderItem folder => DrawerLayout.Move(pins, null, folder.Pin, to, after),
            _ => pins,
        });
    }

    public void AddToFolder(AppItem item, PinFolderItem folder)
    {
        if (_pins is null) return;
        var pins = IsPinned(item) ? _pins : StartPinList.Pin(_pins, item.App.Id);
        SavePins(StartPinList.Group(pins, item.App.Id, folder.Pin, Strings.StartNewFolder));
    }

    public void NewFolder(AppItem item) { if (_pins is not null) SavePins(StartPinList.NewFolder(_pins, item.App.Id, Strings.StartNewFolder)); }

    public void TakeOutOfFolder(AppItem item) { if (_pins is not null) SavePins(StartPinList.TakeOut(_pins, item.App.Id)); }

    public void RenameFolder(PinFolderItem folder, string name)
    {
        name = name.Trim();
        if (_pins is null || name.Length == 0 || name == folder.Name) return;
        SavePins(StartPinList.Rename(_pins, folder.Pin, name));
    }

    public void Ungroup(PinFolderItem folder) { if (_pins is not null) SavePins(StartPinList.Ungroup(_pins, folder.Pin)); }

    private StartPin? EntryOf(object entry) => entry switch
    {
        PinFolderItem folder => folder.Pin,
        AppItem app => _pins?.FirstOrDefault(p => !p.IsFolder && p.Holds(app.App.Id)),
        _ => null,
    };

    private void SavePins(List<StartPin> pins)
    {
        if (ReferenceEquals(pins, _pins)) return;
        _pins = pins;
        try { StartPinList.Save(PinFile, pins); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Start: could not save pins: {ex.Message}"); }
        RebuildPinned();
    }

    // ---- The Material app drawer: the user's order and folders ----

    public static string DrawerFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "drawer.json");

    private List<StartPin>? _drawer;

    /// <summary>Raised after the drawer's order or folders changed.</summary>
    public event Action? DrawerChanged;

    /// <summary>Lays out the drawer from its saved order, adding newly installed programs.</summary>
    private void RebuildDrawer()
    {
        if (_apps.Count == 0) return;
        var apps = _apps.Select(a => a.App).ToList();
        if (_drawer is null)
        {
            try { _drawer = StartPinList.Load(DrawerFile); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Start: could not read the drawer order: {ex.Message}"); }
            if (_drawer is null or { Count: 0 })
            {
                _drawer = DrawerLayout.Defaults(apps, Strings.StartWindowsTools);
                SaveDrawerFile();
            }
        }
        var merged = DrawerLayout.Merge(StartLayout.AdoptIds(_drawer, apps), apps, Strings.StartWindowsTools);
        if (!ReferenceEquals(merged, _drawer))
        {
            _drawer = merged;
            SaveDrawerFile();
        }
        ShowDrawer();
    }

    private void ShowDrawer()
    {
        Drawer.Clear();
        foreach (var pin in _drawer ?? [])
        {
            if (!pin.IsFolder)
            {
                if (Shown(pin.AppId!) is { } item) Drawer.Add(item);
                continue;
            }
            var apps = pin.Apps!.Select(Shown).OfType<AppItem>().ToList();
            if (apps.Count > 0) Drawer.Add(new PinFolderItem(pin, apps));
        }
        DrawerChanged?.Invoke();
    }

    private void SaveDrawerFile()
    {
        try { StartPinList.Save(DrawerFile, _drawer ?? []); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Start: could not save the drawer order: {ex.Message}"); }
    }

    private void SaveDrawer(List<StartPin> layout)
    {
        if (ReferenceEquals(layout, _drawer)) return;
        _drawer = layout;
        SaveDrawerFile();
        ShowDrawer();
    }

    private StartPin? DrawerEntryOf(object entry) => entry switch
    {
        PinFolderItem folder => folder.Pin,
        AppItem app => _drawer?.FirstOrDefault(p => !p.IsFolder && p.Holds(app.App.Id)),
        _ => null,
    };

    /// <summary>The drawer folder a program is in, if any.</summary>
    public PinFolderItem? DrawerFolderOf(AppItem item) => Drawer.OfType<PinFolderItem>().FirstOrDefault(f => f.Apps.Contains(item));

    public IEnumerable<PinFolderItem> DrawerFolders => Drawer.OfType<PinFolderItem>();

    /// <summary>Drag and drop: puts a program or a folder before or after another entry.</summary>
    public void DrawerMove(object dragged, object target, bool after)
    {
        if (_drawer is null || DrawerEntryOf(target) is not { } to) return;
        SaveDrawer(dragged switch
        {
            AppItem app => DrawerLayout.Move(_drawer, app.App.Id, null, to, after),
            PinFolderItem folder => DrawerLayout.Move(_drawer, null, folder.Pin, to, after),
            _ => _drawer,
        });
    }

    /// <summary>Drag and drop: a program dropped on another makes a folder; dropped on a folder, it joins it.</summary>
    public void DrawerGroup(AppItem dragged, object target)
    {
        if (_drawer is null || DrawerEntryOf(target) is not { } pin || target == dragged) return;
        SaveDrawer(StartPinList.Group(_drawer, dragged.App.Id, pin, Strings.StartNewFolder));
    }

    public void DrawerAddToFolder(AppItem item, PinFolderItem folder)
    {
        if (_drawer is not null) SaveDrawer(StartPinList.Group(_drawer, item.App.Id, folder.Pin, Strings.StartNewFolder));
    }

    public void DrawerNewFolder(AppItem item) { if (_drawer is not null) SaveDrawer(StartPinList.NewFolder(_drawer, item.App.Id, Strings.StartNewFolder)); }

    public void DrawerTakeOut(AppItem item) { if (_drawer is not null) SaveDrawer(StartPinList.TakeOut(_drawer, item.App.Id)); }

    public void DrawerRename(PinFolderItem folder, string name)
    {
        name = name.Trim();
        if (_drawer is null || name.Length == 0 || name == folder.Name) return;
        SaveDrawer(StartPinList.Rename(_drawer, folder.Pin, name));
    }

    public void DrawerUngroup(PinFolderItem folder) { if (_drawer is not null) SaveDrawer(StartPinList.Ungroup(_drawer, folder.Pin)); }

    /// <summary>Back to the first layout: programs and folders by name, the user's own folders gone.</summary>
    public void DrawerSortByName()
    {
        if (_apps.Count == 0) return;
        SaveDrawer(DrawerLayout.Defaults(_apps.Select(a => a.App).ToList(), Strings.StartWindowsTools));
    }

    /// <summary>Fetches the item's icon on the worker thread and hands it to the UI when ready.</summary>
    public void LoadIcon(IconItem item, string path)
    {
        // A picture the user chose comes first.
        if (CustomIcons.Find(item is AppItem a ? CustomIcons.KeysOf(a.App) : [path]) is { } own)
        {
            item.Icon = own;
            return;
        }
        _work.Add(() =>
        {
            // A large, sharp icon from Windows' image factory; the 32-pixel icon when it has none.
            if (ShellImages.Icon(path, AdaptiveIcons.SourceSize) is { } large)
            {
                var image = AdaptiveIcons.ToBitmap(large);
                _ui.BeginInvoke(() => item.Icon = image);
                return;
            }
            var handle = WindowsPins.LargeIcon(new PinnedApp(path, null, null, ""));
            if (handle == 0) return;
            try
            {
                var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                    handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                _ui.BeginInvoke(() => item.Icon = source);
            }
            catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.COMException) { }
            finally { JumpLists.DestroyIcon(handle); }
        });
    }

    /// <summary>For the self-check: reads the Apps folder on the calling thread.</summary>
    public static int CountNow() => AppsFolder.List().Count;
}
