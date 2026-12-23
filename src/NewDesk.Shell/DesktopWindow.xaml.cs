using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ManagedShell.ShellFolders;
using ManagedShell.ShellFolders.Enums;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>One dot in the page bar.</summary>
public sealed record PageDot(int Index, string Name, bool IsCurrent);

/// <summary>
/// NewDesk's desktop: a full-screen window on the main screen that sits behind every program,
/// right above Explorer's own desktop, and covers its icons. It shows one page at a time, like
/// Android's home screens: each page is a folder of icons with its own background picture.
/// Switch pages with the arrows or dots at the bottom, or a two-finger sideways swipe on the touchpad.
///
/// Nothing of Windows is changed: Explorer's desktop stays as it is underneath, and closing this
/// window (or NewDesk exiting or crashing) simply shows it again.
/// </summary>
public partial class DesktopWindow : Window
{
    private static readonly string StoreFile =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "desktops.json");

    private const int WM_MOUSEHWHEEL = 0x020E, WM_SETTINGCHANGE = 0x001A, WM_DISPLAYCHANGE = 0x007E;
    private const int SPI_SETWORKAREA = 0x002F;


    private readonly DesktopSet _set;
    private readonly bool _rtl;
    private readonly Dictionary<string, (ShellFolder Folder, ListCollectionView View)> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly WallpaperCache _walls = new();
    private readonly SwipeTracker _swipe = new();
    private readonly DispatcherTimer _toastTimer;
    private DesktopLayer? _layer;
    private HwndSource? _source;
    private nint _handle;
    private ShellFolder? _folder;
    private int _screenWidthPx, _screenHeightPx;

    public bool AllowClose { get; set; }

    /// <summary>The user chose "Back to Windows' desktop" from the menu.</summary>
    public event Action? TurnOffRequested;

    /// <summary>The window was closed by something other than NewDesk (Explorer restarting took it along).</summary>
    public event Action? Lost;

    private DispatcherTimer? _watch;

    public DesktopWindow(DesktopSet set)
    {
        _set = set;
        _rtl = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft;
        InitializeComponent();
        if (DesktopIconSize.Big) Icons.ItemTemplate = (DataTemplate)FindResource("IconTemplateBig");

        // Only the contents follow the reading direction; the window itself is laid out on screen pixels.
        var direction = _rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Icons.FlowDirection = direction;
        PageBar.FlowDirection = direction;
        MissingPanel.FlowDirection = direction;
        NameToast.FlowDirection = direction;

        // "Previous" sits on the reading-start side, so its arrow points that way.
        PrevButton.Content = _rtl ? "" : "";
        NextButton.Content = _rtl ? "" : "";
        PrevButton.ToolTip = Strings.DesktopPrevious;
        NextButton.ToolTip = Strings.DesktopNext;
        AddButton.ToolTip = Strings.DesktopAdd;
        MissingButton.Content = Strings.DesktopChooseFolder;

        Background = ColorBrush(WindowsWallpaper.Color());

        // Before the window exists, cover the main screen roughly; the exact pixels are set once it does.
        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            NameToast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(300)));
        };

        Icons.PreviewMouseLeftButtonDown += OnIconsMouseDown;
        Icons.PreviewMouseLeftButtonUp += OnIconsMouseUp;
        Icons.PreviewMouseMove += OnIconsMouseMove;
        PreviewMouseRightButtonUp += OnRightClick;
        PreviewKeyDown += OnKey;
        InitIcons();
        InitPictures();
        InitExtras();
        InitInfoTips();
        PageBar.PreviewMouseWheel += (_, e) =>
        {
            // The mouse wheel over the page bar flips pages too.
            e.Handled = true;
            Step(e.Delta < 0 ? 1 : -1);
        };
        DragEnter += OnDragOver;
        DragOver += OnDragOver;
        DragLeave += OnDragLeave;
        Drop += OnDrop;
        Closing += OnClosing;
        UiSettings.Changed += OnSettingsChanged;
        ApplyDesktopSettings();
        Closed += (_, _) =>
        {
            UiSettings.Changed -= OnSettingsChanged;
            Cleanup();
            if (!AllowClose) Lost?.Invoke();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(PlaceOnScreen, DispatcherPriority.Background);
        ContentRendered += (_, _) => _layer?.Sink();
    }

    private void OnSettingsChanged() => Dispatcher.BeginInvoke(() =>
    {
        ApplyDesktopSettings();
        PlaceOnScreen(); // the look or the bars' heights may have changed
    });

    // ---- Window and screen ----

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_handle);
        _source?.AddHook(WndProc);
        _layer = new DesktopLayer(_handle);
        _watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _watch.Tick += (_, _) => _layer?.Watch();
        _watch.Start();
        PlaceOnScreen();
        ShowPage(0);
    }

    /// <summary>Covers the whole main screen; icons and the page bar stay inside the work area (above the taskbar).</summary>
    private void PlaceOnScreen()
    {
        if (_handle == 0) return;
        var screen = System.Windows.Forms.Screen.PrimaryScreen;
        if (screen is null) return;
        var b = screen.Bounds;
        // Read fresh from Windows: the Forms value can still be the old one right after the work area
        // changed (the Mac look's top bar, another taskbar height), which put icons under the bar.
        var w = NewDesk.Platform.WorkArea.Of(b.X + b.Width / 2, b.Y + b.Height / 2) is { } area
            ? System.Drawing.Rectangle.FromLTRB(area.Left, area.Top, area.Right, area.Bottom)
            : screen.WorkingArea;
        _screenWidthPx = b.Width;
        _screenHeightPx = b.Height;
        Popups.Place(_handle, b.X, b.Y, b.Width, b.Height);
        var dpi = VisualTreeHelper.GetDpi(this);
        // The Mac look's bars are kept clear even if Windows did not take the new work area.
        var mac = Theme.Current.IsMac;
        var settings = UiSettings.Current;
        // The dock only where it is, and not when it hides itself.
        var dock = mac && !settings.BarAutoHide ? NewDesk.Core.TaskbarLayout.ClampDockHeight(settings.DockHeight) : 0;
        var dockEdge = settings.MainEdge;
        WorkArea.Margin = new Thickness(
            Math.Max(dockEdge == NewDesk.Core.BarEdge.Left ? dock : 0, Math.Max(0, w.Left - b.Left) / dpi.DpiScaleX),
            Math.Max(mac ? NewDesk.Core.TaskbarLayout.ClampTopBarHeight(settings.TopBarHeight) : 0, Math.Max(0, w.Top - b.Top) / dpi.DpiScaleY),
            Math.Max(dockEdge == NewDesk.Core.BarEdge.Right ? dock : 0, Math.Max(0, b.Right - w.Right) / dpi.DpiScaleX),
            Math.Max(dockEdge == NewDesk.Core.BarEdge.Bottom ? dock : 0, Math.Max(0, b.Bottom - w.Bottom) / dpi.DpiScaleY));
        _layer?.Sink();
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (_layer?.OnMessage(msg, wParam, lParam) == true)
        {
            handled = true;
            return 0;
        }
        switch (msg)
        {
            case WM_MOUSEHWHEEL:
                // A two-finger sideways swipe on the touchpad (or a tilt of the mouse wheel).
                var delta = unchecked((short)(((long)wParam >> 16) & 0xFFFF));
                var step = _swipe.Add(delta, DateTime.UtcNow);
                // Swiping right-to-left moves to the next page, as on a phone; in Hebrew the pages run the other way.
                if (step != 0) Step(_rtl ? -step : step);
                handled = true;
                break;
            case WM_SETTINGCHANGE when (int)wParam == WindowsWallpaper.SettingChanged:
                _walls.Clear();
                Background = ColorBrush(WindowsWallpaper.Color());
                ApplyWallpaper();
                break;
            case WM_SETTINGCHANGE when (int)wParam == SPI_SETWORKAREA:
            case WM_DISPLAYCHANGE:
                Dispatcher.BeginInvoke(PlaceOnScreen, DispatcherPriority.Background);
                break;
        }
        return 0;
    }

    /// <summary>Alt+F4 on the desktop opens Windows' "Shut down Windows" box, as on Explorer's desktop.</summary>
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (AllowClose)
        {
            _watch?.Stop();
            if (_layer is not null) _layer.AllowHide = true;
            // Let go of Explorer's desktop window before closing.
            _layer?.Dispose();
            _layer = null;
            return;
        }
        e.Cancel = true;
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type is not null && Activator.CreateInstance(type) is { } shell)
                type.InvokeMember("ShutdownWindows", BindingFlags.InvokeMethod, null, shell, null);
        }
        catch (Exception ex)
        {
            Log.Write($"Desktop: could not open the shut down box: {ex.Message}");
        }
    }

    private void Cleanup()
    {
        _toastTimer.Stop();
        _pictureTimer?.Stop();
        _watch?.Stop();
        CleanupIcons();
        HideTip();
        CleanupExtras();
        _source?.RemoveHook(WndProc);
        _layer?.Dispose();
        _layer = null;
        foreach (var (folder, _) in _folders.Values)
        {
            try { folder.Dispose(); }
            catch (Exception ex) { Log.Write($"Desktop: closing a folder failed: {ex.Message}"); }
        }
        _folders.Clear();
        _folder = null;
    }

    // ---- Pages ----

    private DesktopPage Page => _set.CurrentPage;

    private static string FolderOf(DesktopPage page) =>
        page.IsWindowsDesktop ? Environment.GetFolderPath(Environment.SpecialFolder.Desktop) : page.Folder!;

    private void Step(int direction)
    {
        if (_set.Step(direction)) PageChanged(direction);
    }

    private void PageChanged(int direction)
    {
        Save();
        ShowPage(direction);
        ShowName();
    }

    /// <summary>Shows the current page. <paramref name="direction"/> slides the icons in from that side (0: no slide).</summary>
    internal void ShowPage(int direction)
    {
        EndRename(commit: true);
        HideTip();
        // Each page has its own taskbar pins.
        PinService.UsePage(Page.Id!, _set.Current);
        Icons.UnselectAll();
        Dots.ItemsSource = _set.Pages.Select((p, i) => new PageDot(i, p.Name, i == _set.Current)).ToList();
        var many = _set.Count > 1;
        PrevButton.Visibility = many ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Visibility = many ? Visibility.Visible : Visibility.Collapsed;

        var path = FolderOf(Page);
        if (Directory.Exists(path))
        {
            var (folder, view) = OpenFolder(path);
            _folder = folder;
            Icons.ItemsSource = ItemsWithGroups(path, view, folder.IsDesktop ? WindowsDesktopFilter() : null);
            RedrawTilesSoon(path);
            MissingPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            _folder = null;
            Icons.ItemsSource = null;
            MissingText.Text = string.Format(CultureInfo.CurrentCulture, Strings.DesktopFolderMissing, path);
            MissingPanel.Visibility = Visibility.Visible;
        }
        CloseUnusedFolders();
        ApplyWallpaper();
        ShowWidgets();

        if (direction != 0)
        {
            // Slide in from the side the page came from (mirrored in right-to-left).
            var from = 70.0 * Math.Sign(direction) * (_rtl ? -1 : 1);
            var duration = TimeSpan.FromMilliseconds(220);
            Slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, 0, duration) { EasingFunction = new CubicEase() });
            Icons.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
        }
        PreloadNeighbours();
    }

    private (ShellFolder, ListCollectionView) OpenFolder(string path)
    {
        if (_folders.TryGetValue(path, out var open)) return open;
        var folder = new ShellFolder(path, _handle, loadAsync: true);
        var view = new ListCollectionView(folder.Files) { CustomSort = IconOrder.Instance };
        // Windows' Desktop folder also holds This PC, Libraries, Control Panel and more; show only what
        // Explorer's desktop shows.
        if (folder.IsDesktop) view.Filter = WindowsDesktopFilter();
        folder.Files.CollectionChanged += (_, e) => OnFilesChanged(path, e);
        _folders[path] = (folder, view);
        Log.Write($"Desktop: showing {path}.");
        return (folder, view);
    }

    /// <summary>Folders of pages that were removed or changed are no longer watched.</summary>
    private void CloseUnusedFolders()
    {
        var used = _set.Pages.Select(FolderOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in _folders.Keys.Where(k => !used.Contains(k)).ToList())
        {
            try { _folders[path].Folder.Dispose(); }
            catch (Exception ex) { Log.Write($"Desktop: closing {path} failed: {ex.Message}"); }
            _folders.Remove(path);
        }
    }

    private void ShowName()
    {
        NameToastText.Text = Page.Name;
        NameToast.BeginAnimation(OpacityProperty, null);
        NameToast.Opacity = 1;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void Save()
    {
        try { _set.Save(StoreFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Desktop: could not save the pages: {ex.Message}");
        }
    }

    /// <summary>The user's pages, or one page showing Windows' own desktop the first time.</summary>
    public static DesktopSet LoadSet()
    {
        var set = DesktopSet.Load(StoreFile) ?? new DesktopSet();
        if (set.IdsAdded)
        {
            try { set.Save(StoreFile); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Write($"Desktop: could not save the pages: {ex.Message}");
            }
        }
        return set;
    }

    public static void SaveEnabled(DesktopSet set, bool enabled)
    {
        set.Enabled = enabled;
        try { set.Save(StoreFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Desktop: could not save: {ex.Message}");
        }
    }

    private void OnPrevClick(object sender, RoutedEventArgs e) => Step(-1);

    private void OnNextClick(object sender, RoutedEventArgs e) => Step(1);

    private void OnDotClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PageDot dot) return;
        var direction = dot.Index - _set.Current;
        if (_set.Show(dot.Index)) PageChanged(direction);
    }

    private void OnAddClick(object sender, RoutedEventArgs e) => AddPage();

    private void OnChooseFolderClick(object sender, RoutedEventArgs e) => ChooseFolder();

    private void AddPage()
    {
        if (PickFolder(Strings.DesktopAddTitle, null) is not { } path) return;
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        _set.Add(new DesktopPage(string.IsNullOrEmpty(name) ? _set.NextName() : name, path));
        PageChanged(1);
    }

    private void ChooseFolder()
    {
        if (PickFolder(Strings.DesktopFolderTitle, FolderOf(Page)) is not { } path) return;
        var keepName = !string.Equals(Page.Name, DesktopSet.DefaultName, StringComparison.CurrentCulture)
                       && !string.Equals(Page.Name, Path.GetFileName(Path.TrimEndingDirectorySeparator(FolderOf(Page))), StringComparison.CurrentCultureIgnoreCase);
        var name = keepName ? Page.Name : Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        _set.ReplaceCurrent(Page with { Folder = path, Name = string.IsNullOrEmpty(name) ? Page.Name : name });
        PageChanged(0);
    }

    private string? PickFolder(string title, string? start)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title, Multiselect = false };
        if (start is not null && Directory.Exists(start)) dialog.InitialDirectory = start;
        return dialog.ShowDialog(this) == true && Directory.Exists(dialog.FolderName) ? dialog.FolderName : null;
    }

    private void ChooseWallpaper()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Strings.DesktopWallpaperTitle,
            Filter = Strings.DesktopPictures + "|*.jpg;*.jpeg;*.jfif;*.png;*.bmp;*.gif;*.webp;*.tif;*.tiff;*.heic",
            InitialDirectory = Page.Wallpaper is { } current && Path.GetDirectoryName(current) is { } dir && Directory.Exists(dir)
                ? dir : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (dialog.ShowDialog(this) != true) return;
        _set.ReplaceCurrent(Page with { Wallpaper = dialog.FileName, PicturesFolder = null });
        PageChanged(0);
    }

    private void RenamePage()
    {
        if (InputDialog.Ask(Strings.DesktopRenameTitle, Strings.DesktopRenamePrompt, Page.Name) is not { } name) return;
        _set.ReplaceCurrent(Page with { Name = name });
        PageChanged(0);
    }

    private void RemovePage()
    {
        if (_set.Count < 2) return;
        var text = string.Format(CultureInfo.CurrentCulture, Strings.DesktopRemoveConfirm, Page.Name);
        if (MessageBox.Show(text, Strings.AppName, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _set.RemoveCurrent();
        PageChanged(-1);
    }

    // ---- Background picture ----

    private void ApplyWallpaper(bool fade = false)
    {
        var page = Page;
        var own = PictureOf(page);
        // The folder of pictures was not read yet: the background waits for it, so Windows' picture does not flash first.
        if (own is null && page.PicturesFolder is { } waiting && !_pictures.ContainsKey(waiting)) return;
        var path = own ?? WindowsWallpaper.PicturePath();
        _wallPath = path;
        var fit = own is null ? WallpaperCache.ParseFit(WindowsWallpaper.Fit()) : page.Fit;
        // The Mac look's glass bars show this same picture, blurred.
        Glass.UsePicture(path is not null && File.Exists(path) ? path : null, fit);
        if (path is null || !File.Exists(path))
        {
            SetWall(null, fade: false);
            return;
        }
        if (_walls.Cached(path) is { } ready)
        {
            SetWall(WallpaperCache.MakeBrush(ready, fit), fade);
            return;
        }
        _walls.Load(path, _screenWidthPx, _screenHeightPx).ContinueWith(t =>
        {
            // Only if the user is still on the same page by the time it has loaded.
            if (!ReferenceEquals(Page, page) || _wallPath != path) return;
            if (t.Result is { } image) SetWall(WallpaperCache.MakeBrush(image, fit), fade);
            // A file among the pictures that cannot be shown: the picture before it stays until the next turn.
            else if (page.PicturesFolder is null) SetWall(null, fade: false);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Loads the pictures of the pages next to this one, so the next swipe shows them at once.</summary>
    private void PreloadNeighbours()
    {
        if (_set.Count < 2) return;
        foreach (var offset in new[] { 1, -1 })
        {
            var page = _set.Pages[((_set.Current + offset) % _set.Count + _set.Count) % _set.Count];
            if (PictureOf(page) is { } path && File.Exists(path)) _ = _walls.Load(path, _screenWidthPx, _screenHeightPx);
        }
    }

    private static SolidColorBrush ColorBrush(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }
}
