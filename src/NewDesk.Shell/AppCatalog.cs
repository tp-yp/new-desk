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

    private List<AppItem> _apps = [];
    private readonly Dictionary<string, FolderItem> _folders = new(StringComparer.CurrentCultureIgnoreCase);

    /// <summary>Every program, including the ones "All apps" leaves out (search finds those too).</summary>
    public IReadOnlyList<AppItem> Apps => _apps;

    /// <summary>The rows of "All apps": programs and folders by name, with an open folder's programs under it.</summary>
    public ObservableCollection<object> All { get; } = [];
    /// <summary>The pinned area: programs (<see cref="AppItem"/>) and the user's folders (<see cref="PinFolderItem"/>).</summary>
    public ObservableCollection<object> Pinned { get; } = [];
    public ObservableCollection<FileItem> Recent { get; } = [];
    /// <summary>The Material app drawer: every program (folders opened up), by name.</summary>
    public ObservableCollection<AppItem> Drawer { get; } = [];
    public bool IsLoaded { get; private set; }
    public event Action? Loaded;

    public AppCatalog(Dispatcher ui)
    {
        _ui = ui;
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

    /// <summary>Reads the Apps folder again in the background (skipped if a read is already running).</summary>
    public void Refresh()
    {
        if (Interlocked.Exchange(ref _refreshing, 1) == 1) return;
        _work.Add(() =>
        {
            try
            {
                var started = DateTime.UtcNow;
                var links = AppsFolder.StartLinks();
                var apps = AppSearch.Clean(StartLayout.Assign(AppsFolder.List(), links));
                var recent = AppsFolder.RecentFiles(6);
                Log.Write($"Start: {apps.Count} apps ({apps.Count(a => a.Hidden)} only in Windows Tools, {apps.Count(a => a.Folder is not null)} in folders), " +
                          $"{links.Count} shortcuts, {recent.Count} recent files, read in {(DateTime.UtcNow - started).TotalMilliseconds:0} ms.");
                _ui.BeginInvoke(() => { Apply(apps); ApplyRecent(recent); });
            }
            finally { Interlocked.Exchange(ref _refreshing, 0); }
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
        if (!items.Select(i => i.App).SequenceEqual(_apps.Select(i => i.App)))
        {
            _apps = items;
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
        RebuildPinned();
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
                if (Installed(pin.AppId!) is { } item) Pinned.Add(item);
                continue;
            }
            var apps = pin.Apps!.Select(Installed).OfType<AppItem>().ToList();
            if (apps.Count > 0) Pinned.Add(new PinFolderItem(pin, apps));
        }
        PinnedChanged?.Invoke();
    }

    private void BuildFolders()
    {
        var open = _folders.Values.Where(f => f.IsOpen).Select(f => f.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        _folders.Clear();
        foreach (var app in _apps.Where(a => !a.App.Hidden && a.App.Folder is not null))
        {
            if (!_folders.TryGetValue(app.App.Folder!, out var folder))
                folder = _folders[app.App.Folder!] = new FolderItem(app.App.Folder!) { IsOpen = open.Contains(app.App.Folder!) };
            folder.Apps.Add(app);
        }
    }

    /// <summary>Lays out "All apps" again, keeping open folders open.</summary>
    private void RebuildAll()
    {
        Drawer.Clear();
        foreach (var app in _apps.Where(a => !a.App.Hidden).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
            Drawer.Add(app);
        var top = _apps.Where(a => !a.App.Hidden && a.App.Folder is null).Select(a => (Name: a.Name, Row: (object)a))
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

    /// <summary>Fetches the item's icon on the worker thread and hands it to the UI when ready.</summary>
    public void LoadIcon(IconItem item, string path)
    {
        _work.Add(() =>
        {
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
