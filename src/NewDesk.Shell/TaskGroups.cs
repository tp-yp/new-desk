using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Media;
using ManagedShell.WindowsTasks;
using NewDesk.Platform;
using NewDesk.Core;

namespace NewDesk.Shell;

/// <summary>All open windows of one program, shown as one taskbar button (as Windows 11 does).</summary>
public sealed class TaskGroup : INotifyPropertyChanged
{
    public TaskGroup(string key) => Key = key;

    public string Key { get; }
    public ObservableCollection<ApplicationWindow> Windows { get; } = [];

    /// <summary>The pin this button belongs to, if the program is pinned.</summary>
    public PinnedApp? Pin { get; internal set; }

    public ApplicationWindow First => Windows[0];
    /// <summary>
    /// Like Windows, the program's own icon: the pin's when pinned, the Apps-folder one for Store apps
    /// (the icon their window reports can be an old one). Otherwise the window's icon.
    /// </summary>
    public ImageSource? Icon =>
        OwnIcon
        ?? (Theme.Current.UsesDrawer ? LargeIcon : null)
        ?? (Pin is not null ? PinService.IconOf(Pin) : null)
        ?? (Windows.Count > 0 && First.IsUWP && !string.IsNullOrEmpty(First.AppUserModelID) ? PinService.IconOfStoreApp(First.AppUserModelID) : null)
        ?? (Windows.Count > 0 ? First.Icon : null);
    /// <summary>The picture the user chose for this program, if any.</summary>
    private ImageSource? OwnIcon =>
        (Pin is not null ? CustomIcons.Find(CustomIcons.KeysOf(Pin)) : null)
        ?? (Windows.Count > 0 ? CustomIcons.Find(First.AppUserModelID, First.WinFileName) : null);

    /// <summary>The keys a picture of the user's own is kept under for this program.</summary>
    public string?[] IconKeys =>
        [.. (Pin is not null ? CustomIcons.KeysOf(Pin) : []), .. (Windows.Count > 0 ? new[] { First.AppUserModelID, First.WinFileName } : [])];

    /// <summary>
    /// Android and Mac: the program's icon at 160 pixels, so it stays sharp drawn large on its circle or
    /// rounded square (the usual 32-pixel icon looks blurred there).
    /// </summary>
    private ImageSource? LargeIcon =>
        PinService.LargeIconOf(Pin?.LaunchPath
            ?? (Windows.Count == 0 ? null
                : First.IsUWP && !string.IsNullOrEmpty(First.AppUserModelID) ? WindowsPins.StoreAppPath(First.AppUserModelID)
                : First.WinFileName));

    public int Count => Windows.Count;
    public bool IsRunning => Windows.Count > 0;
    public bool IsMultiple => Windows.Count > 1;

    public string Title => Windows.Count switch
    {
        0 => Pin?.Name ?? "",
        1 => First.Title,
        _ => string.Join(Environment.NewLine, Windows.Select(w => w.Title)),
    };

    /// <summary>Active if any of its windows is in front; flashing if any asks for attention.</summary>
    public ApplicationWindow.WindowState State =>
        Windows.Any(w => w.State == ApplicationWindow.WindowState.Active) ? ApplicationWindow.WindowState.Active
        : Windows.Any(w => w.State == ApplicationWindow.WindowState.Flashing) ? ApplicationWindow.WindowState.Flashing
        : ApplicationWindow.WindowState.Inactive;

    /// <summary>The program's work as it tells the taskbar (copying, downloading...), shown on the line under the button.</summary>
    public TaskProgressKind ProgressKind { get; private set; }

    /// <summary>How much of it is done, 0 to 1.</summary>
    public double ProgressDone { get; private set; }

    public bool HasProgress => ProgressKind != TaskProgressKind.None;

    /// <summary>For the screenshots.</summary>
    internal void ShowSampleProgress(TaskProgressKind kind, double done) => (ProgressKind, ProgressDone) = (kind, done);

