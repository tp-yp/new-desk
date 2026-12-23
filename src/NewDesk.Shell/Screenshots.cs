using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rectangle = System.Windows.Shapes.Rectangle;
using System.Windows.Threading;
using ManagedShell;
using ManagedShell.AppBar;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// CI only (--screenshots &lt;folder&gt;): shows every NewDesk window in every look, light and dark,
/// and saves a picture of each, so the design can be checked without a Windows PC. Nothing is
/// hidden or changed on the machine; the watchdog is not started.
/// </summary>
internal static class Screenshots
{
    public static int Run(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var config = ShellManager.DefaultShellConfig;
            config.EnableTrayService = false;
            config.TaskIconSize = ManagedShell.Common.Enums.IconSize.Large;
            using var shell = new ShellManager(config);
            using var network = new NetworkStatus(Dispatcher.CurrentDispatcher);
            using var status = new SystemStatus(Dispatcher.CurrentDispatcher);
            var catalog = new AppCatalog(Dispatcher.CurrentDispatcher);
            catalog.Refresh();
            Pump(() => catalog.IsLoaded, TimeSpan.FromSeconds(30));
            Pump(() => false, TimeSpan.FromSeconds(2)); // icons

            Icons(Path.Combine(folder, "icons.png"));
            DesktopIcons(Path.Combine(folder, "desktop-checkboxes.png"));
            // A known "desktop picture" for the Mac look's glass, so the pictures show what it does.
            var picture = new LinearGradientBrush(
                [new GradientStop(Color.FromRgb(0x2E, 0x6F, 0xE8), 0), new GradientStop(Color.FromRgb(0xB9, 0x5C, 0xE0), 0.45),
                 new GradientStop(Color.FromRgb(0xF2, 0x9B, 0x52), 0.8), new GradientStop(Color.FromRgb(0x3C, 0xC4, 0xA8), 1)],
                new Point(0, 0), new Point(1, 1));
            picture.Freeze();
            Glass.UseBrush(picture);
            UiSettings.Current.Style = ShellStyle.Mac; // only in memory: the Mac look's own layout below
            foreach (var light in new[] { true, false })
                MacBars(shell, network, status, folder, light, picture);
            // The same glass on the other looks' taskbars, at the usual level and at a very clear one.
            foreach (var style in new[] { ShellStyle.Windows11, ShellStyle.Material })
            foreach (var light in new[] { true, false })
            foreach (var level in new[] { ShellTheme.DefaultTransparencyLevel, 80 })
            {
                UiSettings.Current.Style = style;
                Theme.Use(new ShellTheme(style, light, null, transparency: true, level));
                status.ApplyTheme();
                var glassBar = new TaskbarWindow(shell, network, status, AppBarScreen.FromPrimaryScreen(), "Ctrl+Alt+Shift+F12");
                glassBar.Show();
                SaveOver(glassBar, picture, Path.Combine(folder, $"{(style == ShellStyle.Material ? "material" : "win11")}-{(light ? "light" : "dark")}-taskbar-glass{level}.png"));
                glassBar.AllowClose = true;
                glassBar.Close();
            }
            UiSettings.Current.Style = ShellStyle.Windows11;

            foreach (var style in new[] { ShellStyle.Windows11, ShellStyle.Material, ShellStyle.Mac })
            foreach (var light in new[] { true, false })
            {
                Theme.Use(new ShellTheme(style, light, null, transparency: false));
                UiSettings.Current.Style = style;
                status.ApplyTheme();
                var tag = $"{style switch { ShellStyle.Material => "material", ShellStyle.Mac => "mac", _ => "win11" }}-{(light ? "light" : "dark")}";
                // The Mac look's bars were taken above, with their glass.
                if (style != ShellStyle.Mac)
                {
                    var bar = new TaskbarWindow(shell, network, status, AppBarScreen.FromPrimaryScreen(), "Ctrl+Alt+Shift+F12");
                    bar.Show();
                    Save(bar, Path.Combine(folder, $"{tag}-taskbar.png"));
                    var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
                    var sampleGroup = new NewDesk.Core.LaunchGroup { Name = "a", Items = [new(Path.Combine(system, "notepad.exe"), null, null, "n"), new("https://example.org/", null, null, "e")] };
                    LaunchGroups.UseSamples([sampleGroup]);
                    bar.ShowProgressSamples([NewDesk.Core.LaunchGroupList.PinFor(sampleGroup), .. new[] { "notepad.exe", "cmd.exe", "mspaint.exe", "taskmgr.exe" }
                        .Select(f => new NewDesk.Core.PinnedApp(Path.Combine(system, f), null, null, f))]);
                    Save(bar, Path.Combine(folder, $"{tag}-taskbar-progress.png"));
                    bar.AllowClose = true;
                    bar.Close();
                }
                DesktopExtras(Path.Combine(folder, $"{tag}-desktop-widgets.png"), picture);
                if (style == ShellStyle.Windows11 && light) WebOnCanvas(Path.Combine(folder, "web-widget-check.png"), picture);
                Switcher(Path.Combine(folder, $"{tag}-alttab.png"), picture);
                ShellGaps(folder, tag, picture);
                if (style != ShellStyle.Mac)
                {

                    // The taskbar choices from settings: icons at the side, a low bar, both dates,
                    // the clock moved next to the apps and the volume apart from the network.
                    var saved = (UiSettings.Current.AppsAlignment, UiSettings.Current.TaskbarHeight, UiSettings.Current.TaskbarDate, UiSettings.Current.TaskbarItems,
                                 UiSettings.Current.TaskbarSpacing, UiSettings.Current.TaskbarText);
                    var layout = NewDesk.Core.TaskbarLayout.MoveToZone(NewDesk.Core.TaskbarLayout.Default, NewDesk.Core.BarItem.Time, NewDesk.Core.BarZone.Main);
                    layout = NewDesk.Core.TaskbarLayout.Move(layout, NewDesk.Core.BarItem.Language, +1);
                    layout = NewDesk.Core.TaskbarLayout.SetVisible(layout, NewDesk.Core.BarItem.TrayArrow, false);
                    foreach (var (height, name) in new[] { (32, "low"), (64, "tall") })
                    {
                        UiSettings.Current.AppsAlignment = NewDesk.Core.AppsAlignment.Start;
                        UiSettings.Current.TaskbarHeight = height;
                        UiSettings.Current.TaskbarDate = NewDesk.Core.BarDateMode.Both;
                        UiSettings.Current.TaskbarItems = height == 32 ? layout : null;
                        var custom = new TaskbarWindow(shell, network, status, AppBarScreen.FromPrimaryScreen(), "Ctrl+Alt+Shift+F12");
                        custom.Show();
                        Save(custom, Path.Combine(folder, $"{tag}-taskbar-{name}.png"));
                        custom.AllowClose = true;
                        custom.Close();
                    }

                    // Three parts, centred: the user's own text at the start, new notifications in short
                    // in the corner, and the programs close together.
                    OnlineFeeds.UseSamplesForScreenshot(true);
                    UiSettings.Current.TaskbarSpacing = 2;
                    UiSettings.Current.TaskbarText = Strings.SampleBarText;
                    UiSettings.Current.TaskbarItems = NewDesk.Core.TaskbarLayout.SetVisible(NewDesk.Core.TaskbarLayout.Default, NewDesk.Core.BarItem.CustomText, true);
                    NotificationCenter.ShowSamplesForScreenshot();
                    var parts = new TaskbarWindow(shell, network, status, AppBarScreen.FromPrimaryScreen(), "Ctrl+Alt+Shift+F12");
                    parts.Show();
                    Save(parts, Path.Combine(folder, $"{tag}-taskbar-parts.png"));
                    parts.AllowClose = true;
                    parts.Close();

                    // The same bar at the left and right edges of the screen (top to bottom), both dates.
                    UiSettings.Current.TaskbarDate = NewDesk.Core.BarDateMode.Both;
                    foreach (var edge in new[] { NewDesk.Core.BarEdge.Left, NewDesk.Core.BarEdge.Right })
                    {
                        UiSettings.Current.TaskbarEdge = edge;
                        var side = new TaskbarWindow(shell, network, status, AppBarScreen.FromPrimaryScreen(), "Ctrl+Alt+Shift+F12");
                        side.Show();
                        Save(side, Path.Combine(folder, $"{tag}-taskbar-{edge.ToString().ToLowerInvariant()}.png"));
                        side.AllowClose = true;
                        side.Close();
                    }
                    UiSettings.Current.TaskbarEdge = NewDesk.Core.BarEdge.Bottom;

                    // A bar that hides itself (it slides out of view half a second after it opens, unless the pointer is on it).
                    UiSettings.Current.BarAutoHide = true;
                    var hiding = new TaskbarWindow(shell, network, status, AppBarScreen.FromPrimaryScreen(), "Ctrl+Alt+Shift+F12");
                    hiding.Show();
                    Save(hiding, Path.Combine(folder, $"{tag}-taskbar-autohide.png"));
                    hiding.AllowClose = true;
                    hiding.Close();
                    UiSettings.Current.BarAutoHide = false;
                    NotificationCenter.MarkRead();
                    OnlineFeeds.UseSamplesForScreenshot(false);
                    (UiSettings.Current.AppsAlignment, UiSettings.Current.TaskbarHeight, UiSettings.Current.TaskbarDate, UiSettings.Current.TaskbarItems,
                     UiSettings.Current.TaskbarSpacing, UiSettings.Current.TaskbarText) = saved;
                }

                var start = new StartMenuWindow(catalog) { ShowActivated = false, Left = 0, Top = 0 };
                start.Width = style != ShellStyle.Windows11 ? 5 * start.Drawer.TileWidth + 62 : 660;
                start.Height = style != ShellStyle.Windows11 ? 740 : 730;
                start.PrepareForScreenshot();
                start.Show();
                Save(start, Path.Combine(folder, $"{tag}-start.png"));
                if (style == ShellStyle.Windows11)
                {
                    start.ScrollToAllAppsForScreenshot();
                    Save(start, Path.Combine(folder, $"{tag}-start-all.png"));
                    start.AllowClose = true;
                    start.Close();
                    // All apps as a grid of icons, as the setting shows them.
                    UiSettings.Current.StartAllAppsGrid = true;
                    start = new StartMenuWindow(catalog) { ShowActivated = false, Left = 0, Top = 0, Width = 660, Height = 730 };
                    start.PrepareForScreenshot();
                    start.Show();
                    start.ScrollToAllAppsForScreenshot();
                    Save(start, Path.Combine(folder, $"{tag}-start-all-grid.png"));
                    UiSettings.Current.StartAllAppsGrid = false;
                }
                if (style != ShellStyle.Windows11 && start.OpenFirstFolderForScreenshot() is { } sheet)
                {
                    Pump(() => false, TimeSpan.FromMilliseconds(1500));
                    sheet.UpdateLayout();
                    Write(sheet, (int)Math.Ceiling(Math.Max(1, sheet.ActualWidth)), (int)Math.Ceiling(Math.Max(1, sheet.ActualHeight)), Path.Combine(folder, $"{tag}-start-folder.png"));
                }
                start.AllowClose = true;
                start.Close();

                // The drawer's own choices: more columns, small icons, no names.
                if (style == ShellStyle.Material)
                {
                    var drawerSaved = (UiSettings.Current.DrawerColumns, UiSettings.Current.DrawerIconSize, UiSettings.Current.DrawerLabels);
                    (UiSettings.Current.DrawerColumns, UiSettings.Current.DrawerIconSize, UiSettings.Current.DrawerLabels) = (7, 40, false);
                    var compact = new StartMenuWindow(catalog) { ShowActivated = false, Left = 0, Top = 0 };
                    compact.Width = 7 * compact.Drawer.TileWidth + 62;
                    compact.Height = 600;
                    compact.PrepareForScreenshot();
                    compact.Show();
                    Save(compact, Path.Combine(folder, $"{tag}-start-compact.png"));
                    compact.AllowClose = true;
                    compact.Close();
                    (UiSettings.Current.DrawerColumns, UiSettings.Current.DrawerIconSize, UiSettings.Current.DrawerLabels) = drawerSaved;
                }

                NotificationCenter.ShowSamplesForScreenshot();
                OnlineFeeds.UseSamplesForScreenshot(true);
                foreach (var panel in new PanelWindow[] { new QuickSettingsPanel(status, network), new CalendarPanel(), new WidgetsPanel(status) })
                {
                    panel.ShowForScreenshot();
                    Save(panel, Path.Combine(folder, $"{tag}-{panel.Kind.ToString().ToLowerInvariant()}.png"));
                    if (panel is QuickSettingsPanel quick)
                    {
                        quick.ShowDevicesForScreenshot();
                        Save(panel, Path.Combine(folder, $"{tag}-sound-devices.png"));
                    }
                    panel.AllowClose = true;
                    panel.Close();
                }
                // The board widened to eight columns: its parts side by side.
                var columnsSaved = UiSettings.Current.WidgetsBoardColumns;
                UiSettings.Current.WidgetsBoardColumns = 8;
                var wide = new WidgetsPanel(status);
                wide.ShowForScreenshot();
                Save(wide, Path.Combine(folder, $"{tag}-widgets-wide.png"));
                wide.AllowClose = true;
                wide.Close();
                UiSettings.Current.WidgetsBoardColumns = columnsSaved;
                NotificationCenter.MarkRead();
                OnlineFeeds.UseSamplesForScreenshot(false);

                var settings = new SettingsWindow { ShowActivated = false, Left = 0, Top = 0, Height = 2000 };
                settings.Show();
                Save(settings, Path.Combine(folder, $"{tag}-settings.png"));
                // Each of the other tabs at the side.
                for (var tab = 1; tab < settings.TabCount; tab++)
                {
                    settings.ShowTab(tab);
                    Save(settings, Path.Combine(folder, $"{tag}-settings{tab + 1}.png"));
                }
                settings.Close();

                var guide = new GuideWindow { ShowActivated = false, Left = 0, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual };
                guide.Show();
                Save(guide, Path.Combine(folder, $"{tag}-guide.png"));
                guide.Show(8);
                Save(guide, Path.Combine(folder, $"{tag}-guide2.png"));
                guide.Close();
            }
            UiSettings.Current.Style = ShellStyle.Windows11;
            Log.Write($"Screenshots saved to {Path.GetFullPath(folder)}.");
            return 0;
        }
        catch (Exception ex)
        {
            Log.Write($"Screenshots FAILED: {ex}");
            return 1;
        }
    }

    /// <summary>
    /// The Mac look's two bars with glass, over the known picture (as they sit on the desktop): the usual
    /// layout, then one the user changed (clock moved left, NewDesk's menu hidden, a lower dock).
    /// </summary>
    private static void MacBars(ShellManager shell, NetworkStatus network, SystemStatus status, string folder, bool light, Brush picture)
    {
        Theme.Use(new ShellTheme(ShellStyle.Mac, light, null, transparency: true));
        status.ApplyTheme();
        var tag = $"mac-{(light ? "light" : "dark")}";
        var saved = (UiSettings.Current.MacTaskbarItems, UiSettings.Current.DockHeight, UiSettings.Current.TopBarHeight);
        // The dock at the left side of the screen.
        UiSettings.Current.DockEdge = NewDesk.Core.BarEdge.Left;
        var sideDock = new TaskbarWindow(shell, network, status, AppBarScreen.FromPrimaryScreen(), "Ctrl+Alt+Shift+F12", BarRole.Dock);
        sideDock.Show();
        SaveOver(sideDock, picture, Path.Combine(folder, $"{tag}-dock-left.png"));
        sideDock.AllowClose = true;
        sideDock.Close();
        UiSettings.Current.DockEdge = NewDesk.Core.BarEdge.Bottom;
        foreach (var custom in new[] { false, true })
        {
            if (custom)
            {
                var layout = NewDesk.Core.TaskbarLayout.MoveToZone(NewDesk.Core.TaskbarLayout.MacDefault, NewDesk.Core.BarItem.Time, NewDesk.Core.BarZone.TopLeft);
                layout = NewDesk.Core.TaskbarLayout.SetVisible(layout, NewDesk.Core.BarItem.Settings, false);
                layout = NewDesk.Core.TaskbarLayout.MoveToZone(layout, NewDesk.Core.BarItem.Volume, NewDesk.Core.BarZone.Main);
                UiSettings.Current.MacTaskbarItems = layout;
                UiSettings.Current.DockHeight = 56;
                UiSettings.Current.TopBarHeight = 26;
            }
            foreach (var role in new[] { BarRole.Dock, BarRole.TopBar })
            {
                var bar = new TaskbarWindow(shell, network, status, AppBarScreen.FromPrimaryScreen(), "Ctrl+Alt+Shift+F12", role);
                bar.Show();
                SaveOver(bar, picture, Path.Combine(folder, $"{tag}-{(role == BarRole.Dock ? "dock" : "topbar")}{(custom ? "-custom" : "")}.png"));
                bar.AllowClose = true;
                bar.Close();
            }
        }
        (UiSettings.Current.MacTaskbarItems, UiSettings.Current.DockHeight, UiSettings.Current.TopBarHeight) = saved;
    }

    /// <summary>A see-through window drawn over the part of the screen's picture it covers.</summary>
    private static void SaveOver(Window window, Brush picture, string file)
    {
        Pump(() => false, TimeSpan.FromMilliseconds(1500));
        window.UpdateLayout();
        var width = (int)Math.Ceiling(Math.Max(1, window.ActualWidth));
        var height = (int)Math.Ceiling(Math.Max(1, window.ActualHeight));
        var screen = new Rectangle { Width = SystemParameters.PrimaryScreenWidth, Height = SystemParameters.PrimaryScreenHeight, Fill = picture };
        var canvas = new Canvas { Width = width, Height = height, ClipToBounds = true };
        Canvas.SetLeft(screen, -window.Left);
        Canvas.SetTop(screen, -window.Top);
        canvas.Children.Add(screen);
        canvas.Measure(new Size(width, height));
        canvas.Arrange(new Rect(0, 0, width, height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(canvas);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(file)) encoder.Save(stream);
        Log.Write($"Screenshot {Path.GetFileName(file)} ({width}x{height}).");
    }

    /// <summary>The status icons at a large size, both looks, a few levels.</summary>
    private static void Icons(string file)
    {
        var rows = new StackPanel { Background = Brushes.White, FlowDirection = FlowDirection.LeftToRight };
        foreach (var filled in new[] { false, true })
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8) };
            void Add(StatusIconKind kind, int level, bool muted = false, bool charging = false, Brush? accent = null) =>
                row.Children.Add(new StatusIcon { Kind = kind, Level = level, Muted = muted, Charging = charging, Accent = accent, Filled = filled, Width = 48, Height = 48, Margin = new Thickness(6), Foreground = Brushes.Black });
            for (var i = 1; i <= 4; i++) Add(StatusIconKind.Wifi, i);
            Add(StatusIconKind.NoNetwork, 0);
            row.Children.Add(new StatusIcon { Kind = StatusIconKind.Wifi, Level = 4, NoInternet = true, Filled = filled, Width = 48, Height = 48, Margin = new Thickness(6), Foreground = Brushes.Black });
            row.Children.Add(new StatusIcon { Kind = StatusIconKind.Wired, NoInternet = !filled, Filled = filled, Width = 48, Height = 48, Margin = new Thickness(6), Foreground = Brushes.Black });
            for (var i = 0; i <= 3; i++) Add(StatusIconKind.Volume, i);
            Add(StatusIconKind.Volume, 2, muted: true);
            Add(StatusIconKind.Battery, 15, accent: Brushes.OrangeRed);
            Add(StatusIconKind.Battery, 60);
            Add(StatusIconKind.Battery, 80, charging: true, accent: Brushes.Green);
            rows.Children.Add(row);
        }
        rows.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        rows.Arrange(new Rect(rows.DesiredSize));
        Write(rows, (int)rows.DesiredSize.Width, (int)rows.DesiredSize.Height, file);
    }

    /// <summary>A sample item for the desktop icon picture.</summary>
    private sealed record SampleIcon(string DisplayName, ImageSource? ExtraLargeIcon);

    /// <summary>Desktop icons with check boxes on: the second is selected (its box is checked).</summary>
    private static void DesktopIcons(string file)
    {
        var desktop = new DesktopWindow(DesktopWindow.LoadSet()) { AllowClose = true };
        try
        {
            var list = new ListBox
            {
                ItemContainerStyle = (Style)desktop.FindResource("IconItem"),
                ItemTemplate = (DataTemplate)desktop.FindResource("IconTemplate"),
                SelectionMode = SelectionMode.Extended,
                Background = new SolidColorBrush(Color.FromRgb(0x2D, 0x4F, 0x7C)),
                Tag = "checks",
                ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel))),
                ItemsSource = new[] { new SampleIcon("Report.docx", null), new SampleIcon("Photos", null), new SampleIcon("Notes.txt", null) },
            };
            var window = new Window { Content = list, Width = 320, Height = 160, WindowStyle = WindowStyle.None, ShowActivated = false, Left = 0, Top = 0 };
            window.Show();
            list.SelectedIndex = 1;
            Save(window, file);
            window.Close();
        }
        finally { desktop.Close(); }
    }

    /// <summary>The desktop's widgets (small and large) and a folder tile, over the test picture.</summary>
    private static void DesktopExtras(string file, Brush picture)
    {
        var rtl = System.Globalization.CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft;
        var wrap = new WrapPanel { Margin = new Thickness(16), FlowDirection = FlowDirection.LeftToRight };
        Thickness gap = new(8);
        foreach (var kind in WidgetViews.Offered)
        {
            var card = DesktopWindow.WidgetCard(new NewDesk.Core.PlacedWidget { Kind = kind }, () => { }, rtl);
            card.Margin = gap;
            card.VerticalAlignment = VerticalAlignment.Top;
            wrap.Children.Add(card);
        }
        foreach (var kind in new[] { NewDesk.Core.WidgetKind.Clock, NewDesk.Core.WidgetKind.Reminders, NewDesk.Core.WidgetKind.Timer })
        {
            var card = DesktopWindow.WidgetCard(new NewDesk.Core.PlacedWidget { Kind = kind, Size = NewDesk.Core.WidgetSize.Large }, () => { }, rtl);
            card.Margin = gap;
            card.VerticalAlignment = VerticalAlignment.Top;
            wrap.Children.Add(card);
        }
        // Cards resized by dragging: a clock in one cell, a timer in 2×1, headlines and a note made tall.
        foreach (var (kind, w, h) in new[] { (NewDesk.Core.WidgetKind.Clock, 96.0, 96.0), (NewDesk.Core.WidgetKind.Timer, 204.0, 96.0),
            (NewDesk.Core.WidgetKind.Headlines, 312.0, 420.0), (NewDesk.Core.WidgetKind.Notes, 204.0, 312.0), (NewDesk.Core.WidgetKind.Weather, 204.0, 204.0) })
        {
            var card = DesktopWindow.WidgetCard(new NewDesk.Core.PlacedWidget { Kind = kind, Width = w, Height = h }, () => { }, rtl);
            card.Margin = gap;
            card.VerticalAlignment = VerticalAlignment.Top;
            wrap.Children.Add(card);
        }
        // A folder tile made of Windows' stock icons (program icons arrive later than a screenshot waits).
        var stock = new[] { System.Drawing.SystemIcons.Application, System.Drawing.SystemIcons.Information, System.Drawing.SystemIcons.Shield, System.Drawing.SystemIcons.Warning }
            .Select(i => (ImageSource)System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(i.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions())).ToList();
        var tile = new GroupTile(new NewDesk.Core.DesktopGroup { Name = Strings.GroupDefaultName });
        tile.Draw(stock.Concat(stock).Concat(stock));
        var tileView = new StackPanel { Width = 76, Margin = new Thickness(16) };
        tileView.Children.Add(new Image { Source = tile.ExtraLargeIcon, Width = 48, Height = 48 });
        tileView.Children.Add(new TextBlock { Text = tile.DisplayName, Foreground = Brushes.White, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
        wrap.Children.Add(tileView);
        var window = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
            Left = 0, Top = 0, Width = 1180, SizeToContent = SizeToContent.Height, Background = picture, Content = wrap,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
        };
        OnlineFeeds.UseSamplesForScreenshot(true);
        window.Show();
        Save(window, file);
        window.Close();
        OnlineFeeds.UseSamplesForScreenshot(false);
    }

    /// <summary>
    /// A website widget and a clock on a canvas, as the desktop holds them, sized the way adding one does:
    /// first at its own size, then snapped to whole cells. Logs the sizes, to catch a card that grows wild.
    /// </summary>
    private static void WebOnCanvas(string file, Brush picture)
    {
        void Note(string line)
        {
            Log.Write(line);
            File.AppendAllText(Path.Combine(Path.GetDirectoryName(file)!, "web-check.txt"), line + Environment.NewLine);
        }
        var rtl = System.Globalization.CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft;
        var canvas = new Canvas { Width = 1200, Height = 800, Background = picture };
        var widgets = new[]
        {
            new NewDesk.Core.PlacedWidget { Kind = NewDesk.Core.WidgetKind.Web, Size = NewDesk.Core.WidgetSize.Large, Url = "https://example.com/" },
            new NewDesk.Core.PlacedWidget { Kind = NewDesk.Core.WidgetKind.Clock },
        };
        var cards = new List<Border>();
        var x = 20.0;
        foreach (var w in widgets)
        {
            var card = DesktopWindow.WidgetCard(w, () => { }, rtl);
            Canvas.SetLeft(card, x);
            Canvas.SetTop(card, 20);
            x += 420;
            canvas.Children.Add(card);
            cards.Add(card);
        }
        var window = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
            Left = 0, Top = 0, SizeToContent = SizeToContent.WidthAndHeight, Content = canvas,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
        };
        window.Show();
        var started = DateTime.UtcNow;
        Pump(() => false, TimeSpan.FromSeconds(6));
        Note($"WebCheck: pumped 6 s in {(DateTime.UtcNow - started).TotalSeconds:0.0} s.");
        foreach (var c in cards) Note($"WebCheck: {((NewDesk.Core.PlacedWidget)c.Tag).Kind} at its own size {c.ActualWidth:0}x{c.ActualHeight:0}.");
        var grid = new NewDesk.Core.WidgetGrid();
        for (var i = 0; i < cards.Count; i++)
        {
            widgets[i].Width = grid.SnapLength(cards[i].ActualWidth, 1200);
            widgets[i].Height = grid.SnapLength(cards[i].ActualHeight, 800);
            cards[i].Width = widgets[i].Width!.Value;
            cards[i].Height = widgets[i].Height!.Value;
        }
        started = DateTime.UtcNow;
        Pump(() => false, TimeSpan.FromSeconds(6));
        Note($"WebCheck: pumped 6 s in {(DateTime.UtcNow - started).TotalSeconds:0.0} s after snapping.");
        foreach (var c in cards) Note($"WebCheck: {((NewDesk.Core.PlacedWidget)c.Tag).Kind} snapped {c.ActualWidth:0}x{c.ActualHeight:0}.");
        Save(window, file);
        window.Close();
    }

    /// <summary>Alt+Tab's look, with program icons in place of the live pictures (those need real windows).</summary>
    private static void Switcher(string file, Brush picture)
    {
        var stock = new[] { (System.Drawing.SystemIcons.Application, "מסמך - Word"), (System.Drawing.SystemIcons.Information, "סייר הקבצים"), (System.Drawing.SystemIcons.Shield, "הגדרות") };
        var cards = new WrapPanel { Orientation = Orientation.Horizontal };
        var looks = new List<WindowSwitcher.CardLook>();
        foreach (var (icon, title) in stock)
        {
            var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var look = WindowSwitcher.BuildCard(title, image, 230, 140, false, () => { });
            looks.Add(look);
            cards.Children.Add(look.Card);
        }
        for (var i = 0; i < looks.Count; i++) WindowSwitcher.Mark(looks[i], i == 1);
        var window = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
            Left = 0, Top = 0, SizeToContent = SizeToContent.WidthAndHeight, Background = picture, FlowDirection = FlowDirection.RightToLeft,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            Content = new Border { Padding = new Thickness(40), Child = WindowSwitcher.BuildPanel(cards) },
        };
        window.Show();
        Save(window, file);
        window.Close();
    }

    /// <summary>The clipboard history (both tabs), the volume and brightness indicator, and the virtual desktops' row and indicator.</summary>
    private static void ShellGaps(string folder, string tag, Brush picture)
    {
        DailyTools(folder, tag, picture);
        var history = new NewDesk.Core.ClipHistory();
        var now = DateTimeOffset.Now;
        NewDesk.Core.ClipItem Text(string text, int minutesAgo) => new()
        {
            Kind = NewDesk.Core.ClipKind.Text, Text = text, Hash = NewDesk.Core.ClipHistory.HashOf(text), Copied = now.AddMinutes(-minutesAgo),
        };
        var address = history.Add(Text("רחוב הרב קוק 12, ירושלים", 60 * 30)).Top;
        var phone = history.Add(Text("052-1234567", 60 * 26)).Top;
        history.Add(new NewDesk.Core.ClipItem
        {
            Kind = NewDesk.Core.ClipKind.Files, Text = @"C:\Users\me\Documents\דוח שנתי.docx" + "\n" + @"C:\Users\me\Pictures\תמונה.jpg",
            Hash = "files-sample", Copied = now.AddMinutes(-90),
        });
        var gradient = new RenderTargetBitmap(320, 180, 96, 96, PixelFormats.Pbgra32);
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen()) dc.DrawRectangle(picture, null, new Rect(0, 0, 320, 180));
        gradient.Render(drawing);
        if (ClipboardService.SaveImage(gradient, now.AddMinutes(-12), "screenshot") is { } shot) history.Add(shot);
        history.Add(Text("NewDesk keeps what you copy, also after a restart.", 3));
        history.Add(Text("שלום! זה טקסט שהועתק עכשיו.", 0));
        history.SetPinned(address.Id, true);
        history.SetPinned(phone.Id, true);

        var service = new ClipboardService(Dispatcher.CurrentDispatcher, history);
        foreach (var pinned in new[] { false, true })
        {
            var panel = new ClipboardPanel(service);
            panel.ShowForScreenshot(pinned);
            Save(panel, Path.Combine(folder, $"{tag}-clipboard{(pinned ? "-pinned" : "")}.png"));
            panel.Close();
        }
        service.Dispose();

        var level = new LevelPopup();
        level.ShowLevel(0.64f, false);
        level.Left = 0;
        level.Top = 0;
        Save(level, Path.Combine(folder, $"{tag}-osd-volume.png"));
        level.ShowBrightness(40);
        level.Left = 0;
        level.Top = 0;
        Save(level, Path.Combine(folder, $"{tag}-osd-brightness.png"));
        level.Close();

        var desktops = new VirtualDesktops(() => []);
        while (desktops.Count < 3) desktops.Add();
        var strip = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
            Left = 0, Top = 0, SizeToContent = SizeToContent.WidthAndHeight, Background = picture, FlowDirection = FlowDirection.RightToLeft,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            Content = new Border { Padding = new Thickness(40), Child = WindowSwitcher.BuildPanel(desktops.BuildStrip(() => { })) },
        };
        strip.Show();
        Save(strip, Path.Combine(folder, $"{tag}-virtual-desktops.png"));
        strip.Close();
        var indicator = new DesktopPopup();
        indicator.ShowDesktop(desktops.NameOf(1), 1, desktops.Count);
        indicator.Left = 0;
        indicator.Top = 0;
        Save(indicator, Path.Combine(folder, $"{tag}-desktop-indicator.png"));
        indicator.Close();
    }

    /// <summary>The launch groups' windows, and a snip being marked (with the picture that comes out of it).</summary>
    private static void DailyTools(string folder, string tag, Brush picture)
    {
        var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe");
        var group = new NewDesk.Core.LaunchGroup
        {
            Name = "תחילת יום",
            Items = [.. new[] { notepad, Environment.GetFolderPath(Environment.SpecialFolder.Windows) }.Select(NewDesk.Platform.WindowsPins.ForPath).OfType<NewDesk.Core.PinnedApp>(),
                new("https://example.org/", null, null, "example.org")],
        };
        LaunchGroups.UseSamples([group, new NewDesk.Core.LaunchGroup { Name = "קבוצה ריקה" }]);
        var edit = new LaunchGroupWindow(group) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        edit.Show();
        Save(edit, Path.Combine(folder, $"{tag}-launch-group.png"));
        edit.Close();

        var screen = new RenderTargetBitmap(1100, 640, 96, 96, PixelFormats.Pbgra32);
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            dc.DrawRectangle(picture, null, new Rect(0, 0, 1100, 640));
            dc.DrawRectangle(Brushes.White, null, new Rect(200, 120, 700, 340));
            for (var i = 0; i < 9; i++)
                dc.DrawText(new FormattedText("052-1234567  account 12-345-678901  rechov 12", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 20, Brushes.Black, 1), new Point(230, 135 + i * 35));
        }
        screen.Render(drawing);
        screen.Freeze();
        var snip = SnipWindow.Sample(screen, new Rect(210, 130, 680, 320));
        Save(snip, Path.Combine(folder, $"{tag}-snip-marks.png"));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(snip.Marked()));
        using (var stream = File.Create(Path.Combine(folder, $"{tag}-snip-marked.png"))) encoder.Save(stream);
        snip.Close();
    }

    private static void Save(Window window, string file)
    {
        Pump(() => false, TimeSpan.FromMilliseconds(1500));
        window.UpdateLayout();
        var width = (int)Math.Ceiling(Math.Max(1, window.ActualWidth));
        var height = (int)Math.Ceiling(Math.Max(1, window.ActualHeight));
        Write(window, width, height, file);
        Log.Write($"Screenshot {Path.GetFileName(file)} ({width}x{height}).");
    }

    private static void Write(Visual visual, int width, int height, string file)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(file);
        encoder.Save(stream);
    }

    /// <summary>Lets WPF run (layout, loading, timers) until the condition holds or the time is up.</summary>
    private static void Pump(Func<bool> done, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (!done() && DateTime.UtcNow < until)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(20);
        }
    }
}
