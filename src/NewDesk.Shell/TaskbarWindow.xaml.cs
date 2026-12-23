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

/// <summary>What a bar window is: the one taskbar (Windows 11, Android), or one of the Mac look's two.</summary>
public enum BarRole
{
    Taskbar,
    /// <summary>Mac look: the bar across the top of the screen (clock, status, NewDesk's menu).</summary>
    TopBar,
    /// <summary>Mac look: the dock at the bottom, as wide as the programs on it.</summary>
    Dock,
}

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
    private readonly DispatcherTimer _tickerTimer;
    private readonly DispatcherTimer _headlineTimer;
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

    /// <summary>The corners of a wide button: fully round in the Material look, the bar's usual corners otherwise.</summary>
    public CornerRadius WideRadius => Look.IsMaterial ? new CornerRadius(Metrics.PillHeight / 2) : Look.BarButtonRadius;
    /// <summary>The Start glyph's fill: the accent, a little lighter at the top.</summary>
    public Brush StartBrush { get; }
    /// <summary>The bar's colour without see-through, to cut the charging bolt out of the battery.</summary>
    public Brush KnockoutBrush { get; }
    public ShellTheme Look { get; }

    /// <summary>Sizes of the bar's buttons and icons for the height the user chose.</summary>
    public BarMetrics Metrics { get; private set; }

    /// <summary>Which bar this is (the Mac look has two on each screen).</summary>
    public BarRole Role { get; }

    /// <summary>The height the user chose for this kind of bar.</summary>
    private static int HeightFor(BarRole role) => role switch
    {
        BarRole.TopBar => NewDesk.Core.TaskbarLayout.ClampTopBarHeight(UiSettings.Current.TopBarHeight),
        BarRole.Dock => NewDesk.Core.TaskbarLayout.ClampDockHeight(UiSettings.Current.DockHeight),
        _ => NewDesk.Core.TaskbarLayout.ClampHeight(UiSettings.Current.TaskbarHeight),
    };

    /// <summary>The parts of the layout this bar shows: at its start (left), in the middle, at its end (right).</summary>
    private NewDesk.Core.BarZone[] ZonesShown => Role switch
    {
        BarRole.TopBar => [NewDesk.Core.BarZone.TopLeft, NewDesk.Core.BarZone.TopCenter, NewDesk.Core.BarZone.TopRight],
        BarRole.Dock => [NewDesk.Core.BarZone.Main],
        _ => [NewDesk.Core.BarZone.Start, NewDesk.Core.BarZone.Main, NewDesk.Core.BarZone.Corner],
    };

    /// <summary>Whether the user put Start on this bar (the Windows key opens Start from it).</summary>
    public bool ShowsStart => UiSettings.Current.Layout.Any(s => s.Item == NewDesk.Core.BarItem.Start && s.Visible && ZonesShown.Contains(s.Zone));

    /// <summary>Whether this bar holds the program buttons.</summary>
    public bool ShowsTasks => UiSettings.Current.Layout.Any(s => s.Item == NewDesk.Core.BarItem.Apps && ZonesShown.Contains(s.Zone));

    /// <summary>
    /// Menus open away from the screen edge: up from a bottom bar, down from a top bar, to the side from a
    /// bar at a side (whose parts are laid out left to right, so the sides are the screen's own).
    /// </summary>
    private System.Windows.Controls.Primitives.PlacementMode MenuSide => Edge switch
    {
        NewDesk.Core.BarEdge.Top => System.Windows.Controls.Primitives.PlacementMode.Bottom,
        NewDesk.Core.BarEdge.Left => System.Windows.Controls.Primitives.PlacementMode.Right,
        NewDesk.Core.BarEdge.Right => System.Windows.Controls.Primitives.PlacementMode.Left,
        _ => System.Windows.Controls.Primitives.PlacementMode.Top,
    };

    /// <summary>The screen edge this bar sits on.</summary>
    public NewDesk.Core.BarEdge Edge { get; }

    /// <summary>The Mac look's top bar, or a taskbar the user moved to the top of the screen.</summary>
    public bool IsTopEdge => Edge == NewDesk.Core.BarEdge.Top;

    /// <summary>A bar at the left or right edge: its parts go from top to bottom.</summary>
    public bool IsVertical => Edge is NewDesk.Core.BarEdge.Left or NewDesk.Core.BarEdge.Right;

    /// <summary>The screen edge a bar of this kind sits on (the user's choice; the Mac top bar is always at the top).</summary>
    private static NewDesk.Core.BarEdge EdgeOf(BarRole role) => role == BarRole.TopBar ? NewDesk.Core.BarEdge.Top : UiSettings.Current.MainEdge;

    private static AppBarEdge AppBarEdgeOf(BarRole role) => EdgeOf(role) switch
    {
        NewDesk.Core.BarEdge.Top => AppBarEdge.Top,
        NewDesk.Core.BarEdge.Left => AppBarEdge.Left,
        NewDesk.Core.BarEdge.Right => AppBarEdge.Right,
        _ => AppBarEdge.Bottom,
    };

    /// <summary>The main bar hides itself when the user asked for it (the Mac top bar never does).</summary>
    private static bool HidesItself(BarRole role) => role != BarRole.TopBar && UiSettings.Current.BarAutoHide;

    /// <summary>
    /// How deep the bar is from its screen edge. A taskbar at a side is a little wider than the height
    /// chosen, so the time and the date fit across it.
    /// </summary>
    private static int ThicknessFor(BarRole role, int height) =>
        role == BarRole.Taskbar && EdgeOf(role) is NewDesk.Core.BarEdge.Left or NewDesk.Core.BarEdge.Right ? Math.Max(height + 12, 60) : height;

    /// <summary>The bar's depth from its screen edge, in device-independent units.</summary>
    private double Thickness => IsVertical ? DesiredWidth : DesiredHeight;

    public TaskbarWindow(ShellManager shell, NetworkStatus network, SystemStatus status, AppBarScreen screen, string? hotkey, BarRole role = BarRole.Taskbar)
        : base(shell.AppBarManager, shell.ExplorerHelper, shell.FullScreenHelper, screen,
               AppBarEdgeOf(role), HidesItself(role) ? AppBarMode.AutoHide : AppBarMode.None, ThicknessFor(role, HeightFor(role)))
    {
        RequiresScreenEdge = true;
        // As the only shell, NewDesk sets the work area itself (ApplyWorkArea); ManagedShell must not reset it.
        DeferWorkArea = App.IsOnlyShell;
        Role = role;
        Edge = EdgeOf(role);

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
        _height = HeightFor(role);
        Metrics = BarMetrics.For(theme, _height, role);

        InitializeComponent();
        // The close-all picture is painted here, not bound: a bound picture was sometimes empty on the first start.
        foreach (var shape in CloseAllIcon.Children.OfType<System.Windows.Shapes.Shape>()) shape.Stroke = TextBrush;
        CloseAllFront.Fill = KnockoutBrush;

        var hides = AppBarMode == AppBarMode.AutoHide;
        if (theme.IsMac || theme.Glass || hides)
        {
            // NewDesk draws the glass (and the Mac look's rounded dock) itself: a layered window whose
            // empty parts are fully clear, so clicks there go to the desktop below. A bar that hides itself
            // slides its content out of the window, and the clear window lets clicks through to what is under it.
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            if (!theme.IsMac && !theme.Glass) Root.Background = theme.BarBackground;
        }
        else Background = theme.BarBackground;
        if (hides) SetUpAutoHide();
        if (IsVertical)
        {
            // A bar at a side: top to bottom, and its own left and right are the screen's.
            Root.FlowDirection = FlowDirection.LeftToRight;
        }
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        if (IsVertical)
        {
            // The parts are laid out left to right, but the words in them keep the language's direction.
            ClockTime.FlowDirection = ClockDate.FlowDirection = LanguageText.FlowDirection = BatteryPercentView.FlowDirection
                = CustomText.FlowDirection = TickerContent.FlowDirection = WidgetsInfo.FlowDirection = FlowDirection;
        }
        ApplyStyle(theme);

        if (role != BarRole.TopBar && shell.Tasks is { } tasks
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
        NotificationCenter.Changed += UpdateTicker;
        DoNotDisturb.Changed += UpdateTicker;
        WidgetsButton.ToolTip = Strings.ItemWidgets;

        BuildStartMenu(StartMenu, hotkey);
        ControlCenterButton.ToolTip = Strings.ItemControlCenter;
        CloseAllButton.ToolTip = Strings.ItemCloseAll;
        FileSearchButton.ToolTip = Strings.FsTitle;
        ShowDesktopButton.ToolTip = Strings.ItemShowDesktop;
        SettingsButton.ToolTip = Strings.NewDeskSettings;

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

        _headlineTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        _headlineTimer.Tick += (_, _) =>
        {
            if (OnlineFeeds.ButtonHeadlines.Count < 2) return;
            _headlineAt = (_headlineAt + 1) % OnlineFeeds.ButtonHeadlines.Count;
            ShowHeadline(animate: true);
        };
        OnlineFeeds.Changed += UpdateWidgetsInfo;
        CustomIcons.Changed += ApplyStartPicture;
        ApplyStartPicture();
        UpdateWidgetsInfo();

        _tickerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _tickerTimer.Tick += (_, _) => NextTicker();
        UpdateTicker();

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
        if (theme.Glass && !theme.IsMac)
        {
            // Every look's glass: the blurred desktop picture under the whole bar, the bar's colour over it.
            BarGlass.Visibility = Visibility.Visible;
            BarGlass.Background = theme.SolidBar;
            BarTint.Background = theme.GlassTint;
            WatchGlass();
        }
        if (theme.IsMac)
        {
            ApplyMacStyle(theme);
            return;
        }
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

    /// <summary>The Start button shows the user's own picture when one was chosen, else the look's drawing.</summary>
    private void ApplyStartPicture()
    {
        var picture = CustomIcons.StartPicture();
        var look = Theme.Current;
        var size = look.IsMac ? 40 : look.IsMaterial ? 36 : 20;
        StartGlyphCustom.Source = picture;
        StartGlyphCustom.Width = StartGlyphCustom.Height = size;
        StartGlyphCustom.Visibility = picture is null ? Visibility.Collapsed : Visibility.Visible;
        StartGlyphWindows.Visibility = picture is null && !look.IsMac && !look.IsMaterial ? Visibility.Visible : Visibility.Collapsed;
        StartGlyphMaterial.Visibility = picture is null && look.IsMaterial ? Visibility.Visible : Visibility.Collapsed;
        StartGlyphMac.Visibility = picture is null && look.IsMac ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// The Mac look: the top bar is a strip of frosted glass right across the screen, its two ends laid
    /// out left to right whatever the language; the dock is a rounded glass plate in the middle.
    /// </summary>
    private void ApplyMacStyle(ShellTheme theme)
    {
        StartGlyphWindows.Visibility = Visibility.Collapsed;
        StartGlyphMac.Visibility = Visibility.Visible;
        for (var i = 0; i < 9; i++)
            MacStartSquares.Children.Add(new System.Windows.Shapes.Rectangle
            {
                Width = 4.6, Height = 4.6, RadiusX = 1.3, RadiusY = 1.3, Fill = Brushes.White, Opacity = 0.95,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
        ClockTime.FontSize = ClockDate.FontSize = 13;
        ClockTime.FontWeight = ClockDate.FontWeight = FontWeights.Medium;
        LanguageText.FontSize = 13;

        if (Role == BarRole.TopBar)
        {
            // The ends are where the user asked for them: left is left, also in Hebrew.
            Root.FlowDirection = FlowDirection.LeftToRight;
            BarGlass.Visibility = Visibility.Visible;
            BarGlass.Background = theme.SolidBar;
            BarTint.Background = theme.Glass ? theme.GlassTint : Brushes.Transparent;
            StartZone.Margin = new Thickness(8, 0, 0, 0);
            // The ends are laid out left to right, but the words in them keep the language's direction.
            ClockTime.FlowDirection = ClockDate.FlowDirection = LanguageText.FlowDirection = BatteryPercentView.FlowDirection
                = CustomText.FlowDirection = TickerContent.FlowDirection = FlowDirection;
        }
        else if (Role == BarRole.Dock)
        {
            Root.Children.Remove(MainZone);
            DockPlate.Children.Add(MainZone);
            DockPlate.Visibility = Visibility.Visible;
            SizeDockPlate();
            var radius = new CornerRadius(Math.Round(Metrics.ButtonHeight * 0.3));
            DockGlass.CornerRadius = DockTint.CornerRadius = radius;
            DockGlass.Background = theme.Dock;
            DockTint.Background = theme.Glass ? theme.GlassTint : Brushes.Transparent;
            DockTint.BorderBrush = theme.Glass ? theme.GlassRim : theme.MenuBorder;
            if (!IsVertical)
            {
                MainZone.Margin = new Thickness(Math.Round(Metrics.ButtonHeight * 0.12), 0, Math.Round(Metrics.ButtonHeight * 0.12), 0);
                MainZone.VerticalAlignment = VerticalAlignment.Stretch;
            }
            // A soft shadow under the dock, as if it floats over the desktop.
            DockGlass.Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 18, ShadowDepth = 3, Direction = 270, Opacity = theme.IsLight ? 0.18 : 0.4, Color = Colors.Black,
            };
        }
        if (theme.Glass) WatchGlass();
    }

    /// <summary>
    /// The dock's plate is as deep as its buttons, and sits away from the screen edge (the room between
    /// it and the edge is for the running-program dots): above them at the bottom, beside them at a side.
    /// </summary>
    private void SizeDockPlate()
    {
        if (IsVertical)
        {
            DockPlate.Width = Metrics.ButtonHeight;
            DockPlate.Height = double.NaN;
            DockPlate.VerticalAlignment = VerticalAlignment.Center;
            DockPlate.HorizontalAlignment = Edge == NewDesk.Core.BarEdge.Left ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }
        else DockPlate.Height = Metrics.ButtonHeight;
    }

    /// <summary>The glass follows the bar's place and size, and the desktop picture.</summary>
    private void WatchGlass()
    {
        Glass.Changed += UpdateGlass;
        Root.SizeChanged += (_, _) => UpdateGlass();
        DockPlate.SizeChanged += (_, _) => UpdateGlass();
        LocationChanged += (_, _) => UpdateGlass();
        Loaded += (_, _) => Dispatcher.BeginInvoke(UpdateGlass, DispatcherPriority.Loaded);
    }

    /// <summary>The blurred desktop picture behind the glass, for where the bar or the dock is now.</summary>
    private void UpdateGlass()
    {
        if (!Look.Glass || !IsLoaded || AllowClose) return;
        var bounds = Screen.Bounds;
        var screen = new Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height);
        var scale = DpiScale > 0 ? DpiScale : 1.0;
        var target = Role == BarRole.Dock ? DockGlass : BarGlass;
        if (Glass.BehindElement(target, screen, scale) is { } glass) target.Background = glass;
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
        Glass.Changed -= UpdateGlass;
        ReleaseWorkArea();
        NotificationCenter.Changed -= UpdateUnread;
        NotificationCenter.Changed -= UpdateTicker;
        DoNotDisturb.Changed -= UpdateTicker;
        _tickerTimer.Stop();
        OnlineFeeds.Changed -= UpdateWidgetsInfo;
        CustomIcons.Changed -= ApplyStartPicture;
        _headlineTimer.Stop();
        UiSettings.Changed -= OnSettingsChanged;
        _network.PropertyChanged -= OnStatusChanged;
        _status.PropertyChanged -= OnStatusChanged;
        _clockTimer.Stop();
        _languageTimer.Stop();
        _hoverTimer.Stop();
        _autoHideTimer?.Stop();
        _grouper?.Dispose();
    }

    // ---- Hiding itself: the bar slides out of view, and back in when the pointer reaches its edge ----

    private System.Windows.Threading.DispatcherTimer? _autoHideTimer;
    private bool _hideAllowed = true;

    /// <summary>NewDesk's menus that are open now (a bar keeps showing while one of its own is open).</summary>
    private static readonly HashSet<ContextMenu> OpenMenus = [];
    private static bool _menusWatched;

    private void SetUpAutoHide()
    {
        // The whole content slides as one piece; ManagedShell moves it out of view and back. Its colour
        // is all but clear, so the thin strip left at the screen edge still feels the pointer.
        var slider = new Grid { RenderTransform = new TranslateTransform(), Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
        Content = null;
        slider.Children.Add(Root);
        Content = slider;
        AutoHideElement = slider;
        AutoHideDelayMs = 500;
        if (!_menusWatched)
        {
            _menusWatched = true;
            EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((sender, _) => OpenMenus.Add((ContextMenu)sender)));
            EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.ClosedEvent, new RoutedEventHandler((sender, _) => OpenMenus.Remove((ContextMenu)sender)));
        }
        // Start, a panel, a preview or a menu opened from the bar keeps it in view; when it closes the bar may go.
        _autoHideTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _autoHideTimer.Tick += (_, _) =>
        {
            var allowed = AllowAutoHide;
            if (allowed == _hideAllowed) return;
            _hideAllowed = allowed;
            OnPropertyChanged(nameof(AllowAutoHide));
        };
        _autoHideTimer.Start();
    }

    protected override bool ShouldAllowAutoHide() => base.ShouldAllowAutoHide() && !KeepsShowing();

    private bool KeepsShowing()
    {
        if (_dragging || Application.Current is not App app) return _dragging;
        if (app.IsStartMenuOpen || app.PopupShowing) return true;
        foreach (var menu in OpenMenus)
            if (menu.PlacementTarget is Visual target && (ReferenceEquals(target, this) || IsAncestorOf(target))) return true;
        return false;
    }

    /// <summary>The top of the Start button in screen pixels (Start opens level with it from a bar at a side).</summary>
    internal int? StartTopPx() => StartButton.IsVisible ? (int)StartButton.PointToScreen(new Point(0, 0)).Y : null;

    protected override void OnSourceInitialized(object sender, EventArgs e)
    {
        base.OnSourceInitialized(sender, e);
        // Like Windows' taskbar, clicking the bar must not take focus away from the app the user is in.
        // Otherwise every click makes the bar active, and "click the active window to minimize it" can't work.
        NoActivate.Apply(Handle);
        KeepWorkArea();
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        var culture = CultureInfo.CurrentCulture;
        var settings = UiSettings.Current;
        ClockTime.Text = now.ToString("t", culture);
        var hebrewCalendar = settings.HebrewCalendar && NewDesk.Core.MonthGrid.HebrewAvailable;
        ClockDate.Text = IsVertical
            ? NewDesk.Core.BarDate.FormatNarrow(now, settings.TaskbarDate, hebrewCalendar, culture)
            : NewDesk.Core.BarDate.Format(now, settings.TaskbarDate, hebrewCalendar, culture, longStyle: Look.IsMaterial || Look.IsMac);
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

    /// <summary>Opens a panel from the keyboard (Win+A, Win+N, Win+W) at its button on this bar. False when this bar has no such button showing.</summary>
    internal bool OpenPanelByKey(PanelKind kind)
    {
        FrameworkElement? anchor = kind switch
        {
            PanelKind.QuickSettings => _quickButtons.Select(b => (FrameworkElement)b.Button).FirstOrDefault(b => b.IsVisible)
                                       ?? (ControlCenterButton.IsVisible ? ControlCenterButton : null),
            PanelKind.Calendar => _clockButtons.FirstOrDefault(b => b.IsVisible) ?? (NotificationTicker.IsVisible ? NotificationTicker : null),
            PanelKind.Widgets => WidgetsButton.IsVisible ? WidgetsButton : null,
            _ => null,
        };
        if (anchor is null) return false;
        App.Panels.CloseAll();
        App.Panels.Open(kind, Handle, anchor);
        return true;
    }

    /// <summary>Win+X: the Start button's right-click menu.</summary>
    internal void ShowStartButtonMenu()
    {
        StartMenu.PlacementTarget = StartButton.IsVisible ? StartButton : SettingsButton;
        StartMenu.Placement = MenuSide;
        StartMenu.IsOpen = true;
    }

    private void OnStartClick(object sender, RoutedEventArgs e)
    {
        if (!_flyoutWasOpen) App.ToggleStartMenu(Handle);
    }

    /// <summary>
    /// Start's right-click menu (also Win+X): Windows' own useful places, as in its Win+X menu,
    /// then NewDesk's settings and its own actions.
    /// </summary>
    private void BuildStartMenu(ContextMenu menu, string? hotkey)
    {
        menu.Items.Add(MenuItem(Strings.WxApps, () => Launch("ms-settings:appsfeatures")));
        menu.Items.Add(MenuItem(Strings.WxPower, () => Launch("ms-settings:powersleep")));
        menu.Items.Add(MenuItem(Strings.WxEvents, () => Launch("eventvwr.msc")));
        menu.Items.Add(MenuItem(Strings.WxSystem, () => Launch("ms-settings:about")));
        menu.Items.Add(MenuItem(Strings.WxDevices, () => Launch("devmgmt.msc")));
        menu.Items.Add(MenuItem(Strings.WxNetwork, () => Launch("ms-settings:network")));
        menu.Items.Add(MenuItem(Strings.WxDisks, () => Launch("diskmgmt.msc")));
        menu.Items.Add(MenuItem(Strings.WxComputer, () => Launch("compmgmt.msc")));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem(Strings.WxTerminal, () => OpenTerminal(admin: false)));
        menu.Items.Add(MenuItem(Strings.WxTerminalAdmin, () => OpenTerminal(admin: true)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem(Strings.MenuTaskManager, () => Launch("taskmgr.exe")));
        menu.Items.Add(MenuItem(Strings.MenuSettings, () => Launch("ms-settings:")));
        menu.Items.Add(MenuItem(Strings.WxExplorer, FilesApp.OpenHome));
        menu.Items.Add(MenuItem(Strings.WxSearch, () => App.ToggleStartMenu(Handle)));
        menu.Items.Add(MenuItem(Strings.WxRun, ShellActions.ShowRunDialog));
        var power = new MenuItem { Header = Strings.WxShutDownMenu };
        power.Items.Add(MenuItem(Strings.PowerLock, Power.Lock));
        power.Items.Add(MenuItem(Strings.PowerSignOut, Power.SignOut));
        power.Items.Add(new Separator());
        power.Items.Add(MenuItem(Strings.PowerSleep, Power.Sleep));
        power.Items.Add(MenuItem(Strings.PowerShutDown, Power.ShutDown));
        power.Items.Add(MenuItem(Strings.PowerRestart, Power.Restart));
        menu.Items.Add(power);
        menu.Items.Add(MenuItem(Strings.WxDesktop, () => { App.Panels.CloseAll(); ShellActions.ToggleDesktop(); }));
        menu.Items.Add(new Separator());

        // NewDesk's own: its settings, then the rest in a sub-menu.
        menu.Items.Add(MenuItem(Strings.NewDeskSettings, () => App.OpenSettings()));
        var own = new MenuItem { Header = Strings.WxNewDesk };
        // Windows' own Start needs Explorer.
        if (!App.IsOnlyShell)
        {
            own.Items.Add(MenuItem(Strings.MenuWindowsStart, Input.TapWindowsKey));
            own.Items.Add(new Separator());
        }
        var desktop = new MenuItem { Header = Strings.MenuNewDeskDesktop, IsCheckable = true, IsEnabled = !App.IsOnlyShell };
        desktop.Click += (_, _) => App.SetDesktopEnabled(desktop.IsChecked);
        menu.Opened += (_, _) => desktop.IsChecked = App.IsDesktopEnabled;
        own.Items.Add(desktop);
        own.Items.Add(new Separator());
        own.Items.Add(MenuItem(Strings.CrashButton, () =>
        {
            if (MessageBox.Show(Strings.CrashConfirm, Strings.AppName, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                App.SimulateHardCrash();
        }));
        own.Items.Add(MenuItem(App.IsOnlyShell ? Strings.RestoreButtonShell : Strings.RestoreButton, () => ((App)Application.Current).RestoreAndExit()));
        own.Items.Add(new MenuItem
        {
            Header = hotkey is null ? Strings.HotkeyMissing : string.Format(CultureInfo.InvariantCulture, Strings.HotkeyHint, hotkey),
            IsEnabled = false,
        });
        menu.Items.Add(own);
    }

    /// <summary>Windows Terminal when it is installed, else PowerShell (as Windows 10's Win+X did).</summary>
    private static void OpenTerminal(bool admin)
    {
        var aliases = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps");
        var terminal = System.IO.Path.Combine(aliases, "wt.exe");
        Popups.AllowAnyForeground();
        Launcher.Open(System.IO.File.Exists(terminal) ? terminal : "powershell.exe", admin ? "runas" : null);
    }

    // ---- The control centre and NewDesk's menu buttons ----

    private void OnControlCenterClick(object sender, RoutedEventArgs e) => TogglePanel(PanelKind.QuickSettings, ControlCenterButton);

    private void OnShowDesktopClick(object sender, RoutedEventArgs e)
    {
        App.Panels.CloseAll();
        ShellActions.ToggleDesktop();
    }

    private void OnCloseAllClick(object sender, RoutedEventArgs e) => App.CloseAllWindows();

    private void OnFileSearchClick(object sender, RoutedEventArgs e) => FileSearchWindow.Toggle();

    /// <summary>The settings button opens NewDesk's settings straight away (the actions menu is on Start's right-click).</summary>
    private void OnSettingsButtonClick(object sender, RoutedEventArgs e)
    {
        App.Panels.CloseAll();
        App.OpenSettings();
    }

    private static MenuItem MenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private static void Launch(string target) => Launcher.Open(target);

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

    /// <summary>
    /// Win+1…9, as on Windows: the program at that place on the bar starts, comes to the front, or (already in
    /// front) is minimized; with several windows, each press goes to the next one. With Shift, a new copy starts.
    /// </summary>
    public void OpenByNumber(int number, bool newCopy)
    {
        if (TaskList.ItemsSource is not System.Collections.IEnumerable source) return;
        var groups = source.OfType<TaskGroup>().ToList();
        if (number < 1 || number > groups.Count) return;
        var group = groups[number - 1];
        App.Previews.HidePreview();
        if (group.Count == 0 || newCopy)
        {
            if (group.Pin is { } pin) WindowsPins.Launch(pin);
            else if (group.Count > 0 && group.First.WinFileName is { Length: > 0 } exe) Launch(exe);
            return;
        }
        _foregroundAtPress = Flyouts.Foreground();
        var windows = group.Windows.ToList();
        var at = windows.FindIndex(w => w.Handle == _foregroundAtPress);
        if (windows.Count > 1 && at >= 0)
        {
            windows[(at + 1) % windows.Count].BringToFront();
            return;
        }
        Toggle(at >= 0 ? windows[at] : windows[0]);
    }

    /// <summary>Like Windows: the window in front gets minimized, any other comes to the front.</summary>
    private void Toggle(ApplicationWindow window)
    {
        // NewDesk's own windows (settings, guide...): WPF's own minimize, which works for them even when
        // pressing the bar moved the focus inside NewDesk first.
        if (System.Windows.Interop.HwndSource.FromHwnd(window.Handle)?.RootVisual is Window own)
        {
            if ((_foregroundAtPress == window.Handle || own.IsActive) && own.WindowState != WindowState.Minimized && own.ResizeMode != ResizeMode.NoResize)
                own.WindowState = WindowState.Minimized;
            else
            {
                if (own.WindowState == WindowState.Minimized) own.WindowState = WindowState.Normal;
                own.Activate();
            }
            return;
        }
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
            if (Math.Abs(Along(at) - Along(_dragStart)) < Math.Max(8, SystemParameters.MinimumHorizontalDragDistance * 2)) return;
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
            var left = Along(item.TranslatePoint(new Point(0, 0), TaskList));
            var right = Along(item.TranslatePoint(new Point(item.ActualWidth, item.ActualHeight), TaskList));
            if (Along(at) < Math.Min(left, right) || Along(at) >= Math.Max(left, right)) continue;
            var to = NewDesk.Core.TaskOrder.DropIndex(from, i, groups.Count(g => g.Pin is not null), groups.Count);
            if (to != from) groups.Move(from, to);
            break;
        }
        MarkDragged();
    }

    /// <summary>A position along the bar: across for a bar at the top or bottom, down for one at a side.</summary>
    private double Along(Point point) => IsVertical ? point.Y : point.X;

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

    /// <summary>"Change icon" (and "back to the original" when one was chosen) for a program's button.</summary>
    private static void AddIconItems(ContextMenu menu, TaskGroup group)
    {
        var keys = group.IconKeys;
        if (keys.All(string.IsNullOrEmpty)) return;
        menu.Items.Add(MenuItem(Strings.IconChange, () => CustomIcons.Choose(keys)));
        if (CustomIcons.Has(keys)) menu.Items.Add(MenuItem(Strings.IconReset, () => CustomIcons.Reset(keys)));
    }

    /// <summary>For the screenshots: a launch group and programs at work, in every state the line shows.</summary>
    internal void ShowProgressSamples(IEnumerable<NewDesk.Core.PinnedApp> pins)
    {
        var states = new[] { (NewDesk.Core.TaskProgressKind.None, 0), (NewDesk.Core.TaskProgressKind.Normal, 0.6), (NewDesk.Core.TaskProgressKind.Paused, 0.4), (NewDesk.Core.TaskProgressKind.Error, 0.8), (NewDesk.Core.TaskProgressKind.Busy, 0) };
        TaskList.ItemsSource = pins.Zip(states, (pin, state) =>
        {
            var group = new TaskGroup("sample:" + pin.LaunchPath) { Pin = pin };
            group.ShowSampleProgress(state.Item1, state.Item2);
            return group;
        }).ToList();
    }

    /// <summary>"Always on top" for one window, with a check mark while it is on.</summary>
    private static MenuItem OnTopItem(string header, nint window)
    {
        var on = WindowOnTop.IsOn(window);
        var item = MenuItem(header, async () =>
        {
            WindowOnTop.Set(window, !on);
            // Only asked for: the window's own program carries it out a moment later.
            for (var i = 0; i < 10 && WindowOnTop.IsOn(window) == on; i++) await Task.Delay(100);
            if (on || WindowOnTop.IsOn(window)) return;
            Log.Write($"Always on top: refused for a {ShellActions.ClassOf(window)} window.");
            MessageBox.Show(Strings.WindowOnTopRefused, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        });
        item.IsCheckable = true;
        item.IsChecked = on;
        return item;
    }

    /// <summary>Right-click menu for a program's button.</summary>
    private void ShowWindowMenu(FrameworkElement anchor, TaskGroup group)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = MenuSide };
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
                AddIconItems(menu, group);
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
        AddIconItems(menu, group);
        menu.Items.Add(new Separator());

        if (!group.IsMultiple)
        {
            var window = group.First;
            if (window.IsMinimized)
                menu.Items.Add(MenuItem(Strings.WindowRestore, window.Restore));
            else if (window.CanMinimize)
                menu.Items.Add(MenuItem(Strings.WindowMinimize, window.Minimize));
            menu.Items.Add(MenuItem(Strings.WindowMaximize, window.Maximize));
            menu.Items.Add(OnTopItem(Strings.WindowOnTopItem, window.Handle));
            if (App.VirtualDesktops is { } desktops)
                foreach (var item in desktops.MenuItemsFor(window.Handle)) menu.Items.Add(item);
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem(Strings.WindowClose, window.Close));
        }
        else
        {
            var windows = group.Windows.ToList();
            var onTop = new MenuItem { Header = Strings.WindowOnTopItem };
            foreach (var window in windows) onTop.Items.Add(OnTopItem(Shorten(window.Title), window.Handle));
            menu.Items.Add(onTop);
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem(Strings.WindowCloseAll, () => windows.ForEach(w => w.Close())));
        }
        menu.IsOpen = true;
    }

    /// <summary>A window's title for a menu: not too wide, and an underscore stays an underscore.</summary>
    private static string Shorten(string title) => (title.Length > 60 ? title[..60] + "…" : title).Replace("_", "__");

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

    // ---- The widgets board ----

    /// <summary>
    /// Windows' own widgets board while Explorer runs (Win+W; the user's choice in settings), else NewDesk's.
    /// After a full replacement of Explorer, Windows' board can't open, so NewDesk's opens instead.
    /// </summary>
    private void OnWidgetsClick(object sender, RoutedEventArgs e)
    {
        if (_flyoutWasOpen) return;
        if (UiSettings.Current.WidgetsWindowsBoard && ExplorerTaskbar.FindAll().Count > 0)
        {
            Input.OpenWindowsWidgets();
            return;
        }
        TogglePanel(PanelKind.Widgets, WidgetsButton);
    }

    // ---- Weather and headlines on the widgets button ----

    private int _headlineAt;

    private void UpdateWidgetsInfo()
    {
        var weather = OnlineFeeds.ButtonWeather;
        var news = OnlineFeeds.ButtonHeadlines;
        // A bar at a side: only the weather's picture and degrees; the headlines are in the tooltip.
        var any = weather is not null || (news.Count > 0 && !IsVertical);
        WidgetsInfo.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        WidgetsGlyph.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        // With words on it the button is wide: its highlight (and, Material, its pill) covers all of it.
        WidgetsButton.Style = (Style)FindResource(any && !IsVertical ? "WideBarButton" : "BarButton");
        if (IsVertical)
        {
            WidgetsButton.Height = any ? double.NaN : Metrics.ButtonHeight;
            WidgetsButton.MinHeight = Metrics.ButtonHeight;
        }
        WidgetsButton.Background = any && Look.IsMaterial ? PillBrush : Brushes.Transparent;
        WidgetsButton.Padding = IsVertical ? new Thickness(2, 4, 2, 4) : any ? new Thickness(Look.IsMaterial ? 14 : 8, 0, Look.IsMaterial ? 14 : 8, 0) : new Thickness(8, 0, 8, 0);
        if (!any && !(IsVertical && news.Count > 0))
        {
            _headlineTimer.Stop();
            WidgetsButton.ToolTip = Strings.ItemWidgets;
            return;
        }
        WeatherGlyph.Text = weather?.Glyph ?? "";
        WeatherGlyph.Visibility = weather is null ? Visibility.Collapsed : Visibility.Visible;
        WeatherLine.Text = weather is null ? "" : IsVertical ? weather.Degrees : $"{weather.Degrees} {weather.Sky}";
        WeatherLine.Visibility = weather is null ? Visibility.Collapsed : Visibility.Visible;
        // A bar too low for two lines: the headline goes in the tooltip only.
        HeadlineLine.Visibility = news.Count > 0 && !IsVertical && (weather is null || Metrics.ButtonHeight >= 34) ? Visibility.Visible : Visibility.Collapsed;
        _headlineAt = news.Count == 0 ? 0 : _headlineAt % news.Count;
        ShowHeadline(animate: false);
        if (news.Count > 1) _headlineTimer.Start();
        else _headlineTimer.Stop();
    }

    private void ShowHeadline(bool animate)
    {
        var weather = OnlineFeeds.ButtonWeather;
        var news = OnlineFeeds.ButtonHeadlines;
        HeadlineLine.Text = news.Count > 0 ? news[_headlineAt].Title : "";
        var tip = weather is null ? "" : $"{weather.Place}: {weather.Degrees} {weather.Sky}";
        if (news.Count > 0) tip += (tip.Length > 0 ? Environment.NewLine : "") + news[_headlineAt].Title;
        WidgetsButton.ToolTip = tip;
        if (!animate) return;
        HeadlineLine.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 0.8, TimeSpan.FromMilliseconds(300)));
    }

    // ---- The notifications in short: the newest ones that arrived since the clock panel was last opened ----

    private IReadOnlyList<NotificationEntry> _ticker = [];
    private int _tickerAt;

    /// <summary>New notifications came, or were read: the bar shows the newest one, and takes turns when there are several.</summary>
    private void UpdateTicker()
    {
        var shown = _ticker.Count > 0 && _tickerAt < _ticker.Count ? _ticker[_tickerAt] : null;
        _ticker = DoNotDisturb.IsOn ? [] : NotificationCenter.Recent;
        _tickerAt = shown is null ? 0 : Math.Max(0, _ticker.ToList().IndexOf(shown));
        if (_ticker.Count == 0)
        {
            _tickerTimer.Stop();
            NotificationTicker.Visibility = Visibility.Collapsed;
            return;
        }
        NotificationTicker.Visibility = Visibility.Visible;
        ShowTicker(animate: false);
        if (_ticker.Count > 1) _tickerTimer.Start();
        else _tickerTimer.Stop();
    }

    private void NextTicker()
    {
        if (_ticker.Count < 2) return;
        _tickerAt = (_tickerAt + 1) % _ticker.Count;
        ShowTicker(animate: true);
    }

    private void ShowTicker(bool animate)
    {
        var entry = _ticker[_tickerAt];
        var title = string.IsNullOrWhiteSpace(entry.Title) ? entry.Text : entry.Title;
        var text = string.IsNullOrWhiteSpace(entry.App) ? title : $"{entry.App}: {title}";
        TickerText.Text = text.ReplaceLineEndings(" ");
        TickerIcon.Source = entry.AppIcon;
        TickerIcon.Visibility = entry.AppIcon is null ? Visibility.Collapsed : Visibility.Visible;
        TickerCount.Text = _ticker.Count > 1 ? $"{_tickerAt + 1}/{_ticker.Count}" : "";
        TickerCount.Visibility = _ticker.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        NotificationTicker.ToolTip = string.IsNullOrWhiteSpace(entry.Text) || entry.Text == title ? text : text + Environment.NewLine + entry.Text;
        if (!animate) return;
        // The next one fades in from a little below, like a line of news turning over.
        var move = new TranslateTransform(0, 6);
        TickerContent.RenderTransform = move;
        var time = TimeSpan.FromMilliseconds(260);
        TickerContent.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, time));
        move.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(6, 0, time)
        {
            EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
        });
    }

    private void OnTickerMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) TogglePanel(PanelKind.Calendar, NotificationTicker);
        else if (e.ChangedButton == MouseButton.Right)
        {
            // A quick way to turn it off, besides NewDesk's settings.
            var menu = new ContextMenu { PlacementTarget = NotificationTicker, Placement = MenuSide };
            menu.Items.Add(MenuItem(Strings.TickerHide, () =>
            {
                UiSettings.Current.SetLayout(NewDesk.Core.TaskbarLayout.SetVisible(UiSettings.Current.Layout, NewDesk.Core.BarItem.Notifications, false));
                UiSettings.Save();
            }));
            menu.Items.Add(MenuItem(Strings.TaskbarSettings, () => App.OpenSettings()));
            menu.IsOpen = true;
        }
    }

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
            var settings = new ContextMenu { PlacementTarget = LanguageButton, Placement = MenuSide };
            settings.Items.Add(MenuItem(Strings.LanguageSettings, () => Launch("ms-settings:regionlanguage")));
            settings.IsOpen = true;
            e.Handled = true;
            return;
        }
        if (e.ChangedButton != MouseButton.Left || _flyoutWasOpen) return;
        var current = KeyboardLanguage.Current();
        var menu = new ContextMenu { PlacementTarget = LanguageButton, Placement = MenuSide };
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
        var height = HeightFor(Role);
        // The sizes depend on more than the height ("programs close together" too).
        if (height != _height || BarMetrics.For(Look, height, Role) != Metrics) ApplyHeight(height);
        else ArrangeItems();
        _tooltipDay = default;
        UpdateClock();
        UpdateWidgetsInfo();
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
        NewDesk.Core.BarItem.CustomText => !string.IsNullOrWhiteSpace(UiSettings.Current.TaskbarText),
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
        NewDesk.Core.BarItem.ControlCenter => ControlCenterButton,
        NewDesk.Core.BarItem.Settings => SettingsButton,
        NewDesk.Core.BarItem.Widgets => WidgetsButton,
        NewDesk.Core.BarItem.CustomText => CustomText,
        NewDesk.Core.BarItem.Notifications => NotificationTicker,
        NewDesk.Core.BarItem.ShowDesktop => ShowDesktopButton,
        NewDesk.Core.BarItem.CloseAll => CloseAllButton,
        NewDesk.Core.BarItem.FileSearch => FileSearchButton,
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
        var zones = ZonesShown;

        foreach (var item in Enum.GetValues<NewDesk.Core.BarItem>()) Detach(Part(item));
        Detach(UnreadDot);
        StartZone.Children.Clear();
        MainZone.Children.Clear();
        CornerZone.Children.Clear();
        _segmentItems.Clear();
        _segmentZone.Clear();
        CustomText.Text = UiSettings.Current.TaskbarText?.Trim() ?? "";
        _quickButtons.Clear();
        _clockButtons.Clear();
        _percentItems.Clear();
        ShapeParts();

        // The dock has only the programs' part; the other bars have three.
        var panels = Role == BarRole.Dock ? new[] { MainZone } : new[] { StartZone, MainZone, CornerZone };
        foreach (var (zone, panel) in zones.Zip(panels))
        {
            foreach (var segment in NewDesk.Core.TaskbarLayout.Segments(layout, zone, IsAvailable))
            {
                FrameworkElement added;
                if (segment.IsQuickSettings) panel.Children.Add(added = QuickSettingsButton(segment.Items));
                else if (segment.IsClock) panel.Children.Add(added = ClockButton(segment.Items));
                else
                {
                    var part = added = Part(segment.Items[0]);
                    part.Margin = segment.Items[0] == NewDesk.Core.BarItem.Language ? (IsVertical ? new Thickness(0, 4, 0, 0) : new Thickness(4, 0, 0, 0)) : part.Margin;
                    panel.Children.Add(part);
                }
                _segmentItems[added] = [.. segment.Items];
                _segmentZone[added] = zone;
            }
        }

        Root.ColumnDefinitions.Clear();
        Root.RowDefinitions.Clear();
        if (IsVertical)
        {
            ArrangeDown(settings);
            RefreshEditFrames();
            UpdateQuickSettingsTooltips();
            UpdateUnread();
            _tooltipDay = default;
            return;
        }
        // The start part and the corner at the two ends; the middle part centred on the whole bar (equal
        // room on both of its sides), or right after the start part when the programs go at the side.
        var centred = Role == BarRole.TopBar || settings.AppsAlignment == NewDesk.Core.AppsAlignment.Center;
        if (Role == BarRole.Dock)
        {
            // The dock: the programs sit inside its plate, with the same room at both ends of it.
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(StartZone, 0);
            Grid.SetColumn(MainZone, 1);
            Grid.SetColumn(CornerZone, 2);
            var pad = Math.Round(Metrics.ButtonHeight * 0.12);
            MainZone.Margin = new Thickness(pad, 0, pad, 0);
            MainZone.HorizontalAlignment = HorizontalAlignment.Stretch;
            _centreMain = false;
        }
        else
        {
            // The two ends take the room they need; the middle part gets the rest and never slides under
            // them (it is cut off at its own edges instead). Centred: moved as close to the middle of the
            // whole bar as the ends allow.
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(StartZone, 0);
            Grid.SetColumn(MainZone, 1);
            Grid.SetColumn(CornerZone, 2);
            MainZone.HorizontalAlignment = HorizontalAlignment.Left;
            MainZone.ClipToBounds = true;
            _centreMain = centred;
            _mainGap = StartZone.Children.Count > 0 ? 2 : 6;
            MainZone.Margin = new Thickness(_mainGap, 0, 0, 0);
            if (!_centreHooked)
            {
                _centreHooked = true;
                Root.SizeChanged += (_, _) => PlaceMain();
                StartZone.SizeChanged += (_, _) => PlaceMain();
                CornerZone.SizeChanged += (_, _) => PlaceMain();
                MainZone.LayoutUpdated += (_, _) => PlaceMain();
            }
            PlaceMain();
        }
        StartZone.HorizontalAlignment = HorizontalAlignment.Left;
        CornerZone.HorizontalAlignment = HorizontalAlignment.Right;
        // Like Windows: the show-desktop sliver sits right at the screen's edge, with no gap after it.
        var sliverLast = CornerZone.Children.Count > 0 && ReferenceEquals(CornerZone.Children[^1], ShowDesktopButton);
        CornerZone.Margin = new Thickness(0, 0, sliverLast ? 0 : 8, 0);
        var columns = Root.ColumnDefinitions.Count;
        Grid.SetColumnSpan(DropLayer, columns);
        Grid.SetColumnSpan(BarGlass, columns);
        Grid.SetColumnSpan(DockPlate, columns);

        UpdateQuickSettingsTooltips();
        UpdateUnread();
        _tooltipDay = default;
        RefreshEditFrames();
    }

    /// <summary>
    /// A bar at a side of the screen: the start part at the top, the corner at the bottom, the programs
    /// in between (in the middle of the bar, or right under the start part).
    /// </summary>
    private void ArrangeDown(UiSettings settings)
    {
        _centreMain = false;
        foreach (var zone in new[] { StartZone, MainZone, CornerZone })
        {
            zone.Orientation = Orientation.Vertical;
            zone.HorizontalAlignment = HorizontalAlignment.Center;
        }
        if (Role == BarRole.Dock)
        {
            // The dock: the programs sit inside its plate, in the middle of the screen's side.
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var pad = Math.Round(Metrics.ButtonHeight * 0.12);
            MainZone.Margin = new Thickness(0, pad, 0, pad);
            MainZone.HorizontalAlignment = HorizontalAlignment.Stretch;
            MainZone.VerticalAlignment = VerticalAlignment.Center;
        }
        else
        {
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            StartZone.Margin = new Thickness(0, 6, 0, 0);
            CornerZone.Margin = new Thickness(0, 0, 0, 8);
            MainZone.Margin = new Thickness(0, 4, 0, 4);
            MainZone.ClipToBounds = true;
            MainZone.VerticalAlignment = settings.AppsAlignment == NewDesk.Core.AppsAlignment.Center ? VerticalAlignment.Center : VerticalAlignment.Top;
            StartZone.VerticalAlignment = VerticalAlignment.Top;
            CornerZone.VerticalAlignment = VerticalAlignment.Bottom;
        }
        foreach (var zone in new UIElement[] { StartZone, MainZone, CornerZone }) Grid.SetColumn(zone, 0);
        if (MainZone.Parent == Root)
        {
            Grid.SetRow(StartZone, 0);
            Grid.SetRow(MainZone, 1);
            Grid.SetRow(CornerZone, 2);
        }
        Grid.SetRowSpan(DropLayer, 3);
        Grid.SetRowSpan(BarGlass, 3);
        Grid.SetRowSpan(DockPlate, 3);
        Grid.SetColumnSpan(DropLayer, 1);
        Grid.SetColumnSpan(BarGlass, 1);
        Grid.SetColumnSpan(DockPlate, 1);
    }

    private bool _partsShaped;

    /// <summary>
    /// A bar at a side is narrow: lists go down instead of across, the tray icons wrap into rows, words
    /// wrap onto lines, and the widgets button and the notifications show their picture without the
    /// headline (it is in the tooltip).
    /// </summary>
    private void ShapeParts()
    {
        if (!IsVertical || _partsShaped) return;
        _partsShaped = true;
        var across = Math.Max(32, Thickness - 8);
        ItemsPanelTemplate Panel(Type type, Orientation orientation)
        {
            var factory = new FrameworkElementFactory(type);
            factory.SetValue(type == typeof(WrapPanel) ? WrapPanel.OrientationProperty : StackPanel.OrientationProperty, orientation);
            if (type == typeof(WrapPanel)) factory.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            return new ItemsPanelTemplate(factory);
        }
        TaskList.ItemsPanel = Panel(typeof(StackPanel), Orientation.Vertical);
        TrayIconsPart.Orientation = Orientation.Vertical;
        foreach (var list in new[] { AppTrayList, IndicatorList })
        {
            list.ItemsPanel = Panel(typeof(WrapPanel), Orientation.Horizontal);
            list.MaxWidth = across;
            list.HorizontalAlignment = HorizontalAlignment.Center;
        }
        foreach (var button in new[] { StartButton, ControlCenterButton, SettingsButton, WidgetsButton, CloseAllButton, FileSearchButton })
            button.Margin = new Thickness(0, 2, 0, 2);
        // The sliver lies across a bar at the side of the screen.
        ShowDesktopButton.Width = double.NaN;
        ShowDesktopButton.Height = 6;
        ShowDesktopButton.Margin = new Thickness(0, 2, 0, 0);
        CustomText.TextWrapping = TextWrapping.Wrap;
        CustomText.TextAlignment = TextAlignment.Center;
        CustomText.FontSize = 11;
        CustomText.MaxWidth = across;
        CustomText.MaxHeight = 60;
        CustomText.Margin = new Thickness(2, 6, 2, 6);
        TickerText.Visibility = Visibility.Collapsed;
        TickerContent.Orientation = Orientation.Vertical;
        TickerIcon.Margin = new Thickness(0);
        TickerCount.Margin = new Thickness(0, 2, 0, 0);
        TickerCount.HorizontalAlignment = HorizontalAlignment.Center;
        NotificationTicker.Height = double.NaN;
        NotificationTicker.Padding = new Thickness(4, 6, 4, 6);
        NotificationTicker.Margin = new Thickness(0, 2, 0, 2);
        WidgetsInfo.Orientation = Orientation.Vertical;
        WeatherGlyph.Margin = new Thickness(0);
        WeatherGlyph.HorizontalAlignment = HorizontalAlignment.Center;
        WeatherLine.HorizontalAlignment = HorizontalAlignment.Center;
        WeatherLine.TextAlignment = TextAlignment.Center;
        LanguageButton.HorizontalAlignment = HorizontalAlignment.Center;
    }

    private bool _centreMain, _centreHooked;
    private double _mainGap;

    /// <summary>Centred programs: as near the middle of the bar as the two ends leave room for.</summary>
    private void PlaceMain()
    {
        if (!_centreMain || Role == BarRole.Dock) return;
        var total = Root.ActualWidth;
        if (total <= 0) return;
        var start = StartZone.ActualWidth + StartZone.Margin.Left + StartZone.Margin.Right;
        var corner = CornerZone.ActualWidth + CornerZone.Margin.Left + CornerZone.Margin.Right;
        MainZone.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var main = MainZone.DesiredSize.Width - MainZone.Margin.Left - MainZone.Margin.Right;
        var room = total - start - corner;
        var left = Math.Clamp((total - main) / 2 - start, Math.Min(_mainGap, Math.Max(0, room - main)), Math.Max(0, room - main));
        if (Math.Abs(MainZone.Margin.Left - left) > 0.5) MainZone.Margin = new Thickness(left, 0, 0, 0);
    }

    private Border BarPill()
    {
        var button = new Border
        {
            Margin = IsVertical ? new Thickness(0, 4, 0, 0) : new Thickness(4, 0, 0, 0),
            Height = IsVertical ? double.NaN : Metrics.PillHeight,
            Width = IsVertical ? Math.Max(32, Thickness - 8) : double.NaN,
            Padding = IsVertical ? new Thickness(2, 8, 2, 8) : Look.PillPadding,
            Background = PillBrush,
            // Material: a true pill (fully round ends), whatever the bar's height.
            CornerRadius = Look.IsMaterial || Role == BarRole.TopBar ? new CornerRadius(Metrics.PillHeight / 2) : Look.BarButtonRadius,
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
        var row = new StackPanel { Orientation = IsVertical ? Orientation.Vertical : Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var item in items)
        {
            var part = Part(item);
            part.Margin = row.Children.Count == 0 ? new Thickness(0)
                : IsVertical ? new Thickness(0, 8, 0, 0) : new Thickness(Look.IsMaterial ? 8 : 10, 0, 0, 0);
            part.HorizontalAlignment = IsVertical ? HorizontalAlignment.Center : part.HorizontalAlignment;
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
        var twoLines = IsVertical || (!Look.IsMaterial && !Look.IsMac && Metrics.ButtonHeight >= 36);
        var lines = new StackPanel
        {
            Orientation = twoLines ? Orientation.Vertical : Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var item in items)
        {
            var text = Part(item);
            text.HorizontalAlignment = IsVertical ? HorizontalAlignment.Center : twoLines ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            if (IsVertical && text is TextBlock line)
            {
                // Narrow: each calendar on its own line, centred, a little smaller.
                line.TextAlignment = TextAlignment.Center;
                line.TextWrapping = TextWrapping.Wrap;
                line.MaxWidth = Math.Max(28, Thickness - 12);
                if (item != NewDesk.Core.BarItem.Time) line.FontSize = 11;
            }
            text.Margin = !twoLines && lines.Children.Count > 0 ? new Thickness(Look.IsMaterial || Look.IsMac ? 10 : 8, 0, 0, 0) : new Thickness(0);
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
        Metrics = BarMetrics.For(Look, height, Role);
        OnPropertyChanged(nameof(Metrics));
        OnPropertyChanged(nameof(WideRadius));
        if (Role == BarRole.Dock)
        {
            SizeDockPlate();
            DockGlass.CornerRadius = DockTint.CornerRadius = new CornerRadius(Math.Round(Metrics.ButtonHeight * 0.3));
        }
        if (IsVertical) DesiredWidth = ThicknessFor(Role, height);
        else DesiredHeight = height;
        UpdatePosition();
        ArrangeItems();
        KeepWorkArea();
    }

    /// <summary>Only the running shell moves the work area (not the self-check or the screenshots).</summary>
    internal static bool ManagesWorkArea;

    private int _workAreaFixes;
    private DateTime _workAreaWindow;

    /// <summary>The space every open bar takes at its edge of its screen, in pixels (none for a bar that hides itself).</summary>
    private static readonly Dictionary<TaskbarWindow, (string Screen, NewDesk.Core.BarEdge Edge, int Pixels, bool Hides)> Reserved = [];

    /// <summary>
    /// Explorer's hidden taskbar keeps its strip at the bottom of the screen. When NewDesk's bar is lower
    /// or higher than that strip, the work area (where maximized windows end) is moved to the bar's edge,
    /// so nothing is hidden behind the bar and no gap is left. Bars at the top or a side take their strip
    /// there the same way; a bar that hides itself takes none (windows use the whole screen, as with
    /// Windows' own setting). Windows does not save this; NewDesk puts the original back when it exits
    /// (and the watchdog does after a crash).
    /// </summary>
    private void KeepWorkArea()
    {
        if (!ManagesWorkArea || Handle == 0 || AllowClose) return;
        var hides = AppBarMode == AppBarMode.AutoHide;
        Reserved[this] = (Screen.DeviceName, Edge, hides ? 0 : (int)Math.Round(Thickness * DpiScale), hides);
        ApplyWorkArea(this);
    }

    /// <summary>A bar closes: its strip is given back, unless NewDesk is closing altogether (it restores the original).</summary>
    private void ReleaseWorkArea()
    {
        if (!Reserved.Remove(this)) return;
        var screen = Screen.DeviceName;
        if (Reserved.FirstOrDefault(r => r.Value.Screen == screen && !r.Key.AllowClose).Key is { } other)
        {
            if (ManagesWorkArea) ApplyWorkArea(other);
        }
        else if (Strips.Remove(screen, out var strips))
        {
            // The last bar on this screen: Windows gets the strips back.
            foreach (var strip in strips.Values) strip.Dispose();
        }
    }

    /// <summary>The strips kept for NewDesk's bars on each screen, one per edge (see <see cref="AppBarReservation"/>).</summary>
    private static readonly Dictionary<string, Dictionary<NewDesk.Core.BarEdge, AppBarReservation>> Strips = [];

    /// <summary>Gives every strip back to Windows (NewDesk is exiting).</summary>
    internal static void ReleaseAllStrips()
    {
        foreach (var strips in Strips.Values)
            foreach (var strip in strips.Values) strip.Dispose();
        Strips.Clear();
    }

    /// <summary>
    /// Sets the work area of one bar's screen from every NewDesk bar open on it. The strips go through
    /// Windows' app bar list, so Windows keeps them (Explorer recalculates the work area from that list
    /// and would undo a work area set directly) and fits maximized windows itself. At the bottom only the
    /// part beyond Explorer's own hidden taskbar strip is added; a bar lower than that strip can only be
    /// had by setting the work area directly, as before. A bar at another edge, or one that hides itself,
    /// has Windows' taskbar hide itself too, so its strip at the bottom is free.
    /// </summary>
    private static void ApplyWorkArea(TaskbarWindow bar)
    {
        var bounds = bar.Screen.Bounds;
        var onScreen = Reserved.Values.Where(r => r.Screen == bar.Screen.DeviceName).ToList();
        int PixelsAt(NewDesk.Core.BarEdge edge) => onScreen.Where(r => r.Edge == edge).Select(r => r.Pixels).DefaultIfEmpty(0).Max();
        var bottomPixels = PixelsAt(NewDesk.Core.BarEdge.Bottom);
        var topPixels = PixelsAt(NewDesk.Core.BarEdge.Top);
        var leftPixels = PixelsAt(NewDesk.Core.BarEdge.Left);
        var rightPixels = PixelsAt(NewDesk.Core.BarEdge.Right);

        if (App.IsOnlyShell)
        {
            // No Explorer to keep a list of bars: NewDesk sets the work area itself, and nothing undoes it.
            var monitorArea = new WorkArea.Rect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
            var shellWanted = monitorArea with
            {
                Left = bounds.Left + leftPixels, Top = bounds.Top + topPixels,
                Right = bounds.Right - rightPixels, Bottom = bounds.Bottom - bottomPixels,
            };
            if (WorkArea.Of(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2) != shellWanted)
                WorkArea.Set(monitorArea, shellWanted);
            return;
        }

        // Windows' own taskbar hides itself while NewDesk's main bar is not a plain bar at the bottom.
        var mainBarElsewhere = Reserved.Any(r => r.Key.Role != BarRole.TopBar && (r.Value.Edge != NewDesk.Core.BarEdge.Bottom || r.Value.Hides));
        ExplorerTaskbar.UseAutoHide(mainBarElsewhere);

        var explorerStrip = ExplorerTaskbar.BottomStripOn(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        var extra = bottomPixels - explorerStrip;

        if (!Strips.TryGetValue(bar.Screen.DeviceName, out var strips))
            Strips[bar.Screen.DeviceName] = strips = [];
        AppBarReservation StripAt(NewDesk.Core.BarEdge edge)
        {
            if (!strips.TryGetValue(edge, out var strip))
                strips[edge] = strip = new AppBarReservation(edge switch
                {
                    NewDesk.Core.BarEdge.Top => AppBars.EdgeTop,
                    NewDesk.Core.BarEdge.Left => AppBars.EdgeLeft,
                    NewDesk.Core.BarEdge.Right => AppBars.EdgeRight,
                    _ => AppBars.EdgeBottom,
                });
            return strip;
        }
        var monitor = (bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);

        // A work area set directly by an earlier version or a lower bar: back to Windows' own first.
        var current = WorkArea.Of(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        if (extra >= 0 && current is { } area && WorkArea.SavedFor(area) is not null) WorkArea.RestoreSaved();

        StripAt(NewDesk.Core.BarEdge.Top).Set(monitor, topPixels);
        StripAt(NewDesk.Core.BarEdge.Bottom).Set(monitor, Math.Max(0, extra));
        if (leftPixels > 0 || strips.ContainsKey(NewDesk.Core.BarEdge.Left)) StripAt(NewDesk.Core.BarEdge.Left).Set(monitor, leftPixels);
        if (rightPixels > 0 || strips.ContainsKey(NewDesk.Core.BarEdge.Right)) StripAt(NewDesk.Core.BarEdge.Right).Set(monitor, rightPixels);
        if (extra >= 0 || explorerStrip == 0) return;

        // Lower than Explorer's strip: move the work area's bottom edge directly (Windows may undo it).
        current = WorkArea.Of(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        if (current is not { } now) return;
        var original = WorkArea.SavedFor(now) ?? now;
        var wanted = now with { Bottom = bounds.Bottom - bottomPixels };
        if (now != wanted) WorkArea.Set(original, wanted);
    }

    protected override nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_SETTINGCHANGE = 0x1A, SPI_SETWORKAREA = 0x2F;
        // Windows' background changed while NewDesk's desktop is off: the glass shows the new picture.
        if (msg == WM_SETTINGCHANGE && wParam == WindowsWallpaper.SettingChanged && Look.Glass && !App.IsDesktopEnabled)
            Dispatcher.BeginInvoke(Glass.UseWindowsPicture, DispatcherPriority.Background);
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
        var at = Along(e.GetPosition(TaskList));
        var inside = at >= 0 && at <= (IsVertical ? TaskList.ActualHeight : TaskList.ActualWidth);
        double EdgeOf(TaskGroup group, bool end)
        {
            if (TaskList.ItemContainerGenerator.ContainerFromItem(group) is not FrameworkElement item) return 0;
            return Along(item.TranslatePoint(end ? new Point(item.ActualWidth, item.ActualHeight) : new Point(0, 0), TaskList));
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
        return (index, Along(TaskList.TranslatePoint(IsVertical ? new Point(0, x) : new Point(x, 0), DropLayer)));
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
            if (IsVertical)
            {
                // A bar at a side: the mark is a short line across it.
                DropMark.Width = Metrics.ButtonHeight - 8;
                DropMark.Height = 3;
                Canvas.SetTop(DropMark, x - 1.5);
                Canvas.SetLeft(DropMark, (Root.ActualWidth - DropMark.Width) / 2);
            }
            else
            {
                DropMark.Height = Metrics.ButtonHeight - 8;
                Canvas.SetLeft(DropMark, x - 1.5);
                Canvas.SetTop(DropMark, (ActualHeight - DropMark.Height) / 2);
            }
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
/// <param name="GlyphSize">Small drawn buttons (the widgets board).</param>
/// <param name="TaskMargin">The space around each program button (none when the user wants them close together).</param>
public sealed record BarMetrics(double ButtonHeight, double TaskButtonWidth, double TaskIconSize, double StartWidth, double StartGlyph, double PillHeight,
    double HighlightSize, CornerRadius HighlightRadius, Thickness IndicatorMargin, double ControlSize, CornerRadius ControlRadius, double TrayWidth,
    double GlyphSize, Thickness TaskMargin)
{
    /// <summary>The sizes for the user's choices (bar height, how close together the programs are).</summary>
    public static BarMetrics For(ShellTheme theme, int height, BarRole role = BarRole.Taskbar) =>
        For(theme, height, role, UiSettings.Current.TaskbarSpacing);

    /// <param name="spacing">0 as Windows, 1 a little closer, 2 as close as they go.</param>
    public static BarMetrics For(ShellTheme theme, int height, BarRole role, int spacing)
    {
        var scale = height / 48.0;
        var k = Math.Clamp(spacing, 0, 2) / 2.0; // 0, ½, 1: how far from "as Windows" to "as close as they go"
        double Between(double normal, double tight) => Math.Round(normal + (tight - normal) * k);
        var side = 2 * (1 - k);
        var taskMargin = new Thickness(side, 0, side, 0);
        if (role == BarRole.Dock)
        {
            // The Mac dock: a plate a little above the screen's edge, large rounded-square icons with a
            // small dot under the running ones, and a rounded square behind the icon on hover.
            var plate = height - Math.Max(4, Math.Round(height * 0.08));
            var icon = Math.Round(plate * 0.72);
            var room = Math.Max(1, Math.Floor((plate - icon) / 2 - theme.IndicatorHeight) / 2);
            var control = Math.Round(icon * 0.7);
            return new BarMetrics(
                ButtonHeight: plate,
                TaskButtonWidth: icon + Between(Math.Round(plate * 0.12), 2),
                TaskIconSize: icon,
                StartWidth: icon + Math.Round(plate * 0.12),
                StartGlyph: icon,
                PillHeight: Math.Round(icon * 0.75),
                HighlightSize: icon + 6,
                HighlightRadius: new CornerRadius(Math.Round((icon + 6) * 0.26)),
                IndicatorMargin: new Thickness(0, 0, 0, room),
                ControlSize: control,
                ControlRadius: new CornerRadius(Math.Round(control * 0.3)),
                TrayWidth: control,
                GlyphSize: Math.Round(icon * 0.5),
                TaskMargin: taskMargin);
        }
        if (role == BarRole.TopBar)
        {
            // The Mac top bar: small items whose highlight is a capsule.
            var item = height - 4;
            return new BarMetrics(
                ButtonHeight: item,
                TaskButtonWidth: Math.Round(height * (1.2 - 0.3 * k)),
                TaskIconSize: Math.Round(height * 0.6),
                StartWidth: height + 8,
                StartGlyph: Math.Max(14, height - 10),
                PillHeight: item,
                HighlightSize: double.NaN,
                HighlightRadius: new CornerRadius(item / 2),
                IndicatorMargin: new Thickness(0),
                ControlSize: item,
                ControlRadius: new CornerRadius(item / 2),
                TrayWidth: height - 2,
                GlyphSize: Math.Max(12, height - 14),
                TaskMargin: taskMargin);
        }
        if (theme.IsMaterial)
        {
            // Android's desktop taskbar: round icons, a slightly larger circle on hover, and the
            // running-app dot below the circle with room to breathe. The buttons use the bar's full
            // height so the dot can sit under the circle while everything stays centred. The round
            // icon nearly fills its circle, with only a thin ring of the highlight around it.
            var circle = Math.Max(22, Math.Round(height * 0.68));
            var icon = Math.Max(16, circle - Math.Max(2, Math.Round(2 * scale)));
            var dotRoom = Math.Max(1, Math.Floor((height - circle) / 2 - theme.IndicatorHeight) / 2);
            return new BarMetrics(
                ButtonHeight: height,
                TaskButtonWidth: Between(Math.Max(circle + 4, Math.Round(theme.TaskButtonWidth * scale)), circle + 2),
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
                TrayWidth: Math.Max(22, Math.Round(height * 0.62)),
                GlyphSize: Math.Round(18 * Math.Min(scale, 1.3)),
                TaskMargin: taskMargin);
        }
        var button = Math.Max(24, height - 8);
        var taskIcon = Math.Max(16, Math.Round(theme.TaskIconSize * scale));
        return new BarMetrics(
            ButtonHeight: button,
            TaskButtonWidth: Between(Math.Max(30, Math.Round(theme.TaskButtonWidth * scale)), Math.Max(26, taskIcon + 10)),
            TaskIconSize: taskIcon,
            StartWidth: Math.Max(30, Math.Round(44 * scale)),
            StartGlyph: Math.Round(20 * Math.Min(scale, 1.3)),
            PillHeight: Math.Min(button, Math.Round(theme.PillHeight * scale)),
            HighlightSize: double.NaN,
            HighlightRadius: theme.BarButtonRadius,
            IndicatorMargin: new Thickness(0, 0, 0, 2),
            ControlSize: button,
            ControlRadius: theme.BarButtonRadius,
            TrayWidth: 28,
            GlyphSize: Math.Round(18 * Math.Min(scale, 1.3)),
            TaskMargin: taskMargin);
    }
}
