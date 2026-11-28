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

/// <summary>A notification a tray program sent (a "balloon"). Windows still shows its own pop-up for it.</summary>
public sealed class NotificationEntry
{
    internal NotificationEntry(NotificationBalloon balloon)
    {
        Balloon = balloon;
        Title = balloon.Title ?? "";
        Text = balloon.Info ?? "";
        App = balloon.NotifyIcon?.Title?.Split('\n')[0].Trim() ?? "";
        AppIcon = balloon.NotifyIcon?.Icon;
        Received = balloon.Received == default ? DateTime.Now : balloon.Received;
    }

    internal NotificationBalloon Balloon { get; }
    public string Title { get; }
    public string Text { get; }
    public string App { get; }
    public ImageSource? AppIcon { get; }
    public DateTime Received { get; }
    public string Time => Received.ToString("t", CultureInfo.CurrentCulture);
}

/// <summary>Notifications kept for the clock panel, shared by all bars.</summary>
internal static class NotificationCenter
{
    public static ObservableCollection<NotificationEntry> Entries { get; } = [];

    /// <summary>True when something arrived since the clock panel was last opened (the dot on the clock).</summary>
    public static bool HasUnread { get; private set; }

    public static event Action? Changed;

    public static void Attach(NotificationArea tray) =>
        tray.NotificationBalloonShown += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Balloon.Title) && string.IsNullOrWhiteSpace(e.Balloon.Info)) return;
            // Windows also gets this notification and shows its own pop-up; NewDesk only keeps a copy.
            e.Handled = true;
            Entries.Insert(0, new NotificationEntry(e.Balloon));
            while (Entries.Count > 50) Entries.RemoveAt(Entries.Count - 1);
            HasUnread = true;
            Changed?.Invoke();
        };

    public static void MarkRead()
    {
        if (!HasUnread) return;
        HasUnread = false;
        Changed?.Invoke();
    }

    public static void Remove(NotificationEntry entry)
    {
        Entries.Remove(entry);
        Changed?.Invoke();
    }

    public static void Clear()
    {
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
            Popups.AllowAnyForeground();
            entry.Balloon.Click();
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
