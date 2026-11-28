using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ManagedShell.WindowsTray;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>A notification in the clock panel: from Windows' notification centre, or from a tray program.</summary>
public sealed class NotificationEntry
{
    private readonly NotificationBalloon? _balloon;
    private readonly string? _launchUri;
    private readonly string? _appId;

    internal NotificationEntry(NotificationBalloon balloon)
    {
        _balloon = balloon;
        Title = balloon.Title ?? "";
        Text = balloon.Info ?? "";
        App = balloon.NotifyIcon?.Title?.Split('\n')[0].Trim() ?? "";
        AppIcon = balloon.NotifyIcon?.Icon;
        Received = balloon.Received == default ? DateTime.Now : balloon.Received;
    }

    internal NotificationEntry(StoredToast toast, string app, ImageSource? icon)
    {
        StoreId = toast.Id;
        _appId = toast.AppId;
        _launchUri = toast.Content.LaunchUri;
        Title = toast.Content.Title;
        Text = toast.Content.Body;
        App = app;
        AppIcon = icon;
        Received = toast.Arrived;
    }

    /// <summary>The notification's id in Windows' store, or null for a tray program's notification.</summary>
    internal long? StoreId { get; }
    public string Title { get; }
    public string Text { get; }
    public string App { get; }
    public ImageSource? AppIcon { get; }
    public DateTime Received { get; }
    public string Time => Received.Date == DateTime.Today
        ? Received.ToString("t", CultureInfo.CurrentCulture)
        : Received.ToString("g", CultureInfo.CurrentCulture);

    /// <summary>What a click does: the notification's link if it has one, else the app that sent it.</summary>
    internal void Activate()
    {
        Popups.AllowAnyForeground();
        if (_balloon is not null)
        {
            _balloon.Click();
            return;
        }
        if (_launchUri is not null)
        {
            Shell.Open(_launchUri);
            return;
        }
        if (string.IsNullOrEmpty(_appId)) return;
        // Desktop programs registered by path ("{folder-guid}\\app.exe") open by their file; others through the Apps folder.
        var path = TrayLayout.ExpandKnownFolder(_appId, KnownFolders.Resolve);
        if (path is not null && path != _appId && System.IO.File.Exists(path)) Shell.Open(path);
        else WindowsPins.Launch(new PinnedApp(WindowsPins.StoreAppPath(_appId), _appId, null, App));
    }
}

/// <summary>
/// Notifications for the clock panel, shared by all bars. When Windows' notification store can be
/// read, it shows everything Windows' own notification centre has. Otherwise it keeps the
/// notifications tray programs send (Windows still shows its own pop-ups for those).
/// </summary>
internal static class NotificationCenter
{
    public static ObservableCollection<NotificationEntry> Entries { get; } = [];

    private static readonly List<NotificationEntry> Balloons = [];
    private static readonly Dictionary<string, (string Name, ImageSource? Icon)> Apps = new(StringComparer.OrdinalIgnoreCase);
    private static List<long> _inStore = [];
    private static bool _storeReadable;
    private static DateTime _lastOpened = DateTime.Now;
    private static DispatcherTimer? _debounce;
    private static System.IO.FileSystemWatcher? _watcher;
    private static bool _reading;

    /// <summary>True when something arrived since the clock panel was last opened (the dot on the clock).</summary>
    public static bool HasUnread { get; private set; }

    public static event Action? Changed;

