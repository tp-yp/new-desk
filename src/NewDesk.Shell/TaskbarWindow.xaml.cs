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

        if (shell.Tasks is { } tasks
            && tasks.CreateGroupedWindowsCollection() is CollectionView { SourceCollection: System.Collections.ObjectModel.ObservableCollection<ApplicationWindow> windows })
        {
            _grouper = new TaskGrouper(windows);
            TaskList.ItemsSource = _grouper.Groups;
        }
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

    protected override void CustomClosing()
    {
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
        // A click anywhere else on the bar closes NewDesk's Start menu, as on Windows.
        if (!StartButton.IsAncestorOf((DependencyObject)e.OriginalSource) && App.IsStartMenuOpen) App.HideStartMenu();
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
        if (e.ChangedButton == MouseButton.Left && !_flyoutWasOpen) WindowsPanels.OpenCalendar();
    }

    // ---- Network icon ----

    private void OnNetworkMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && !_flyoutWasOpen) WindowsPanels.OpenQuickSettings();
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

    /// <summary>What to open for known tray icons that cannot receive clicks.</summary>
    private static readonly Dictionary<string, string> Fallbacks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SecurityHealthSystray.exe"] = "windowsdefender:",
    };

    private static NotifyIcon? IconOf(object sender) => (sender as FrameworkElement)?.DataContext as NotifyIcon;

    private void OnTrayMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IconOf(sender) is not { } icon) return;
        if (SystemIconConverter.IsSystemIcon(icon) || icon.CallbackMessage == 0) { e.Handled = true; return; }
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
            if (e.ChangedButton == MouseButton.Left && !_flyoutWasOpen) WindowsPanels.OpenQuickSettings();
            else if (e.ChangedButton == MouseButton.Right) Launch(SystemIconConverter.SettingsPage(icon));
            e.Handled = true;
            return;
        }
        // Some icons (Windows Security among them) reach NewDesk without a callback message, so
        // there is no way to send them a click. Open what they stand for instead, where known.
        if (icon.CallbackMessage == 0)
        {
            if (Fallbacks.TryGetValue(System.IO.Path.GetFileName(icon.Path ?? ""), out var target))
                Launch(target);
            else
                Log.Write($"Tray icon \"{icon.Title}\" ({icon.Path}) has no callback message; the click cannot be delivered.");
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
