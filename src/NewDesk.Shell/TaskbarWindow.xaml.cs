using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ManagedShell;
using ManagedShell.AppBar;
using ManagedShell.WindowsTasks;
using ManagedShell.WindowsTray;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// One taskbar on one monitor. It sits exactly where Explorer's taskbar was, inside the strip
/// Explorer still reserves, so it does not register an app bar or change the work area.
/// </summary>
public partial class TaskbarWindow : AppBarWindow
{
    /// <summary>Height of the Windows 11 taskbar, in device-independent pixels.</summary>
    public const double BarHeight = 48;

    private readonly DispatcherTimer _clockTimer;

    // Snapshot taken when a mouse button goes down on the bar, before anything changes focus.
    private nint _foregroundAtPress;
    private bool _flyoutWasOpen;

    public Brush TextBrush { get; }
    public Brush HoverBrush { get; }
    public Brush ActiveBrush { get; }
    public Brush FlashingBrush { get; } = Theme.Flashing;

    public TaskbarWindow(ShellManager shell, NetworkStatus network, AppBarScreen screen, string? hotkey)
        : base(shell.AppBarManager, shell.ExplorerHelper, shell.FullScreenHelper, screen, AppBarEdge.Bottom, AppBarMode.None, BarHeight)
    {
        RequiresScreenEdge = true;

        var light = Theme.IsLight();
        TextBrush = Theme.Text(light);
        HoverBrush = Theme.Hover(light);
        ActiveBrush = Theme.Active(light);

        InitializeComponent();

        Background = Theme.BarBackground(light);
        FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        if (shell.Tasks is { } tasks)
            TaskList.ItemsSource = tasks.CreateGroupedWindowsCollection();
        if (shell.NotificationArea is { IsFailed: false } tray)
        {
            AppTrayList.ItemsSource = tray.UnpinnedIcons;
            SystemTrayList.ItemsSource = SystemIconsWithoutNetwork(tray);
        }
        NetworkIcon.DataContext = network;

        BuildStartMenu(hotkey);

        PreviewMouseDown += OnBarPreviewMouseDown;

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => UpdateClock();
        UpdateClock();
        _clockTimer.Start();
    }

    protected override void CustomClosing() => _clockTimer.Stop();

    protected override void OnSourceInitialized(object sender, EventArgs e)
    {
        base.OnSourceInitialized(sender, e);
        // Like Windows' taskbar, clicking the bar must not take focus away from the app the user is in.
        // Otherwise every click makes the bar active, and "click the active window to minimize it" can't work.
        NoActivate.Apply(Handle);
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        ClockTime.Text = now.ToString("t", CultureInfo.CurrentCulture);
        ClockDate.Text = now.ToString("d", CultureInfo.CurrentCulture);
        Clock.ToolTip = now.ToString("D", CultureInfo.CurrentCulture);
    }

    // ---- Start button (phase 1: opens the Windows Start menu; our own comes in phase 2) ----

