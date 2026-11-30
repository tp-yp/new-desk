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
    /// <summary>The bar's colour without see-through, to cut the charging bolt out of the battery.</summary>
    public Brush KnockoutBrush { get; }
    public ShellTheme Look { get; }

    /// <summary>Sizes of the bar's buttons and icons for the height the user chose.</summary>
    public BarMetrics Metrics { get; private set; }

    public TaskbarWindow(ShellManager shell, NetworkStatus network, SystemStatus status, AppBarScreen screen, string? hotkey)
        : base(shell.AppBarManager, shell.ExplorerHelper, shell.FullScreenHelper, screen, AppBarEdge.Bottom, AppBarMode.None,
               NewDesk.Core.TaskbarLayout.ClampHeight(UiSettings.Current.TaskbarHeight))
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
        KnockoutBrush = theme.BarBackground is SolidColorBrush { Color: var bar }
            ? new SolidColorBrush(Color.FromRgb(bar.R, bar.G, bar.B))
            : theme.BarBackground;
        _height = NewDesk.Core.TaskbarLayout.ClampHeight(UiSettings.Current.TaskbarHeight);
        Metrics = BarMetrics.For(theme, _height);

        InitializeComponent();

        // See-through bar: a layered window with Windows' blur behind it (switched on once it has a handle).
        if (theme.Transparent) AllowsTransparency = true;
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
        _network = network;
        _status = status;
        _hasBattery = status.HasBattery;
        _hasSound = status.HasSound;
        UiSettings.Changed += OnSettingsChanged;
        UpdateBatteryMode();
        network.PropertyChanged += OnStatusChanged;
        status.PropertyChanged += OnStatusChanged;
        OverflowButton.ToolTip = Strings.TrayMore;
        NotificationCenter.Changed += UpdateUnread;

        BuildStartMenu(hotkey);

        PreviewMouseDown += OnBarPreviewMouseDown;

        LanguageButton.ToolTip = Strings.LanguageHint;
        _languageCount = KeyboardLanguage.Installed().Count;
        ArrangeItems();
        UpdateQuickSettingsTooltips();

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => UpdateClock();
        UpdateClock();
        _clockTimer.Start();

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
        // The "all apps" button is a filled circle, the same size as the circles behind the app icons.
        StartButton.Background = theme.Chip;
        // Like Android's desktop taskbar: the date and time on one line, in a pill.
        ClockDate.Foreground = theme.SubtleText;
        ClockTime.FontSize = 13;
        ClockTime.FontWeight = FontWeights.SemiBold;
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
        UiSettings.Changed -= OnSettingsChanged;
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
        if (Look.Transparent && !Popups.BlurBehind(Handle, true))
            Log.Write("Taskbar: Windows did not accept the blur; the bar stays see-through without it.");
        KeepWorkArea();
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        var culture = CultureInfo.CurrentCulture;
        var settings = UiSettings.Current;
        ClockTime.Text = now.ToString("t", culture);
        ClockDate.Text = NewDesk.Core.BarDate.Format(now, settings.TaskbarDate,
            settings.HebrewCalendar && NewDesk.Core.MonthGrid.HebrewAvailable, culture, longStyle: Look.IsMaterial);
        if (now.Date != _tooltipDay)
        {
            _tooltipDay = now.Date;
            var tip = now.ToString("D", culture);
            if (NewDesk.Core.HebrewDate.Format(now) is { } hebrew) tip += Environment.NewLine + hebrew;
            foreach (var clock in _clockButtons) clock.ToolTip = tip;
        }
    }

    private DateTime _tooltipDay;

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
        // Only when the list itself loses the mouse. When the drag starts, the list takes the mouse
        // from the pressed button, and the button's "lost" event bubbles up here too: ending the drag
        // on that one is what made dragging buttons do nothing.
        if (_dragging && ReferenceEquals(e.OriginalSource, TaskList)) EndDrag();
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
                // A pinned file or folder: like a shortcut on the desktop, it can show where it lives.
                if (WindowsPins.IsFileOrFolder(pin))
                    menu.Items.Add(MenuItem(Strings.OpenFileLocation, () => Popups.ShowInFolder(pin.LaunchPath)));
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
            var count = KeyboardLanguage.Installed().Count;
            var wasShown = _languageCount > 1;
            _languageCount = count;
            // The button appears or goes when a second language is added or removed.
            if (wasShown != count > 1) ArrangeItems();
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

    // ---- Network, volume, battery (and the clock): buttons made from the user's layout ----

    private readonly NetworkStatus _network;
    private readonly SystemStatus _status;
    private bool _hasBattery;
    private bool _hasSound;
    private int _height;

    /// <summary>Every button made for network/volume/battery, and for time/date, with the items it shows.</summary>
    private readonly List<(Border Button, NewDesk.Core.BarItem[] Items)> _quickButtons = [];
    private readonly List<Border> _clockButtons = [];
    private readonly List<MenuItem> _percentItems = [];

    private void OnStatusChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // A battery or a sound device that comes or goes changes which buttons the bar has.
        if (_status.HasBattery != _hasBattery || _status.HasSound != _hasSound)
        {
            _hasBattery = _status.HasBattery;
            _hasSound = _status.HasSound;
            ArrangeItems();
        }
        UpdateQuickSettingsTooltips();
    }

    /// <summary>Like Windows 11: one tooltip for the button, a line each for network, sound and battery.</summary>
    private void UpdateQuickSettingsTooltips()
    {
        foreach (var (button, items) in _quickButtons)
        {
            var lines = new List<string>();
            foreach (var item in items)
                switch (item)
                {
                    case NewDesk.Core.BarItem.Network: lines.Add(_network.Tooltip); break;
                    case NewDesk.Core.BarItem.Volume: lines.Add(_status.VolumeTooltip); break;
                    case NewDesk.Core.BarItem.Battery: lines.Add(_status.BatteryTooltip); break;
                }
            button.ToolTip = string.Join(Environment.NewLine, lines);
        }
    }

    private void OnSettingsChanged()
    {
        UpdateBatteryMode();
        var height = NewDesk.Core.TaskbarLayout.ClampHeight(UiSettings.Current.TaskbarHeight);
        if (height != _height) ApplyHeight(height);
        else ArrangeItems();
        _tooltipDay = default;
        UpdateClock();
    }

    /// <summary>Battery icon, or percentage instead of it (a choice in settings and in the button's right-click menu).</summary>
    private void UpdateBatteryMode()
    {
        var percent = UiSettings.Current.BatteryPercent;
        BatteryIcon.Visibility = percent ? Visibility.Collapsed : Visibility.Visible;
        BatteryPercentView.Visibility = percent ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in _percentItems) item.IsChecked = percent;
    }

    private ContextMenu QuickSettingsMenu()
    {
        var menu = new ContextMenu();
        var percent = new MenuItem { Header = Strings.BatteryShowPercent, IsCheckable = true, IsChecked = UiSettings.Current.BatteryPercent };
        percent.Click += (_, _) =>
        {
            UiSettings.Current.BatteryPercent = percent.IsChecked;
            UiSettings.Save();
        };
        _percentItems.Add(percent);
        if (_status.HasBattery)
        {
            menu.Items.Add(percent);
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(MenuItem(Strings.QsNetworkSettings, () => Launch("ms-settings:network-status")));
        menu.Items.Add(MenuItem(Strings.QsSoundSettings, () => Launch("ms-settings:sound")));
        menu.Items.Add(MenuItem(Strings.QsBatterySettings, () => Launch("ms-settings:batterysaver")));
        menu.Items.Add(MenuItem(Strings.QsBluetoothSettings, () => Launch("ms-settings:bluetooth")));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem(Strings.TaskbarSettings, () => App.OpenSettings()));
        return menu;
    }

    /// <summary>Whether an item has anything to show on this computer right now.</summary>
    private bool IsAvailable(NewDesk.Core.BarItem item) => item switch
    {
        NewDesk.Core.BarItem.Battery => _status.HasBattery,
        NewDesk.Core.BarItem.Volume => _status.HasSound,
        NewDesk.Core.BarItem.Language => _languageCount > 1,
        _ => true,
    };

    private FrameworkElement Part(NewDesk.Core.BarItem item) => item switch
    {
        NewDesk.Core.BarItem.Start => StartButton,
        NewDesk.Core.BarItem.Apps => TaskList,
        NewDesk.Core.BarItem.TrayArrow => OverflowButton,
        NewDesk.Core.BarItem.TrayIcons => TrayIconsPart,
        NewDesk.Core.BarItem.Language => LanguageButton,
        NewDesk.Core.BarItem.Network => NetworkIcon,
        NewDesk.Core.BarItem.Volume => VolumeIcon,
        NewDesk.Core.BarItem.Battery => BatteryGroup,
        NewDesk.Core.BarItem.Time => ClockTime,
        _ => ClockDate,
    };

    private static void Detach(FrameworkElement element)
    {
        switch (element.Parent)
        {
            case Panel panel: panel.Children.Remove(element); break;
            case Decorator decorator: decorator.Child = null; break;
        }
    }

    /// <summary>
    /// Puts every item where the user wants it (settings: show or hide each one, its order, middle or
    /// corner), and the program buttons in the middle or at the start of the bar. Network, volume and
    /// battery next to each other share one button, like Windows 11; so do the time and the date.
    /// </summary>
    private void ArrangeItems()
    {
        var settings = UiSettings.Current;
        var layout = settings.Layout;

        foreach (var item in Enum.GetValues<NewDesk.Core.BarItem>()) Detach(Part(item));
        Detach(UnreadDot);
        MainZone.Children.Clear();
        CornerZone.Children.Clear();
        _quickButtons.Clear();
        _clockButtons.Clear();
        _percentItems.Clear();

        foreach (var (zone, panel) in new[] { (NewDesk.Core.BarZone.Main, MainZone), (NewDesk.Core.BarZone.Corner, CornerZone) })
        {
            foreach (var segment in NewDesk.Core.TaskbarLayout.Segments(layout, zone, IsAvailable))
            {
                if (segment.IsQuickSettings) panel.Children.Add(QuickSettingsButton(segment.Items));
                else if (segment.IsClock) panel.Children.Add(ClockButton(segment.Items));
                else
                {
                    var part = Part(segment.Items[0]);
                    part.Margin = segment.Items[0] == NewDesk.Core.BarItem.Language ? new Thickness(4, 0, 0, 0) : part.Margin;
                    panel.Children.Add(part);
                }
            }
        }

        // Middle (Windows 11) or start of the bar (right, in Hebrew), with the corner at the end.
        Root.ColumnDefinitions.Clear();
        var centred = settings.AppsAlignment == NewDesk.Core.AppsAlignment.Center;
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = centred ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = centred ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = centred ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        Grid.SetColumn(MainZone, centred ? 1 : 0);
        MainZone.Margin = centred ? new Thickness(0) : new Thickness(6, 0, 0, 0);
        Grid.SetColumn(CornerZone, 2);
        CornerZone.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumnSpan(DropLayer, 3);

        UpdateQuickSettingsTooltips();
        UpdateUnread();
        _tooltipDay = default;
    }

    private Border BarPill()
    {
        var button = new Border
        {
            Margin = new Thickness(4, 0, 0, 0),
            Height = Metrics.PillHeight,
            Padding = Look.PillPadding,
            Background = PillBrush,
            // Material: a true pill (fully round ends), whatever the bar's height.
            CornerRadius = Look.IsMaterial ? new CornerRadius(Metrics.PillHeight / 2) : Look.BarButtonRadius,
        };
        button.MouseEnter += OnHoverEnter;
        button.MouseLeave += OnHoverLeave;
        _pills.Add(button);
        return button;
    }

    private readonly HashSet<Border> _pills = [];

    private Border QuickSettingsButton(NewDesk.Core.BarItem[] items)
    {
        var button = BarPill();
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var item in items)
        {
            var part = Part(item);
            part.Margin = row.Children.Count == 0 ? new Thickness(0) : new Thickness(Look.IsMaterial ? 8 : 10, 0, 0, 0);
            row.Children.Add(part);
        }
        button.Child = row;
        button.ContextMenu = QuickSettingsMenu();
        button.MouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left) TogglePanel(PanelKind.QuickSettings, button);
        };
        _quickButtons.Add((button, items));
        return button;
    }

    private Border ClockButton(NewDesk.Core.BarItem[] items)
    {
        var button = BarPill();
        // Windows 11: the time above the date. Material, or a bar too low for two lines: one line.
        var twoLines = !Look.IsMaterial && Metrics.ButtonHeight >= 36;
        var lines = new StackPanel
        {
            Orientation = twoLines ? Orientation.Vertical : Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var item in items)
        {
            var text = Part(item);
            text.HorizontalAlignment = twoLines ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            text.Margin = !twoLines && lines.Children.Count > 0 ? new Thickness(Look.IsMaterial ? 10 : 8, 0, 0, 0) : new Thickness(0);
            lines.Children.Add(text);
        }
        var grid = new Grid();
        grid.Children.Add(lines);
        if (_clockButtons.Count == 0)
        {
            UnreadDot.Margin = Look.IsMaterial ? new Thickness(0, 4, -8, 0) : new Thickness(0, 6, -4, 0);
            grid.Children.Add(UnreadDot);
        }
        button.Child = grid;
        button.MouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left) TogglePanel(PanelKind.Calendar, button);
            else if (e.ChangedButton == MouseButton.Right) Launch("ms-settings:dateandtime");
        };
        _clockButtons.Add(button);
        return button;
    }

    // ---- Height ----

    /// <summary>The user picked another height: the bar, its buttons and the screen's work area follow.</summary>
    private void ApplyHeight(int height)
    {
        _height = height;
        Metrics = BarMetrics.For(Look, height);
        OnPropertyChanged(nameof(Metrics));
        DesiredHeight = height;
        UpdatePosition();
        ArrangeItems();
        KeepWorkArea();
    }

    /// <summary>Only the running shell moves the work area (not the self-check or the screenshots).</summary>
    internal static bool ManagesWorkArea;

    private int _workAreaFixes;
    private DateTime _workAreaWindow;

    /// <summary>
    /// Explorer's hidden taskbar keeps its strip at the bottom of the screen. When NewDesk's bar is lower
    /// or higher than that strip, the work area (where maximized windows end) is moved to the bar's edge,
    /// so nothing is hidden behind the bar and no gap is left. Windows does not save this; NewDesk puts
    /// the original back when it exits (and the watchdog does after a crash).
    /// </summary>
    private void KeepWorkArea()
    {
        if (!ManagesWorkArea || Handle == 0 || AllowClose) return;
        var bounds = Screen.Bounds;
        var current = WorkArea.Of(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        if (current is not { } now) return;
        var original = WorkArea.SavedFor(now) ?? now;
        var barPixels = (int)Math.Round(DesiredHeight * DpiScale);
        var wanted = original with { Bottom = bounds.Bottom - barPixels };
        // Only the bottom edge, and only when Explorer's strip is really at the bottom.
        if (original.Bottom < bounds.Bottom - 4 * barPixels || original.Bottom > bounds.Bottom) return;
        if (now == wanted) return;
        if (WorkArea.SavedFor(now) is null && bounds.Bottom - original.Bottom == barPixels) return;
        WorkArea.Set(original, wanted);
    }

    protected override nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_SETTINGCHANGE = 0x1A, SPI_SETWORKAREA = 0x2F;
        if (msg == WM_SETTINGCHANGE && wParam == SPI_SETWORKAREA)
        {
            // Explorer may set its own work area again; follow up, but never fight it in a loop.
            var now = DateTime.UtcNow;
            if (now - _workAreaWindow > TimeSpan.FromSeconds(30))
            {
                _workAreaWindow = now;
                _workAreaFixes = 0;
            }
            if (_workAreaFixes++ < 5) Dispatcher.BeginInvoke(KeepWorkArea, DispatcherPriority.Background);
            else if (_workAreaFixes == 6) Log.Write("Work area: Windows keeps changing it back; leaving it for now.");
        }
        return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
    }

    // ---- Pinning files and folders: drag them from the desktop or a folder onto the bar ----

    private static string[]? DroppedPaths(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths ? paths : null;

    /// <summary>Where among the pinned buttons a drop at this point lands, and the x of that gap on the bar.</summary>
    private (int Index, double X) PinDropPlace(DragEventArgs e)
    {
        var pinned = _grouper?.Groups.Where(g => g.Pin is not null).ToList() ?? [];
        var at = e.GetPosition(TaskList).X;
        var inside = at >= 0 && at <= TaskList.ActualWidth;
        double EdgeOf(TaskGroup group, bool end)
        {
            if (TaskList.ItemContainerGenerator.ContainerFromItem(group) is not FrameworkElement item) return 0;
            return item.TranslatePoint(new Point(end ? item.ActualWidth : 0, 0), TaskList).X;
        }
        var index = pinned.Count;
        if (inside)
            for (var i = 0; i < pinned.Count; i++)
                if (at < (EdgeOf(pinned[i], false) + EdgeOf(pinned[i], true)) / 2)
                {
                    index = i;
                    break;
                }
        var x = pinned.Count == 0 ? 0 : index < pinned.Count ? EdgeOf(pinned[index], false) : EdgeOf(pinned[^1], true);
        return (index, TaskList.TranslatePoint(new Point(x, 0), DropLayer).X);
    }

    private void OnBarDragOver(object sender, DragEventArgs e)
    {
        if (DroppedPaths(e) is null)
        {
            e.Effects = DragDropEffects.None;
            DropLayer.Visibility = Visibility.Collapsed;
        }
        else
        {
            e.Effects = DragDropEffects.Link;
            var (_, x) = PinDropPlace(e);
            DropMark.Height = Metrics.ButtonHeight - 8;
            Canvas.SetLeft(DropMark, x - 1.5);
            Canvas.SetTop(DropMark, (ActualHeight - DropMark.Height) / 2);
            DropLayer.Visibility = Visibility.Visible;
        }
        e.Handled = true;
    }

    private void OnBarDragLeave(object sender, DragEventArgs e) => DropLayer.Visibility = Visibility.Collapsed;

    /// <summary>Every dropped file, folder or program is pinned where it was dropped, like on Windows.</summary>
    private void OnBarDrop(object sender, DragEventArgs e)
    {
        DropLayer.Visibility = Visibility.Collapsed;
        if (DroppedPaths(e) is not { } paths) return;
        var (index, _) = PinDropPlace(e);
        foreach (var path in paths)
        {
            if (WindowsPins.ForPath(path) is not { } pin) continue;
            Log.Write($"Pins: {path} dropped on the bar.");
            PinService.PinAt(pin, index++);
        }
        e.Handled = true;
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
        border.Background = Look.IsMaterial && _pills.Contains(border) ? Look.AccentSoft : HoverBrush;
    }

    private void OnHoverLeave(object sender, MouseEventArgs e)
    {
        if (sender is System.Windows.Controls.Border border) border.Background = _pills.Contains(border) ? PillBrush : Brushes.Transparent;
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

/// <summary>Sizes of the taskbar's buttons and icons for one bar height (Windows 11's 48 is the base).</summary>
/// <param name="HighlightSize">The hover/active highlight: NaN fills the button (Windows 11); a number is a circle (Material).</param>
/// <param name="IndicatorMargin">Where the running-app mark sits under the icon.</param>
public sealed record BarMetrics(double ButtonHeight, double TaskButtonWidth, double TaskIconSize, double StartWidth, double StartGlyph, double PillHeight,
    double HighlightSize, CornerRadius HighlightRadius, Thickness IndicatorMargin, double ControlSize, CornerRadius ControlRadius, double TrayWidth)
{
    public static BarMetrics For(ShellTheme theme, int height)
    {
        var scale = height / 48.0;
        if (theme.IsMaterial)
        {
            // Android's desktop taskbar: round icons, a slightly larger circle on hover, and the
            // running-app dot below the circle with room to breathe. The buttons use the bar's full
            // height so the dot can sit under the circle while everything stays centred.
            var circle = Math.Max(22, Math.Round(height * 0.68));
            var icon = Math.Max(16, circle - Math.Max(4, Math.Round(5 * scale)));
            var dotRoom = Math.Max(1, Math.Floor((height - circle) / 2 - theme.IndicatorHeight) / 2);
            return new BarMetrics(
                ButtonHeight: height,
                TaskButtonWidth: Math.Max(circle + 4, Math.Round(theme.TaskButtonWidth * scale)),
                TaskIconSize: icon,
                StartWidth: Math.Max(circle + 4, Math.Round(48 * scale)),
                StartGlyph: circle,
                PillHeight: circle,
                HighlightSize: circle,
                HighlightRadius: new CornerRadius(circle / 2),
                IndicatorMargin: new Thickness(0, 0, 0, dotRoom),
                // Tray icons, the tray arrow and the language: small circles and pills, never tall ovals.
                ControlSize: Math.Max(22, Math.Round(height * 0.62)),
                ControlRadius: new CornerRadius(Math.Max(22, Math.Round(height * 0.62)) / 2),
                TrayWidth: Math.Max(22, Math.Round(height * 0.62)));
        }
        var button = Math.Max(24, height - 8);
        return new BarMetrics(
            ButtonHeight: button,
            TaskButtonWidth: Math.Max(30, Math.Round(theme.TaskButtonWidth * scale)),
            TaskIconSize: Math.Max(16, Math.Round(theme.TaskIconSize * scale)),
            StartWidth: Math.Max(30, Math.Round(44 * scale)),
            StartGlyph: Math.Round(20 * Math.Min(scale, 1.3)),
            PillHeight: Math.Min(button, Math.Round(theme.PillHeight * scale)),
            HighlightSize: double.NaN,
            HighlightRadius: theme.BarButtonRadius,
            IndicatorMargin: new Thickness(0, 0, 0, 2),
            ControlSize: button,
            ControlRadius: theme.BarButtonRadius,
            TrayWidth: 28);
    }
}
