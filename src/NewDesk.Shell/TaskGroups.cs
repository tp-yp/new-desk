using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Media;
using ManagedShell.WindowsTasks;

namespace NewDesk.Shell;

/// <summary>All open windows of one program, shown as one taskbar button (as Windows 11 does).</summary>
public sealed class TaskGroup : INotifyPropertyChanged
{
    public TaskGroup(string key) => Key = key;

    public string Key { get; }
    public ObservableCollection<ApplicationWindow> Windows { get; } = [];

    public ApplicationWindow First => Windows[0];
    public ImageSource? Icon => Windows.Count > 0 ? First.Icon : null;
    public int Count => Windows.Count;
    public bool IsMultiple => Windows.Count > 1;

    public string Title => Windows.Count switch
    {
        0 => "",
        1 => First.Title,
        _ => string.Join(Environment.NewLine, Windows.Select(w => w.Title)),
    };

    /// <summary>Active if any of its windows is in front; flashing if any asks for attention.</summary>
    public ApplicationWindow.WindowState State =>
        Windows.Any(w => w.State == ApplicationWindow.WindowState.Active) ? ApplicationWindow.WindowState.Active
        : Windows.Any(w => w.State == ApplicationWindow.WindowState.Flashing) ? ApplicationWindow.WindowState.Flashing
        : ApplicationWindow.WindowState.Inactive;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void NotifyAll()
    {
        foreach (var name in new[] { nameof(Icon), nameof(Count), nameof(IsMultiple), nameof(Title), nameof(State) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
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
        Refresh();
    }

    public ObservableCollection<TaskGroup> Groups { get; } = [];

    private static string KeyOf(ApplicationWindow w) =>
        !string.IsNullOrEmpty(w.AppUserModelID) ? "aumid:" + w.AppUserModelID
        : !string.IsNullOrEmpty(w.WinFileName) ? "exe:" + w.WinFileName.ToUpperInvariant()
        : "hwnd:" + w.Handle;

    private void OnWindowsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Refresh();

    private void OnWindowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ApplicationWindow.ShowInTaskbar):
                if (sender is ApplicationWindow changed) Describe("Window changed", changed);
                Refresh();
                break;
            case nameof(ApplicationWindow.State) or nameof(ApplicationWindow.Title) or nameof(ApplicationWindow.Icon):
                foreach (var g in Groups)
                    if (sender is ApplicationWindow w && g.Windows.Contains(w)) g.NotifyAll();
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
        }
        foreach (var gone in _watched.Where(w => !_windows.Contains(w)).ToList())
        {
            gone.PropertyChanged -= OnWindowPropertyChanged;
            _watched.Remove(gone);
        }

        var wanted = new List<(string Key, List<ApplicationWindow> Windows)>();
        foreach (var w in _windows.Where(w => w.ShowInTaskbar))
        {
            var key = KeyOf(w);
            var slot = wanted.FindIndex(x => x.Key == key);
            if (slot < 0) wanted.Add((key, [w]));
            else wanted[slot].Windows.Add(w);
        }

        for (var i = Groups.Count - 1; i >= 0; i--)
            if (!wanted.Any(x => x.Key == Groups[i].Key)) Groups.RemoveAt(i);

        foreach (var (key, windows) in wanted)
        {
            var group = Groups.FirstOrDefault(g => g.Key == key);
            if (group is null)
            {
                group = new TaskGroup(key);
                Groups.Add(group);
            }
            if (!group.Windows.SequenceEqual(windows))
            {
                group.Windows.Clear();
                foreach (var w in windows) group.Windows.Add(w);
            }
            group.NotifyAll();
        }
    }

    /// <summary>Log line explaining what the bar knows about a window, for windows that go missing.</summary>
    private static void Describe(string what, ApplicationWindow w) =>
        NewDesk.Platform.Log.Write($"{what}: \"{w.Title}\" class={w.ClassName} exe={w.WinFileName} aumid={w.AppUserModelID} uwp={w.IsUWP} shown={w.ShowInTaskbar}");

    public void Dispose()
    {
        _windows.CollectionChanged -= OnWindowsChanged;
        foreach (var w in _watched) w.PropertyChanged -= OnWindowPropertyChanged;
        _watched.Clear();
    }
}
