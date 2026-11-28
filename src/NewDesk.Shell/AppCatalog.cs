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
    public string Group => AppSearch.GroupOf(App.Name);

    internal void Update(StartApp app)
    {
        if (app == App) return;
        App = app;
        OnChanged(nameof(Name));
    }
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
    private List<string>? _pinIds;
    private int _refreshing;

    public ObservableCollection<AppItem> All { get; } = [];
    public ObservableCollection<AppItem> Pinned { get; } = [];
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
                var apps = AppSearch.Clean(AppsFolder.List());
                Log.Write($"Start: {apps.Count} apps read in {(DateTime.UtcNow - started).TotalMilliseconds:0} ms.");
                _ui.BeginInvoke(() => Apply(apps));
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
        if (!items.Select(i => i.App).SequenceEqual(All.Select(i => i.App)))
        {
            All.Clear();
            foreach (var item in items) All.Add(item);
        }

        if (_pinIds is null)
        {
            try
            {
                _pinIds = StartPinList.Load(PinFile);
                if (_pinIds is null)
                {
                    _pinIds = StartPinList.DefaultsFor(apps);
                    StartPinList.Save(PinFile, _pinIds);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Write($"Start: could not read or save pins: {ex.Message}");
                _pinIds ??= [];
            }
        }
        RebuildPinned();
        IsLoaded = true;
        Loaded?.Invoke();
    }

    private void RebuildPinned()
    {
        Pinned.Clear();
        foreach (var id in _pinIds ?? [])
            if (_byId.TryGetValue(id, out var item) && All.Contains(item)) Pinned.Add(item);
    }

    public bool IsPinned(AppItem item) => _pinIds?.Contains(item.App.Id, StringComparer.OrdinalIgnoreCase) == true;

    public void Pin(AppItem item)
    {
        if (_pinIds is null || IsPinned(item)) return;
        SavePins([.. _pinIds, item.App.Id]);
    }

    public void Unpin(AppItem item) =>
        SavePins((_pinIds ?? []).Where(id => !string.Equals(id, item.App.Id, StringComparison.OrdinalIgnoreCase)).ToList());

    public void MoveToFront(AppItem item) =>
        SavePins([item.App.Id, .. (_pinIds ?? []).Where(id => !string.Equals(id, item.App.Id, StringComparison.OrdinalIgnoreCase))]);

    private void SavePins(List<string> ids)
    {
        _pinIds = ids;
        try { StartPinList.Save(PinFile, ids); }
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
