using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
            foreach (var style in new[] { ShellStyle.Windows11, ShellStyle.Material })
            foreach (var light in new[] { true, false })
            {
                Theme.Use(new ShellTheme(style, light, null, transparency: false));
                status.ApplyTheme();
                var tag = $"{(style == ShellStyle.Material ? "material" : "win11")}-{(light ? "light" : "dark")}";

                var bar = new TaskbarWindow(shell, network, status, AppBarScreen.FromPrimaryScreen(), "Ctrl+Alt+Shift+F12");
                bar.Show();
                Save(bar, Path.Combine(folder, $"{tag}-taskbar.png"));
                bar.AllowClose = true;
                bar.Close();

                // The taskbar choices from settings: icons at the side, a low bar, both dates,
                // the clock moved next to the apps and the volume apart from the network.
                var saved = (UiSettings.Current.AppsAlignment, UiSettings.Current.TaskbarHeight, UiSettings.Current.TaskbarDate, UiSettings.Current.TaskbarItems);
                var layout = NewDesk.Core.TaskbarLayout.SwitchZone(NewDesk.Core.TaskbarLayout.Default, NewDesk.Core.BarItem.Time);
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
                (UiSettings.Current.AppsAlignment, UiSettings.Current.TaskbarHeight, UiSettings.Current.TaskbarDate, UiSettings.Current.TaskbarItems) = saved;

                var start = new StartMenuWindow(catalog) { ShowActivated = false, Left = 0, Top = 0 };
                start.Width = style == ShellStyle.Material ? 5 * start.Drawer.TileWidth + 62 : 660;
                start.Height = style == ShellStyle.Material ? 740 : 730;
                start.PrepareForScreenshot();
                start.Show();
                Save(start, Path.Combine(folder, $"{tag}-start.png"));
                if (style == ShellStyle.Material && start.OpenFirstFolderForScreenshot() is { } sheet)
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

                foreach (var panel in new PanelWindow[] { new QuickSettingsPanel(status, network), new CalendarPanel() })
                {
                    panel.ShowForScreenshot();
                    Save(panel, Path.Combine(folder, $"{tag}-{panel.Kind.ToString().ToLowerInvariant()}.png"));
                    panel.AllowClose = true;
                    panel.Close();
                }

                var settings = new SettingsWindow { ShowActivated = false, Left = 0, Top = 0, Height = 2000 };
                settings.Show();
                Save(settings, Path.Combine(folder, $"{tag}-settings.png"));
                // The rest of the page (the screen is not tall enough for all of it).
                for (var page = 2; page <= 5; page++)
                {
                    ((ScrollViewer)settings.Content).ScrollToVerticalOffset((page - 1) * 650);
                    Save(settings, Path.Combine(folder, $"{tag}-settings{page}.png"));
                }
                settings.Close();
            }
            Log.Write($"Screenshots saved to {Path.GetFullPath(folder)}.");
            return 0;
        }
        catch (Exception ex)
        {
            Log.Write($"Screenshots FAILED: {ex}");
            return 1;
        }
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