    public static void Attach(NotificationArea? tray, Dispatcher ui)
    {
        if (tray is not null)
            tray.NotificationBalloonShown += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Balloon.Title) && string.IsNullOrWhiteSpace(e.Balloon.Info)) return;
                // Windows also gets this notification and shows its own pop-up; NewDesk only keeps a copy.
                e.Handled = true;
                Balloons.Insert(0, new NotificationEntry(e.Balloon));
                while (Balloons.Count > 50) Balloons.RemoveAt(Balloons.Count - 1);
                if (!_storeReadable)
                {
                    HasUnread = true;
                    Publish(Balloons);
                }
            };

        _debounce = new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => { _debounce!.Stop(); Refresh(); }, ui);
        _debounce.Stop();
        _watcher = WindowsNotifications.Watch(() => ui.BeginInvoke(() => { _debounce.Stop(); _debounce.Start(); }));
        Refresh();
    }

    public static void Detach()
    {
        _watcher?.Dispose();
        _watcher = null;
        _debounce?.Stop();
    }

    /// <summary>Reads Windows' store in the background, then updates the list on the UI thread.</summary>
    public static void Refresh()
    {
        if (_reading || _debounce is null) return;
        _reading = true;
        var ui = _debounce.Dispatcher;
        Task.Run(() => WindowsNotifications.Read()).ContinueWith(t =>
        {
            ui.BeginInvoke(() =>
            {
                _reading = false;
                var toasts = t.IsCompletedSuccessfully ? t.Result : null;
                _storeReadable = toasts is not null;
                if (toasts is null)
                {
                    Publish(Balloons);
                    return;
                }
                _inStore = toasts.Select(x => x.Id).ToList();
                if (toasts.Any(x => x.Arrived > _lastOpened)) HasUnread = true;
                Publish(toasts.Select(x =>
                {
                    var (name, icon) = AppOf(x.AppId);
                    return new NotificationEntry(x, name, icon);
                }).ToList());
            });
        }, TaskScheduler.Default);
    }

    private static (string Name, ImageSource? Icon) AppOf(string appId)
    {
        if (Apps.TryGetValue(appId, out var known)) return known;
        string name;
        ImageSource? icon;
        var path = TrayLayout.ExpandKnownFolder(appId, KnownFolders.Resolve);
        if (path is not null && path != appId && System.IO.File.Exists(path))
        {
            name = System.IO.Path.GetFileNameWithoutExtension(path);
            try { name = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 0 } d ? d : name; }
            catch (System.IO.FileNotFoundException) { }
            icon = PinService.IconOf(new PinnedApp(path, null, path, name));
        }
        else
        {
            name = WindowsPins.StoreAppName(appId);
            icon = PinService.IconOfStoreApp(appId);
        }
        return Apps[appId] = (name, icon);
    }

    private static void Publish(IReadOnlyList<NotificationEntry> entries)
    {
        Entries.Clear();
        foreach (var e in entries) Entries.Add(e);
        Changed?.Invoke();
    }

    public static void MarkRead()
    {
        _lastOpened = DateTime.Now;
        if (!HasUnread) return;
        HasUnread = false;
        Changed?.Invoke();
    }

    public static void Remove(NotificationEntry entry)
    {
        if (entry.StoreId is { } id) WindowsNotifications.Dismiss([id], _inStore);
        Balloons.Remove(entry);
        Entries.Remove(entry);
        Changed?.Invoke();
    }

    public static void Clear()
    {
        WindowsNotifications.Dismiss(Entries.Where(e => e.StoreId is not null).Select(e => e.StoreId!.Value).ToList(), _inStore);
        Balloons.Clear();
        Entries.Clear();
        HasUnread = false;
        Changed?.Invoke();
    }
}

/// <summary>
/// The clock's panel: notifications from tray programs, the time, today's date (with the Hebrew date)
/// and a month calendar. Windows' own notification centre is one click away for app notifications
/// NewDesk can't read.
/// </summary>
public partial class CalendarPanel : PanelWindow
{
    private readonly DispatcherTimer _clock;

    public CalendarPanel()
    {
        Kind = PanelKind.Calendar;
        InitializeComponent();
        NotificationsTitle.Text = Strings.CalNotifications;
        ClearButton.Content = Strings.CalClearAll;
        NoNotifications.Text = Strings.CalNoNotifications;
        WindowsNotificationsButton.Content = Strings.CalWindowsNotifications;
        DateSettingsButton.Content = Strings.CalDateSettings;
        DateButton.ToolTip = Strings.CalToday;
        Notifications.ItemsSource = NotificationCenter.Entries;
        NotificationCenter.Changed += UpdateEmpty;
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) => UpdateTime();
        UpdateEmpty();
    }

    protected override void OnOpening()
    {
        UpdateTime();
        ShowToday();
        NotificationCenter.MarkRead();
        NotificationCenter.Refresh();
        UpdateEmpty();
        _clock.Start();
    }

    protected override void OnHidden() => _clock.Stop();

    private void UpdateEmpty()
    {
        var any = NotificationCenter.Entries.Count > 0;
        NoNotifications.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        ClearButton.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateTime()
    {
        var now = DateTime.Now;
        BigTime.Text = now.ToString("T", CultureInfo.CurrentCulture);
        LongDate.Text = now.ToString("D", CultureInfo.CurrentCulture);
        var hebrew = HebrewDate.Format(now);
        HebrewDateText.Text = hebrew ?? "";
        HebrewDateText.Visibility = hebrew is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowToday()
    {
        MonthCalendar.DisplayMode = System.Windows.Controls.CalendarMode.Month;
        MonthCalendar.DisplayDate = DateTime.Today;
        MonthCalendar.SelectedDate = null;
    }

    private void OnTodayClick(object sender, RoutedEventArgs e) => ShowToday();

    private void OnEntryClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not NotificationEntry entry) return;
        try
        {
            entry.Activate();
        }
        catch (Exception ex)
        {
            Log.Write($"Notification click failed: {ex.Message}");
        }
        NotificationCenter.Remove(entry);
        HidePanel(fromDeactivate: false);
    }

    private void OnEntryDismiss(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is NotificationEntry entry) NotificationCenter.Remove(entry);
        e.Handled = true;
    }

    private void OnClearAll(object sender, RoutedEventArgs e) => NotificationCenter.Clear();

    private void OnWindowsNotifications(object sender, RoutedEventArgs e)
    {
        HidePanel(fromDeactivate: false);
        WindowsPanels.OpenNotificationCenter();
    }

    private void OnDateSettings(object sender, RoutedEventArgs e) => OpenAndClose("ms-settings:dateandtime");
}
