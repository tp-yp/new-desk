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
    private readonly DispatcherTimer _languageTimer;
    private readonly DispatcherTimer _hoverTimer;
    private readonly TaskGrouper? _grouper;

    // Snapshot taken when a mouse button goes down on the bar, before anything changes focus.
    private nint _foregroundAtPress;
    private bool _flyoutWasOpen;

    public Brush TextBrush { get; }
    public Brush HoverBrush { get; }
    public Brush ActiveBrush { get; }
    public Brush FlashingBrush { get; }
    public Brush AccentBrush { get; }
    public Brush ChipBrush { get; }
    /// <summary>Resting background of the quick settings and clock buttons (pills in Material).</summary>
    public Brush PillBrush { get; }
    /// <summary>The Start glyph's fill: the accent, a little lighter at the top.</summary>
    public Brush StartBrush { get; }
    public ShellTheme Look { get; }

    public TaskbarWindow(ShellManager shell, NetworkStatus network, SystemStatus status, AppBarScreen screen, string? hotkey)
        : base(shell.AppBarManager, shell.ExplorerHelper, shell.FullScreenHelper, screen, AppBarEdge.Bottom, AppBarMode.None, BarHeight)
    {
        RequiresScreenEdge = true;

        var theme = Look = Theme.Current;
        TextBrush = theme.Text;
        HoverBrush = theme.Hover;
        ActiveBrush = theme.Active;
        FlashingBrush = theme.Flashing;
        AccentBrush = theme.Accent;
        ChipBrush = theme.Chip;
        PillBrush = theme.IsMaterial ? theme.Chip : Brushes.Transparent;
        StartBrush = StartGradient(theme);

        InitializeComponent();

        Background = theme.BarBackground;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        ApplyStyle(theme);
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

        LanguageButton.ToolTip = Strings.LanguageHint;
        _languageTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _languageTimer.Tick += (_, _) => UpdateLanguage();
        UpdateLanguage();
        _languageTimer.Start();

        _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            if (_hovered is { } button && button.IsMouseOver && !_dragging) ShowPreview(button);
        };
    }

    /// <summary>The parts of the bar that differ between the Windows 11 and Material looks.</summary>
    private void ApplyStyle(ShellTheme theme)
    {
        if (!theme.IsMaterial) return;
        StartGlyphWindows.Visibility = Visibility.Collapsed;
        StartGlyphMaterial.Visibility = Visibility.Visible;
        for (var i = 0; i < 9; i++)
            DrawerDots.Children.Add(new System.Windows.Shapes.Ellipse { Width = 3.6, Height = 3.6, Fill = theme.Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        StartButton.Width = 48;
        // Like Android's desktop taskbar: the date and time on one line, in a pill.
        Clock.Orientation = Orientation.Horizontal;
        Clock.Children.Remove(ClockDate);
        Clock.Children.Insert(0, ClockDate);
        ClockDate.Margin = new Thickness(0, 0, 10, 0);
        ClockDate.Foreground = theme.SubtleText;
        ClockTime.FontSize = 13;
        ClockTime.FontWeight = FontWeights.SemiBold;
        UnreadDot.Margin = new Thickness(0, 4, -8, 0);
    }

    private static Brush StartGradient(ShellTheme theme)
    {
        var c = theme.AccentColor;
        Color Lighter(double t) => Color.FromRgb((byte)(c.R + (255 - c.R) * t), (byte)(c.G + (255 - c.G) * t), (byte)(c.B + (255 - c.B) * t));
        var brush = new LinearGradientBrush(Lighter(0.35), c, new Point(0, 0), new Point(1, 1));
        brush.Freeze();
        return brush;
    }

    protected override void CustomClosing()
    {
        NotificationCenter.Changed -= UpdateUnread;
        UiSettings.Changed -= UpdateBatteryMode;
        _network.PropertyChanged -= OnStatusChanged;
        _status.PropertyChanged -= OnStatusChanged;
        _clockTimer.Stop();
        _languageTimer.Stop();
        _hoverTimer.Stop();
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
        ClockDate.Text = now.ToString(Look.IsMaterial ? "ddd, d MMM" : "d", CultureInfo.CurrentCulture);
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
        StartMenu.Items.Add(MenuItem(Strings.NewDeskSettings, () => App.OpenSettings()));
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
            // Several windows of one program: their previews open at once, and the user picks one.
            ShowPreview((FrameworkElement)sender);
            return;
        }
        App.Previews.HidePreview();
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

    // ---- Window previews: hovering a running program's button shows its windows ----

    private FrameworkElement? _hovered;

    private void OnTaskMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TaskGroup group } button) return;
        _hovered = button;
        App.Previews.CancelHide();
        if (_dragging || !group.IsRunning)
        {
            App.Previews.ScheduleHide();
            return;
        }
        // Moving from one button to the next while previews are open switches them at once, as on Windows.
        if (App.Previews.IsVisible) ShowPreview(button);
        else _hoverTimer.Start();
    }

    private void OnTaskMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender == _hovered) _hovered = null;
        _hoverTimer.Stop();
        App.Previews.ScheduleHide();
    }

    private void ShowPreview(FrameworkElement button)
    {
        if (button.DataContext is TaskGroup { IsRunning: true } group)
            App.Previews.ShowFor(group, Handle, button, Flyouts.Foreground());
    }

    // ---- Dragging buttons to another place on the bar ----

    private TaskGroup? _dragGroup;
    private Point _dragStart;
    private bool _dragging;

    private static TaskGroup? GroupUnder(object source)
    {
        for (var d = source as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is FrameworkElement { DataContext: TaskGroup group }) return group;
        return null;
    }

    private void OnTaskListPressed(object sender, MouseButtonEventArgs e)
    {
        _dragGroup = GroupUnder(e.OriginalSource);
        _dragStart = e.GetPosition(TaskList);
        _dragging = false;
    }

    private void OnTaskListMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragGroup is null || _grouper is null) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndDrag();
            return;
        }
        var at = e.GetPosition(TaskList);
        if (!_dragging)
        {
            // A touchpad press wobbles a little; only a real move starts a drag.
            if (Math.Abs(at.X - _dragStart.X) < Math.Max(8, SystemParameters.MinimumHorizontalDragDistance * 2)) return;
            _dragging = true;
            _hoverTimer.Stop();
            App.Previews.HidePreview();
            Mouse.Capture(TaskList, CaptureMode.SubTree);
        }

        // The button follows the pointer: it takes the place of the button under it.
        var groups = _grouper.Groups;
        var from = groups.IndexOf(_dragGroup);
        if (from < 0) return;
        for (var i = 0; i < groups.Count; i++)
        {
            if (TaskList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement item) continue;
            var left = item.TranslatePoint(new Point(0, 0), TaskList).X;
            var right = item.TranslatePoint(new Point(item.ActualWidth, 0), TaskList).X;
            if (at.X < Math.Min(left, right) || at.X >= Math.Max(left, right)) continue;
            var to = NewDesk.Core.TaskOrder.DropIndex(from, i, groups.Count(g => g.Pin is not null), groups.Count);
            if (to != from) groups.Move(from, to);
            break;
        }
        MarkDragged();
    }

    /// <summary>The button being dragged is drawn faded, like Windows does.</summary>
    private void MarkDragged()
    {
        if (_grouper is null) return;
        foreach (var g in _grouper.Groups)
            if (TaskList.ItemContainerGenerator.ContainerFromItem(g) is UIElement item)
                item.Opacity = _dragging && g == _dragGroup ? 0.6 : 1;
    }

    private void OnTaskListReleased(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging)
        {
            _dragGroup = null;
            return;
        }
        // The drop must not also count as a click on the button.
        e.Handled = true;
        EndDrag();
    }

    private void OnTaskListLostCapture(object sender, MouseEventArgs e)
    {
        if (_dragging) EndDrag();
    }

    private void EndDrag()
    {
        var wasDragging = _dragging;
        _dragging = false;
        _dragGroup = null;
        if (Mouse.Captured == TaskList) Mouse.Capture(null);
        MarkDragged();
        // Pinned programs keep their new order (saved in NewDesk's pin file); others only until they close.
        if (wasDragging) _grouper?.SaveOrder();
    }

    private void OnTaskMouseUp(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TaskGroup group) return;

        if (e.ChangedButton == MouseButton.Right)
        {
            App.Previews.HidePreview();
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

    // ---- Keyboard language ----

    private string? _languageShown;
    private int _languageCountCheck;
    private int _languageCount;

    /// <summary>Follows the language of the window being typed in, like Windows' indicator.</summary>
    private void UpdateLanguage()
    {
        // How many languages are installed changes rarely; check every few seconds.
        if (_languageCountCheck-- <= 0)
        {
            _languageCountCheck = 12;
            _languageCount = KeyboardLanguage.Installed().Count;
            LanguageButton.Visibility = _languageCount > 1 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (_languageCount < 2) return;
        var current = KeyboardLanguage.Current();
        if (current is null || current.Short == _languageShown) return;
        _languageShown = current.Short;
        LanguageText.Text = current.Short;
        LanguageButton.ToolTip = current.Name + Environment.NewLine + Strings.LanguageHint;
    }

    /// <summary>Left click: the installed languages, to pick one for the window in front. Right click: language settings.</summary>
    private void OnLanguageMouseUp(object sender, MouseButtonEventArgs e)
    {
        var target = _foregroundAtPress;
        if (e.ChangedButton == MouseButton.Right)
        {
            var settings = new ContextMenu { PlacementTarget = LanguageButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            settings.Items.Add(MenuItem(Strings.LanguageSettings, () => Launch("ms-settings:regionlanguage")));
            settings.IsOpen = true;
            e.Handled = true;
            return;
        }
        if (e.ChangedButton != MouseButton.Left || _flyoutWasOpen) return;
        var current = KeyboardLanguage.Current();
        var menu = new ContextMenu { PlacementTarget = LanguageButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        foreach (var language in KeyboardLanguage.Installed())
        {
            var item = MenuItem($"{language.Short}   {language.Name}", () =>
            {
                KeyboardLanguage.Switch(target, language.Layout);
                // Give the language back to the window the user was typing in.
                if (target != 0) Popups.BringToFront(target);
            });
            item.IsCheckable = false;
            item.IsChecked = current?.Layout == language.Layout;
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem(Strings.LanguageSettings, () => Launch("ms-settings:regionlanguage")));
        menu.IsOpen = true;
    }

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
        if (sender is not System.Windows.Controls.Border border) return;
        // Material pills light up in the soft accent; everything else gets the usual soft highlight.
        border.Background = Look.IsMaterial && (border == QuickSettingsButton || border == ClockButton) ? Look.AccentSoft : HoverBrush;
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