    /// <summary>Apart from <see cref="NotifyAll"/>: a copy reports many times a second, and the icon need not be drawn again each time.</summary>
    internal void UpdateProgress()
    {
        var (kind, done) = TaskProgress.Of(Windows.Select(w => ((int)w.ProgressState, w.ProgressValue)));
        if (kind == ProgressKind && Math.Abs(done - ProgressDone) < 0.002 && (done is not (0 or 1) || done == ProgressDone)) return;
        (ProgressKind, ProgressDone) = (kind, done);
        foreach (var name in new[] { nameof(ProgressKind), nameof(ProgressDone), nameof(HasProgress) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>The button left the bar: the last window of a program that isn't pinned closed.</summary>
    public bool IsRemoved { get; private set; }
    public event Action? Removed;

    /// <summary><see cref="Windows"/> keeps its last window (open menus still use it), so only this tells it is gone.</summary>
    internal void MarkRemoved()
    {
        IsRemoved = true;
        Removed?.Invoke();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void NotifyAll()
    {
        foreach (var name in new[] { nameof(Icon), nameof(Count), nameof(IsRunning), nameof(IsMultiple), nameof(Title), nameof(State) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        UpdateProgress();
    }
}

/// <summary>
/// Groups ManagedShell's window list by program. A program is identified by its AppUserModelID
/// (what Windows itself groups by), falling back to its executable path.
/// </summary>
public sealed class TaskGrouper : IDisposable
{
    private readonly ObservableCollection<ApplicationWindow> _windows;
    private readonly HashSet<ApplicationWindow> _watched = [];

    public TaskGrouper(ObservableCollection<ApplicationWindow> windows)
    {
        _windows = windows;
        _windows.CollectionChanged += OnWindowsChanged;
        PinService.Changed += OnPinsChanged;
        CustomIcons.Changed += OnIconsChanged;
        Refresh();
    }

    private void OnIconsChanged()
    {
        foreach (var g in Groups) g.NotifyAll();
    }

    private void OnPinsChanged(object? sender, EventArgs e) => Refresh();

    public ObservableCollection<TaskGroup> Groups { get; } = [];

    private static string PinKey(PinnedApp pin) => "pin:" + pin.LaunchPath.ToUpperInvariant();

    /// <summary>
    /// The window's program ID. File Explorer windows don't report one, but Explorer's pin and jump
    /// list use a fixed ID, so they get that one.
    /// </summary>
    internal static string? AppIdOf(ApplicationWindow w) =>
        !string.IsNullOrEmpty(w.AppUserModelID) ? w.AppUserModelID
        : NewDesk.Platform.JumpLists.IsExplorer(w.WinFileName) ? NewDesk.Platform.JumpLists.ExplorerAppId
        : null;

    private static string KeyOf(ApplicationWindow w, IReadOnlyList<PinnedApp> pins) =>
        PinList.IndexOf(pins, AppIdOf(w), w.WinFileName) is var i and >= 0 ? PinKey(pins[i])
        : !string.IsNullOrEmpty(w.AppUserModelID) ? "aumid:" + w.AppUserModelID
        : !string.IsNullOrEmpty(w.WinFileName) ? "exe:" + w.WinFileName.ToUpperInvariant()
        : "hwnd:" + w.Handle;

    private void OnWindowsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Refresh();

    private void OnWindowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ApplicationWindow.ShowInTaskbar):
                if (sender is ApplicationWindow changed)
                {
                    Describe("Window changed", changed);
                    StartupQuiet.Consider(changed);
                }
                Refresh();
                break;
            case nameof(ApplicationWindow.State) or nameof(ApplicationWindow.Title) or nameof(ApplicationWindow.Icon):
                foreach (var g in Groups)
                    if (sender is ApplicationWindow w && g.Windows.Contains(w)) g.NotifyAll();
                break;
            case nameof(ApplicationWindow.ProgressState) or nameof(ApplicationWindow.ProgressValue):
                foreach (var g in Groups)
                    if (sender is ApplicationWindow w && g.Windows.Contains(w)) g.UpdateProgress();
                break;
        }
    }

    /// <summary>Rebuilds the groups, keeping existing group objects and their first-seen order.</summary>
    private void Refresh()
    {
        // Watch every window, including hidden ones, so a window that becomes visible regroups.
        foreach (var w in _windows.Where(w => _watched.Add(w)))
        {
            w.PropertyChanged += OnWindowPropertyChanged;
            Describe("Window", w);
            StartupQuiet.Consider(w);
        }
        foreach (var gone in _watched.Where(w => !_windows.Contains(w)).ToList())
        {
            gone.PropertyChanged -= OnWindowPropertyChanged;
            _watched.Remove(gone);
        }

        // Pinned programs first, in pin order, whether running or not; then the other running programs.
        var pins = PinService.Pins;
        var wanted = pins.Select(p => (Key: PinKey(p), Pin: (PinnedApp?)p, Windows: new List<ApplicationWindow>())).ToList();
        foreach (var w in _windows.Where(w => w.ShowInTaskbar))
        {
            var key = KeyOf(w, pins);
            var slot = wanted.FindIndex(x => x.Key == key);
            if (slot < 0) wanted.Add((key, null, [w]));
            else wanted[slot].Windows.Add(w);
        }

        for (var i = Groups.Count - 1; i >= 0; i--)
        {
            if (wanted.Any(x => x.Key == Groups[i].Key)) continue;
            var gone = Groups[i];
            Groups.RemoveAt(i);
            gone.MarkRemoved();
        }

        // Running programs keep the place they had; new ones go to the end.
        var order = wanted
            .Select((x, index) => (x.Key, Rank: x.Pin is not null ? index
                : Groups.FirstOrDefault(g => g.Key == x.Key) is { } existing ? pins.Count + Groups.IndexOf(existing)
                : pins.Count + Groups.Count + index))
            .OrderBy(x => x.Rank)
            .Select(x => x.Key)
            .ToList();

        foreach (var (key, pin, windows) in wanted)
        {
            var group = Groups.FirstOrDefault(g => g.Key == key);
            if (group is null)
            {
                group = new TaskGroup(key);
                Groups.Add(group);
            }
            group.Pin = pin;
            if (!group.Windows.SequenceEqual(windows))
            {
                group.Windows.Clear();
                foreach (var w in windows) group.Windows.Add(w);
            }
            group.NotifyAll();
        }

        for (var target = 0; target < order.Count; target++)
        {
            var current = Groups.IndexOf(Groups.First(g => g.Key == order[target]));
            if (current != target) Groups.Move(current, target);
        }
    }

    /// <summary>
    /// After the user dragged buttons: the pinned ones' new order is saved. Programs that aren't pinned
    /// keep the place they were dropped in for as long as they run (Refresh keeps existing places).
    /// </summary>
    public void SaveOrder() => PinService.Reorder(Groups.Where(g => g.Pin is not null).Select(g => g.Pin!).ToList());

    /// <summary>Log line explaining what the bar knows about a window, for windows that go missing.</summary>
    private static void Describe(string what, ApplicationWindow w) =>
        NewDesk.Platform.Log.Write($"{what}: \"{w.Title}\" class={w.ClassName} exe={w.WinFileName} aumid={w.AppUserModelID} uwp={w.IsUWP} shown={w.ShowInTaskbar}");

    public void Dispose()
    {
        _windows.CollectionChanged -= OnWindowsChanged;
        PinService.Changed -= OnPinsChanged;
        CustomIcons.Changed -= OnIconsChanged;
        foreach (var w in _watched) w.PropertyChanged -= OnWindowPropertyChanged;
        _watched.Clear();
    }
}
