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
    private readonly TaskGrouper? _grouper;

    // Snapshot taken when a mouse button goes down on the bar, before anything changes focus.
    private nint _foregroundAtPress;
    private bool _flyoutWasOpen;

    public Brush TextBrush { get; }
    public Brush HoverBrush { get; }
    public Brush ActiveBrush { get; }
    public Brush FlashingBrush { get; } = Theme.Flashing;

    public TaskbarWindow(ShellManager shell, NetworkStatus network, SystemStatus status, AppBarScreen screen, string? hotkey)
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

        if (shell.Tasks is { } tasks
            && tasks.CreateGroupedWindowsCollection() is CollectionView { SourceCollection: System.Collections.ObjectModel.ObservableCollection<ApplicationWindow> windows })
        {
            _grouper = new TaskGrouper(windows);
            TaskList.ItemsSource = _grouper.Groups;
        }
        if (shell.NotificationArea is { IsFailed: false } tray)
        {
            AppTrayList.ItemsSource = TrayIcons.BarIcons(tray);
            IndicatorList.ItemsSource = TrayIcons.IndicatorIcons(tray);
        }
        NetworkIcon.DataContext = network;
        VolumeIcon.DataContext = status;
        BatteryGroup.DataContext = status;
        UiSettings.Changed += UpdateBatteryMode;
        UpdateBatteryMode();
        _network = network;
        _status = status;
        network.PropertyChanged += OnStatusChanged;
        status.PropertyChanged += OnStatusChanged;
        UpdateQuickSettingsTooltip();
        OverflowButton.ToolTip = Strings.TrayMore;
        BuildQuickSettingsMenu();
        NotificationCenter.Changed += UpdateUnread;

        BuildStartMenu(hotkey);

        PreviewMouseDown += OnBarPreviewMouseDown;

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => UpdateClock();
        UpdateClock();
        _clockTimer.Start();
    }

    protected override void CustomClosing()
    {
        NotificationCenter.Changed -= UpdateUnread;
        UiSettings.Changed -= UpdateBatteryMode;
        _network.PropertyChanged -= OnStatusChanged;
        _status.PropertyChanged -= OnStatusChanged;
        _clockTimer.Stop();
        _grouper?.Dispose();
    }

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

    // ---- Start button: left click opens NewDesk's Start menu, right click the safety menu ----

    /// <summary>
    /// Any press on the bar closes an open Windows pop-up, like clicking Windows' own taskbar does.
    /// If the press was on the button that opens pop-ups, that same click only closes it (a toggle).
    /// </summary>
    private void OnBarPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _foregroundAtPress = Flyouts.Foreground();
        _flyoutWasOpen = Flyouts.IsShellFlyout(_foregroundAtPress);
        if (_flyoutWasOpen) Flyouts.CloseOpen();
        // A press anywhere on the bar, empty space included, closes NewDesk's open panel. If it was on
        // the panel's own button, the click that follows does not open it again (the button toggles).
        _panelAtPress = App.Panels.OpenKind;
        if (_panelAtPress != PanelKind.None) App.Panels.CloseAll();
        // A click anywhere else on the bar closes NewDesk's Start menu, as on Windows.
        if (!StartButton.IsAncestorOf((DependencyObject)e.OriginalSource) && App.IsStartMenuOpen) App.HideStartMenu();
    }

    private PanelKind _panelAtPress;

    /// <summary>Opens a panel from its bar button, unless this same click just closed it.</summary>
    private void TogglePanel(PanelKind kind, FrameworkElement anchor)
    {
        if (_flyoutWasOpen || _panelAtPress == kind) return;
        App.Panels.Open(kind, Handle, anchor);
    }

    private static App App => (App)Application.Current;

    private void OnStartClick(object sender, RoutedEventArgs e)
    {
        if (!_flyoutWasOpen) App.ToggleStartMenu(Handle);
    }

    private void BuildStartMenu(string? hotkey)
    {
        StartMenu.Items.Add(MenuItem(Strings.MenuWindowsStart, Input.TapWindowsKey));
        StartMenu.Items.Add(new Separator());
        var desktop = new MenuItem { Header = Strings.MenuNewDeskDesktop, IsCheckable = true };
        desktop.Click += (_, _) => App.SetDesktopEnabled(desktop.IsChecked);
        StartMenu.Opened += (_, _) => desktop.IsChecked = App.IsDesktopEnabled;
        StartMenu.Items.Add(desktop);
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
        if ((sender as FrameworkElement)?.DataContext is not TaskGroup group) return;
        if (group.Count == 0)
        {
            // A pinned program that isn't running: start it.
            if (group.Pin is { } pin) WindowsPins.Launch(pin);
            return;
        }

        if (group.IsMultiple)
        {
            // Several windows of one program: let the user pick one (thumbnails come later).
            ShowWindowList((FrameworkElement)sender, group);
            return;
        }
        Toggle(group.First);
    }

    /// <summary>Like Windows: the window in front gets minimized, any other comes to the front.</summary>
    private void Toggle(ApplicationWindow window)
    {
        if (_foregroundAtPress == window.Handle && window.CanMinimize)
            window.Minimize();
        else
            window.BringToFront();
    }

    private void ShowWindowList(FrameworkElement anchor, TaskGroup group)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        foreach (var window in group.Windows.ToList())
        {
            var item = MenuItem(window.Title, () => Toggle(window));
            item.Icon = new Image { Source = window.Icon, Width = 16, Height = 16 };
            if (_foregroundAtPress == window.Handle) item.FontWeight = FontWeights.SemiBold;
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void OnTaskMouseUp(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TaskGroup group) return;

        if (e.ChangedButton == MouseButton.Right)
        {
            ShowWindowMenu((FrameworkElement)sender, group);
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.Middle)
        {
            // Middle click opens a new instance of the same program, as on Windows.
            OpenNew(group);
        }
    }

    /// <summary>Right-click menu for a program's button.</summary>
    private void ShowWindowMenu(FrameworkElement anchor, TaskGroup group)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        AddJumpList(menu, group);

        if (group.Count == 0)
        {
            if (group.Pin is { } pin)
            {
                menu.Items.Add(MenuItem(pin.Name, () => WindowsPins.Launch(pin)));
                menu.Items.Add(MenuItem(Strings.Unpin, () => PinService.Unpin(pin)));
            }
            menu.IsOpen = true;
            return;
        }

        if (group.Pin is not null || group.First.WinFileName is { Length: > 0 })
            menu.Items.Add(MenuItem(Strings.WindowNew, () => OpenNew(group)));
        if (group.Pin is { } pinned)
            menu.Items.Add(MenuItem(Strings.Unpin, () => PinService.Unpin(pinned)));
        else if (CanPin(group.First))
            menu.Items.Add(MenuItem(Strings.Pin, () => PinService.Pin(WindowsPins.ForWindow(group.First.AppUserModelID, group.First.WinFileName, group.First.IsUWP))));
        menu.Items.Add(new Separator());

        if (!group.IsMultiple)
        {
            var window = group.First;
            if (window.IsMinimized)
                menu.Items.Add(MenuItem(Strings.WindowRestore, window.Restore));
            else if (window.CanMinimize)
                menu.Items.Add(MenuItem(Strings.WindowMinimize, window.Minimize));
            menu.Items.Add(MenuItem(Strings.WindowMaximize, window.Maximize));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem(Strings.WindowClose, window.Close));
        }
        else
        {
            var windows = group.Windows.ToList();
            menu.Items.Add(MenuItem(Strings.WindowCloseAll, () => windows.ForEach(w => w.Close())));
        }
        menu.IsOpen = true;
    }

    /// <summary>
    /// The program's jump list (pinned and recent items, its own lists such as "Recently closed", and
    /// its tasks), read from Windows' files. If anything goes wrong the menu simply shows without it.
    /// </summary>
    private static void AddJumpList(ContextMenu menu, TaskGroup group)
    {
        var program = group.Count > 0 ? group.First.WinFileName : group.Pin?.TargetPath;
        var appId = (group.Count > 0 ? TaskGrouper.AppIdOf(group.First) : null) ?? group.Pin?.AppUserModelId;
        var sections = JumpLists.Read(appId, program);
        foreach (var section in sections)
        {
            menu.Items.Add(new MenuItem
            {
                Header = section.Kind switch
                {
                    JumpListSectionKind.Pinned => Strings.JumpPinned,
                    JumpListSectionKind.Recent => Strings.JumpRecent,
                    JumpListSectionKind.Frequent => Strings.JumpFrequent,
                    JumpListSectionKind.Tasks => Strings.JumpTasks,
                    _ => section.Name ?? "",
                },
                IsEnabled = false,
                FontWeight = FontWeights.SemiBold,
            });
            foreach (var entry in section.Items)
            {
                var item = MenuItem(entry.Link.Title ?? "", () => JumpLists.Open(entry, program));
                item.Icon = JumpIcon(entry);
                if ((entry.Link.Description ?? (entry.IsDocument ? entry.Link.FilePath : null)) is { } tip) item.ToolTip = tip;
                menu.Items.Add(item);
            }
        }
        if (sections.Count > 0) menu.Items.Add(new Separator());
    }

    private static Image? JumpIcon(JumpListItem entry)
    {
        var handle = JumpLists.SmallIcon(entry);
        if (handle == 0) return null;
        try
        {
            var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return new Image { Source = source, Width = 16, Height = 16 };
        }
        catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
        finally
        {
            JumpLists.DestroyIcon(handle);
        }
    }

    /// <summary>A new window: through the pin if there is one (it knows how to start Store apps), else the program.</summary>
    private static void OpenNew(TaskGroup group)
    {
        if (group.Pin is { } pin) WindowsPins.Launch(pin);
        else if (group.Count > 0 && group.First.WinFileName is { Length: > 0 } path && !group.First.IsUWP) Launch(path);
        else if (group.Count > 0 && !string.IsNullOrEmpty(group.First.AppUserModelID))
            WindowsPins.Launch(WindowsPins.ForWindow(group.First.AppUserModelID, null, isStoreApp: true));
    }

    /// <summary>A Store app needs its ID to be started again; a desktop program needs its file.</summary>
    private static bool CanPin(ApplicationWindow window) =>
        window.IsUWP ? !string.IsNullOrEmpty(window.AppUserModelID) : !string.IsNullOrEmpty(window.WinFileName);

    private void OnClockMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) TogglePanel(PanelKind.Calendar, ClockButton);
        else if (e.ChangedButton == MouseButton.Right) Launch("ms-settings:dateandtime");
    }

    private void UpdateUnread() => UnreadDot.Visibility = NotificationCenter.HasUnread ? Visibility.Visible : Visibility.Collapsed;

    // ---- Quick settings button and the hidden icons arrow ----

    private void OnQuickSettingsMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) TogglePanel(PanelKind.QuickSettings, QuickSettingsButton);
    }

    private readonly NetworkStatus _network;
    private readonly SystemStatus _status;

    private void OnStatusChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => UpdateQuickSettingsTooltip();

    /// <summary>Like Windows 11: one tooltip for the whole button, a line each for network, sound and battery.</summary>
    private void UpdateQuickSettingsTooltip()
    {
        var lines = new List<string> { _network.Tooltip };
        lines.Add(_status.VolumeTooltip);
        if (_status.HasBattery) lines.Add(_status.BatteryTooltip);
        QuickSettingsButton.ToolTip = string.Join(Environment.NewLine, lines);
    }

    private MenuItem? _percentItem;

    /// <summary>Battery icon, or percentage instead of it (the user's choice in the button's right-click menu).</summary>
    private void UpdateBatteryMode()
    {
        var percent = UiSettings.Current.BatteryPercent;
        BatteryIcon.Visibility = percent ? Visibility.Collapsed : Visibility.Visible;
        BatteryPercentView.Visibility = percent ? Visibility.Visible : Visibility.Collapsed;
        if (_percentItem is not null) _percentItem.IsChecked = percent;
    }

    private void BuildQuickSettingsMenu()
    {
        _percentItem = new MenuItem { Header = Strings.BatteryShowPercent, IsCheckable = true, IsChecked = UiSettings.Current.BatteryPercent };
        _percentItem.Click += (_, _) =>
        {
            UiSettings.Current.BatteryPercent = _percentItem.IsChecked;
            UiSettings.Save();
        };
        QuickSettingsMenu.Items.Add(_percentItem);
        QuickSettingsMenu.Items.Add(new Separator());
        QuickSettingsMenu.Items.Add(MenuItem(Strings.QsNetworkSettings, () => Launch("ms-settings:network-status")));
        QuickSettingsMenu.Items.Add(MenuItem(Strings.QsSoundSettings, () => Launch("ms-settings:sound")));
        QuickSettingsMenu.Items.Add(MenuItem(Strings.QsBatterySettings, () => Launch("ms-settings:batterysaver")));
        QuickSettingsMenu.Items.Add(MenuItem(Strings.QsBluetoothSettings, () => Launch("ms-settings:bluetooth")));
    }

    private void OnOverflowMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) TogglePanel(PanelKind.TrayOverflow, OverflowButton);
        else if (e.ChangedButton == MouseButton.Right && !_flyoutWasOpen)
        {
            App.Panels.Open(PanelKind.TrayOverflow, Handle, OverflowButton);
            App.Panels.ShowTrayChoices();
        }
    }

    private void OnHoverEnter(object sender, MouseEventArgs e)
    {
        if (sender is System.Windows.Controls.Border border) border.Background = HoverBrush;
    }

    private void OnHoverLeave(object sender, MouseEventArgs e)
    {
        if (sender is System.Windows.Controls.Border border) border.Background = Brushes.Transparent;
    }

    // ---- Tray icons: forward mouse input to the app that owns the icon (shared with the pop-up) ----

    private void OnTrayMouseDown(object sender, MouseButtonEventArgs e) => TrayIcons.MouseDown(sender, e);

    private void OnTrayMouseUp(object sender, MouseButtonEventArgs e) => TrayIcons.MouseUp(sender, e);

    private void OnTrayMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is System.Windows.Controls.Border border) border.Background = HoverBrush;
        TrayIcons.MouseEnter(sender);
    }

    private void OnTrayMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is System.Windows.Controls.Border border) border.Background = Brushes.Transparent;
        TrayIcons.MouseLeave(sender);
    }

    private void OnTrayMouseMove(object sender, MouseEventArgs e) => TrayIcons.MouseMove(sender);
}