    /// <summary>
    /// Any press on the bar closes an open Windows pop-up, like clicking Windows' own taskbar does.
    /// If the press was on the button that opens pop-ups, that same click only closes it (a toggle).
    /// </summary>
    private void OnBarPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _foregroundAtPress = Flyouts.Foreground();
        _flyoutWasOpen = Flyouts.IsShellFlyout(_foregroundAtPress);
        if (_flyoutWasOpen) Flyouts.CloseOpen();
    }

    private void OnStartClick(object sender, RoutedEventArgs e)
    {
        if (!_flyoutWasOpen) Input.TapWindowsKey();
    }

    private void BuildStartMenu(string? hotkey)
    {
        StartMenu.Items.Add(MenuItem(Strings.MenuTaskManager, () => Launch("taskmgr.exe")));
        StartMenu.Items.Add(MenuItem(Strings.MenuSettings, () => Launch("ms-settings:")));
        StartMenu.Items.Add(new Separator());
        StartMenu.Items.Add(MenuItem(Strings.CrashButton, () =>
        {
            if (MessageBox.Show(Strings.CrashConfirm, Strings.AppName, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                App.SimulateHardCrash();
        }));
        StartMenu.Items.Add(MenuItem(Strings.RestoreButton, () => ((App)Application.Current).RestoreAndExit()));
        StartMenu.Items.Add(new MenuItem
        {
            Header = hotkey is null ? Strings.HotkeyMissing : string.Format(CultureInfo.InvariantCulture, Strings.HotkeyHint, hotkey),
            IsEnabled = false,
        });
    }

    private static MenuItem MenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private static void Launch(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write($"Could not open {target}: {ex.Message}");
        }
    }

    // ---- Task buttons ----

    private void OnTaskClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ApplicationWindow window) return;

        // Like Windows: clicking the window that is in front minimizes it, otherwise it comes to the front.
        if (_foregroundAtPress == window.Handle && window.CanMinimize)
            window.Minimize();
        else
            window.BringToFront();
    }

    private void OnTaskMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Right && (sender as FrameworkElement)?.DataContext is ApplicationWindow target)
        {
            ShowWindowMenu((FrameworkElement)sender, target);
            e.Handled = true;
            return;
        }
        if (e.ChangedButton != MouseButton.Middle) return;
        // Middle click opens a new instance of the same program, as on Windows.
        if ((sender as FrameworkElement)?.DataContext is ApplicationWindow { WinFileName: { Length: > 0 } path })
            Launch(path);
    }

    // ---- Clock: opens Windows' calendar and notifications until NewDesk's own arrive (phase 3) ----

    /// <summary>Right-click menu for a window button.</summary>
    private void ShowWindowMenu(FrameworkElement anchor, ApplicationWindow window)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        if (window.WinFileName is { Length: > 0 } path)
            menu.Items.Add(MenuItem(Strings.WindowNew, () => Launch(path)));
        if (window.IsMinimized)
            menu.Items.Add(MenuItem(Strings.WindowRestore, window.Restore));
        else if (window.CanMinimize)
            menu.Items.Add(MenuItem(Strings.WindowMinimize, window.Minimize));
        menu.Items.Add(MenuItem(Strings.WindowMaximize, window.Maximize));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem(Strings.WindowClose, window.Close));
        menu.IsOpen = true;
    }

    private void OnClockMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && !_flyoutWasOpen) Input.OpenNotificationCenter();
    }

    // ---- Network icon ----

    private void OnNetworkMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && !_flyoutWasOpen) Input.OpenQuickSettings();
        else if (e.ChangedButton == MouseButton.Right) Launch("ms-settings:network-status");
    }

    private void OnHoverEnter(object sender, MouseEventArgs e)
    {
        if (sender is System.Windows.Controls.Border border) border.Background = HoverBrush;
    }

    private void OnHoverLeave(object sender, MouseEventArgs e)
    {
        if (sender is System.Windows.Controls.Border border) border.Background = Brushes.Transparent;
    }

    /// <summary>
    /// Windows' pinned icons (volume, battery...) in their order, minus Windows' network icon in case
    /// a Windows build still sends one: NewDesk shows its own, and two would be confusing.
    /// </summary>
    private static System.ComponentModel.ICollectionView SystemIconsWithoutNetwork(NotificationArea tray)
    {
        var network = Guid.Parse(NotificationArea.NETWORK_GUID);
        var view = new ListCollectionView(tray.TrayIcons)
        {
            Filter = o => o is NotifyIcon { IsPinned: true, IsHidden: false } icon && icon.GUID != network,
        };
        view.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(NotifyIcon.PinOrder), System.ComponentModel.ListSortDirection.Ascending));
        view.IsLiveFiltering = true;
        view.LiveFilteringProperties.Add(nameof(NotifyIcon.IsHidden));
        view.LiveFilteringProperties.Add(nameof(NotifyIcon.IsPinned));
        view.IsLiveSorting = true;
        view.LiveSortingProperties.Add(nameof(NotifyIcon.PinOrder));
        return view;
    }

    // ---- Tray icons: forward mouse input to the app that owns the icon ----

    private static NotifyIcon? IconOf(object sender) => (sender as FrameworkElement)?.DataContext as NotifyIcon;

    private void OnTrayMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IconOf(sender) is not { } icon) return;
        if (SystemIconConverter.IsSystemIcon(icon)) { e.Handled = true; return; }
        icon.Placement = PlacementOf((FrameworkElement)sender);
        icon.IconMouseDown(e.ChangedButton, Input.CursorPositionParam(), Input.DoubleClickTime);
        e.Handled = true;
    }

    private void OnTrayMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (IconOf(sender) is not { } icon) return;
        // Diagnostic for icons that ignore clicks: who owns the icon and how it wants to be talked to.
        // Windows' own icons (volume, battery...) ignore clicks forwarded from another taskbar on
        // recent Windows 11 builds, so NewDesk opens the matching Windows panels itself.
        if (SystemIconConverter.IsSystemIcon(icon))
        {
            if (e.ChangedButton == MouseButton.Left && !_flyoutWasOpen) Input.OpenQuickSettings();
            else if (e.ChangedButton == MouseButton.Right) Launch(SystemIconConverter.SettingsPage(icon));
            e.Handled = true;
            return;
        }
        Log.Write($"Tray click {e.ChangedButton} on \"{icon.Title}\" path={icon.Path} hwnd=0x{icon.HWnd:X} uid={icon.UID} guid={icon.GUID} version={icon.Version} callback=0x{icon.CallbackMessage:X}");
        icon.Placement = PlacementOf((FrameworkElement)sender);
        icon.IconMouseUp(e.ChangedButton, Input.CursorPositionParam(), Input.DoubleClickTime);
        e.Handled = true;
    }

    private void OnTrayMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is System.Windows.Controls.Border border) border.Background = HoverBrush;
        if (IconOf(sender) is { } icon)
        {
            icon.Placement = PlacementOf((FrameworkElement)sender);
            icon.IconMouseEnter(Input.CursorPositionParam());
        }
    }

    private void OnTrayMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is System.Windows.Controls.Border border) border.Background = Brushes.Transparent;
        IconOf(sender)?.IconMouseLeave(Input.CursorPositionParam());
    }

    private void OnTrayMouseMove(object sender, MouseEventArgs e) =>
        IconOf(sender)?.IconMouseMove(Input.CursorPositionParam());

    /// <summary>The icon's rectangle on screen, in physical pixels, so apps can place their menus next to it.</summary>
    private static ManagedShell.Interop.NativeMethods.Rect PlacementOf(FrameworkElement element)
    {
        var topLeft = element.PointToScreen(new Point(0, 0));
        var bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
        return new ManagedShell.Interop.NativeMethods.Rect
        {
            Left = (int)Math.Min(topLeft.X, bottomRight.X),
            Top = (int)Math.Min(topLeft.Y, bottomRight.Y),
            Right = (int)Math.Max(topLeft.X, bottomRight.X),
            Bottom = (int)Math.Max(topLeft.Y, bottomRight.Y),
        };
    }
}
