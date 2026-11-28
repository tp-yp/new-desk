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

    // Our own commands in the native right-click menus (above the shell's 1-30000 range and ManagedShell's 30001-30002).
    private const uint CmdRefresh = 31001, CmdPaste = (uint)CommonContextMenuItem.Paste,
        CmdAdd = 31010, CmdFolder = 31011, CmdWallpaper = 31012, CmdWindowsWallpaper = 31013, CmdWholePicture = 31014,
        CmdRenamePage = 31015, CmdRemovePage = 31016, CmdMoveEarlier = 31017, CmdMoveLater = 31018,
        CmdOpenFolder = 31020, CmdPersonalize = 31021, CmdDisplay = 31022, CmdTurnOff = 31030;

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

    // Dragging icons out of the desktop.
    private Point _pressPoint;
    private bool _pressOnItem;
    private bool _draggingOut;

    public bool AllowClose { get; set; }

    /// <summary>Width of one icon (picture and name).</summary>
    public double IconCellWidth => 76;

    /// <summary>The user chose "Back to Windows' desktop" from the menu.</summary>
    public event Action? TurnOffRequested;

    public DesktopWindow(DesktopSet set)
    {
        _set = set;
        _rtl = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft;
        InitializeComponent();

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
        Icons.PreviewMouseMove += OnIconsMouseMove;
        PreviewMouseRightButtonUp += OnRightClick;
        PreviewKeyDown += OnKey;
        PageBar.PreviewMouseWheel += (_, e) =>
        {
            // The mouse wheel over the page bar flips pages too.
            e.Handled = true;
            Step(e.Delta < 0 ? 1 : -1);
        };
        DragEnter += OnDragOver;
        DragOver += OnDragOver;
        Drop += OnDrop;
        Closing += OnClosing;
        Closed += (_, _) => Cleanup();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(PlaceOnScreen, DispatcherPriority.Background);
        ContentRendered += (_, _) => _layer?.Sink();
    }

    // ---- Window and screen ----

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_handle);
        _source?.AddHook(WndProc);
        _layer = new DesktopLayer(_handle);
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
        var w = screen.WorkingArea;
        _screenWidthPx = b.Width;
        _screenHeightPx = b.Height;
        Popups.Place(_handle, b.X, b.Y, b.Width, b.Height);
        var dpi = VisualTreeHelper.GetDpi(this);
        WorkArea.Margin = new Thickness(
            Math.Max(0, w.Left - b.Left) / dpi.DpiScaleX,
            Math.Max(0, w.Top - b.Top) / dpi.DpiScaleY,
            Math.Max(0, b.Right - w.Right) / dpi.DpiScaleX,
            Math.Max(0, b.Bottom - w.Bottom) / dpi.DpiScaleY);
        _layer?.Sink();
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        _layer?.OnMessage(msg, lParam);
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
        if (AllowClose) return;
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
    private void ShowPage(int direction)
    {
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
            Icons.ItemsSource = view;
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
    public static DesktopSet LoadSet() => DesktopSet.Load(StoreFile) ?? new DesktopSet();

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
        _set.ReplaceCurrent(Page with { Wallpaper = dialog.FileName });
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

    private void ApplyWallpaper()
    {
        var page = Page;
        var path = page.Wallpaper ?? WindowsWallpaper.PicturePath();
        var fit = page.Wallpaper is null ? WallpaperCache.ParseFit(WindowsWallpaper.Fit()) : page.Fit;
        if (path is null || !File.Exists(path))
        {
            Wall.Background = null;
            return;
        }
        if (_walls.Cached(path) is { } ready)
        {
            Wall.Background = WallpaperCache.MakeBrush(ready, fit);
            return;
        }
        _walls.Load(path, _screenWidthPx, _screenHeightPx).ContinueWith(t =>
        {
            // Only if the user is still on the same page by the time it has loaded.
            if (!ReferenceEquals(Page, page)) return;
            Wall.Background = t.Result is { } image ? WallpaperCache.MakeBrush(image, fit) : null;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Loads the pictures of the pages next to this one, so the next swipe shows them at once.</summary>
    private void PreloadNeighbours()
    {
        if (_set.Count < 2) return;
        foreach (var offset in new[] { 1, -1 })
        {
            var page = _set.Pages[((_set.Current + offset) % _set.Count + _set.Count) % _set.Count];
            if (page.Wallpaper is { } path && File.Exists(path)) _ = _walls.Load(path, _screenWidthPx, _screenHeightPx);
        }
    }

    private static SolidColorBrush ColorBrush(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    // ---- Icons ----

    private List<ShellItem> Selected() => Icons.SelectedItems.OfType<ShellItem>().ToList();

    private ShellItem? ItemAt(DependencyObject? source) =>
        source is null ? null : (ItemsControl.ContainerFromElement(Icons, source) as ListBoxItem)?.DataContext as ShellItem;

    private void OnItemDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        e.Handled = true;
        Open(Selected());
    }

    /// <summary>Opens items the way a double-click on Explorer's desktop does (their default action).</summary>
    private void Open(IReadOnlyList<ShellItem> items)
    {
        if (items.Count == 0 || _folder is null) return;
        Popups.AllowAnyForeground();
        try { _ = new ShellItemContextMenu([.. items], _folder, _handle, null, false); }
        catch (Exception ex) { Log.Write($"Desktop: could not open {items[0].Path}: {ex.Message}"); }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var items = Selected();
        switch (e.Key)
        {
            case Key.Enter when items.Count > 0:
                Open(items);
                break;
            case Key.Delete when items.Count > 0:
                FileOps.Delete(items.Select(i => i.Path).ToList(), permanently: shift);
                break;
            case Key.F2 when items.Count == 1:
                Rename(items[0]);
                break;
            case Key.F5:
                Refresh();
                break;
            case Key.C when ctrl && items.Count > 0:
                ToClipboard(items, cut: false);
                break;
            case Key.X when ctrl && items.Count > 0:
                ToClipboard(items, cut: true);
                break;
            case Key.V when ctrl:
                Paste();
                break;
            case Key.PageDown:
                Step(1);
                break;
            case Key.PageUp:
                Step(-1);
                break;
            case Key.Escape:
                Icons.UnselectAll();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Rename(ShellItem item)
    {
        var path = item.Path;
        var fileName = Path.GetFileName(path);
        var shown = item.DisplayName;
        // When Windows hides the extension (shortcuts always, other files by the user's choice), the
        // name to edit is the shown one and the extension is kept, as Explorer does.
        var hiddenExtension = !string.Equals(shown, fileName, StringComparison.OrdinalIgnoreCase)
                              && string.Equals(shown, Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase)
            ? Path.GetExtension(path) : "";
        var start = hiddenExtension.Length > 0 ? shown : fileName;
        if (InputDialog.Ask(Strings.DesktopRenameItemTitle, Strings.DesktopRenameItemPrompt, start, selectStemOnly: hiddenExtension.Length == 0 && !item.IsFolder) is not { } name)
            return;
        var newName = name + hiddenExtension;
        if (string.Equals(newName, fileName, StringComparison.Ordinal)) return;
        if (!FileOps.IsValidName(newName))
        {
            MessageBox.Show(Strings.DesktopBadName, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        FileOps.Rename(path, newName);
    }

    private void Refresh()
    {
        var path = FolderOf(Page);
        if (_folders.Remove(path, out var open))
        {
            try { open.Folder.Dispose(); }
            catch (Exception ex) { Log.Write($"Desktop: refresh failed: {ex.Message}"); }
        }
        _walls.Clear();
        Background = ColorBrush(WindowsWallpaper.Color());
        ShowPage(0);
    }

    private static void ToClipboard(IReadOnlyList<ShellItem> items, bool cut)
    {
        try
        {
            var files = new StringCollection();
            files.AddRange(items.Select(i => i.Path).ToArray());
            var data = new DataObject();
            data.SetFileDropList(files);
            // Tells Explorer, Files and NewDesk whether pasting should move (cut) or copy.
            data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
            Clipboard.SetDataObject(data, copy: true);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
        {
            Log.Write($"Desktop: clipboard busy: {ex.Message}");
        }
    }

    private static bool ClipboardHasFiles()
    {
        try { return Clipboard.ContainsFileDropList(); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException) { return false; }
    }

    private void Paste()
    {
        if (_folder is null) return;
        try
        {
            if (Clipboard.GetDataObject() is not { } data || data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
            var cut = data.GetData("Preferred DropEffect") is MemoryStream effect && effect.Length >= 4
                      && (BitConverter.ToInt32(effect.ToArray(), 0) & 2) != 0;
            if (cut) FileOps.Move(files, _folder.Path);
            else FileOps.Copy(files, _folder.Path);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
        {
            Log.Write($"Desktop: clipboard busy: {ex.Message}");
        }
    }

    // ---- Right-click menus: Windows' own menu for icons, Windows' "New" plus NewDesk's items for the background ----

    private void OnRightClick(object sender, MouseButtonEventArgs e)
    {
        if (PageBar.IsMouseOver) return;
        e.Handled = true;
        var item = ItemAt(e.OriginalSource as DependencyObject);
        if (item is not null && _folder is not null)
        {
            if (!Icons.SelectedItems.Contains(item))
            {
                Icons.UnselectAll();
                Icons.SelectedItem = item;
            }
            ShowItemMenu(Selected());
        }
        else
        {
            Icons.UnselectAll();
            ShowBackgroundMenu();
        }
    }

    private void ShowItemMenu(IReadOnlyList<ShellItem> items)
    {
        if (items.Count == 0 || _folder is null) return;
        Popups.AllowAnyForeground();
        try
        {
            _ = new ShellItemContextMenu([.. items], _folder, _handle, OnItemCommand, true, true, new ShellMenuCommandBuilder(), new ShellMenuCommandBuilder());
        }
        catch (Exception ex)
        {
            Log.Write($"Desktop: item menu failed: {ex.Message}");
        }
    }

    /// <summary>Windows' menu runs every command itself, except rename, which the window showing the icons must do.</summary>
    private bool OnItemCommand(string command, ShellItem[] items, bool allFolders)
    {
        if (!string.Equals(command, CommonContextMenuVerb.Rename, StringComparison.OrdinalIgnoreCase) || items.Length == 0) return false;
        Dispatcher.BeginInvoke(() => Rename(items[0]));
        return true;
    }

    private void ShowBackgroundMenu()
    {
        var hasOwnPicture = Page.Wallpaper is not null;
        var builder = new ShellMenuCommandBuilder();
        void Add(uint id, string label, bool enabled = true, bool check = false) =>
            builder.AddCommand(new ShellMenuCommand
            {
                UID = id,
                Label = label,
                Flags = MFT.BYCOMMAND | (enabled ? 0 : MFT.GRAYED) | (check ? MFT.CHECKED : 0),
            });

        Add(CmdRefresh, Strings.DesktopRefresh);
        Add(CmdPaste, Strings.DesktopPaste, _folder is not null && ClipboardHasFiles());
        builder.AddSeparator();
        if (_folder is not null)
        {
            builder.AddShellNewMenu();
            builder.AddSeparator();
        }
        Add(CmdAdd, Strings.DesktopAdd);
        Add(CmdFolder, Strings.DesktopChooseFolder);
        Add(CmdWallpaper, Strings.DesktopChooseWallpaper);
        if (hasOwnPicture)
        {
            Add(CmdWholePicture, Strings.DesktopWholePicture, check: Page.Fit == WallpaperFit.Fit);
            Add(CmdWindowsWallpaper, Strings.DesktopUseWindowsWallpaper);
        }
        Add(CmdRenamePage, Strings.DesktopRename);
        if (_set.Count > 1)
        {
            Add(CmdMoveEarlier, Strings.DesktopMoveEarlier, _set.Current > 0);
            Add(CmdMoveLater, Strings.DesktopMoveLater, _set.Current < _set.Count - 1);
            Add(CmdRemovePage, Strings.DesktopRemove);
        }
        builder.AddSeparator();
        Add(CmdOpenFolder, Strings.DesktopOpenFolder, Directory.Exists(FolderOf(Page)));
        Add(CmdDisplay, Strings.DesktopDisplaySettings);
        Add(CmdPersonalize, Strings.DesktopPersonalize);
        builder.AddSeparator();
        Add(CmdTurnOff, Strings.DesktopTurnOff);

        try
        {
            if (_folder is not null)
            {
                _ = new ShellFolderContextMenu(_folder, (uid, _) => Dispatcher.BeginInvoke(() => OnBackgroundCommand(uid)), builder);
            }
            else
            {
                // The page's folder is missing, so there is no Windows menu to build on: show NewDesk's items alone.
                var menu = new ContextMenu { FlowDirection = _rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
                foreach (var command in builder.Commands)
                {
                    if ((command.Flags & MFT.SEPARATOR) != 0 || string.IsNullOrEmpty(command.Label)) { menu.Items.Add(new Separator()); continue; }
                    var item = new MenuItem { Header = command.Label, IsEnabled = (command.Flags & MFT.GRAYED) == 0, IsChecked = (command.Flags & MFT.CHECKED) != 0 };
                    var uid = command.UID;
                    item.Click += (_, _) => OnBackgroundCommand(uid);
                    menu.Items.Add(item);
                }
                menu.IsOpen = true;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Desktop: background menu failed: {ex.Message}");
        }
    }

    private void OnBackgroundCommand(uint uid)
    {
        switch (uid)
        {
            case CmdRefresh: Refresh(); break;
            case CmdPaste: Paste(); break;
            case CmdAdd: AddPage(); break;
            case CmdFolder: ChooseFolder(); break;
            case CmdWallpaper: ChooseWallpaper(); break;
            case CmdWholePicture:
                _set.ReplaceCurrent(Page with { Fit = Page.Fit == WallpaperFit.Fit ? WallpaperFit.Fill : WallpaperFit.Fit });
                PageChanged(0);
                break;
            case CmdWindowsWallpaper:
                _set.ReplaceCurrent(Page with { Wallpaper = null });
                PageChanged(0);
                break;
            case CmdRenamePage: RenamePage(); break;
            case CmdMoveEarlier:
                if (_set.MoveCurrent(-1)) PageChanged(0);
                break;
            case CmdMoveLater:
                if (_set.MoveCurrent(1)) PageChanged(0);
                break;
            case CmdRemovePage: RemovePage(); break;
            case CmdOpenFolder: Launch(FolderOf(Page)); break;
            case CmdDisplay: Launch("ms-settings:display"); break;
            case CmdPersonalize: Launch("ms-settings:personalization-background"); break;
            case CmdTurnOff: TurnOffRequested?.Invoke(); break;
        }
    }

    private static void Launch(string target)
    {
        try
        {
            Popups.AllowAnyForeground();
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write($"Desktop: could not open {target}: {ex.Message}");
        }
    }

    // ---- Drag and drop ----

    private void OnIconsMouseDown(object sender, MouseButtonEventArgs e)
    {
        _pressPoint = e.GetPosition(this);
        var item = ItemAt(e.OriginalSource as DependencyObject);
        _pressOnItem = item is not null;
        // A press on empty space clears the selection, as on Explorer's desktop.
        if (!_pressOnItem && (Keyboard.Modifiers & ModifierKeys.Control) == 0) Icons.UnselectAll();
        Keyboard.Focus(Icons);
    }

    private void OnIconsMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || !_pressOnItem || _draggingOut) return;
        var moved = e.GetPosition(this) - _pressPoint;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var items = Selected();
        if (items.Count == 0) return;
        _pressOnItem = false;
        _draggingOut = true;
        try
        {
            var data = new DataObject(DataFormats.FileDrop, items.Select(i => i.Path).ToArray());
            DragDrop.DoDragDrop(Icons, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        }
        catch (Exception ex)
        {
            Log.Write($"Desktop: drag failed: {ex.Message}");
        }
        finally
        {
            _draggingOut = false;
        }
    }

    /// <summary>Where a drop would go: into a folder icon under the pointer, else into the page's folder.</summary>
    private string? DropTarget(DragEventArgs e, string[] files)
    {
        var over = ItemAt(Icons.InputHitTest(e.GetPosition(Icons)) as DependencyObject);
        if (over is { IsFolder: true, IsFileSystem: true } && !files.Contains(over.Path, StringComparer.OrdinalIgnoreCase)) return over.Path;
        return _folder?.Path is { } path && Directory.Exists(path) ? path : null;
    }

    private DragDropEffects ChooseEffect(DragEventArgs e, string[] files, string target)
    {
        // Icons dragged around on their own page stay where they are (the page keeps its order).
        if (files.All(f => FileOps.SameFolder(Path.GetDirectoryName(f), target))) return DragDropEffects.None;
        var allowed = e.AllowedEffects;
        DragDropEffects wanted;
        if ((e.KeyStates & DragDropKeyStates.ControlKey) != 0) wanted = DragDropEffects.Copy;
        else if ((e.KeyStates & DragDropKeyStates.ShiftKey) != 0) wanted = DragDropEffects.Move;
        // Like Explorer: on the same drive a drop moves, from another drive it copies.
        else wanted = files.All(f => FileOps.SameDrive(f, target)) ? DragDropEffects.Move : DragDropEffects.Copy;
        if ((allowed & wanted) != 0) return wanted;
        return (allowed & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        if (DropTarget(e, files) is { } target) e.Effects = ChooseEffect(e, files, target);
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files || DropTarget(e, files) is not { } target) return;
        var effect = ChooseEffect(e, files, target);
        e.Effects = effect;
        if (effect == DragDropEffects.Move) FileOps.Move(files, target);
        else if (effect == DragDropEffects.Copy) FileOps.Copy(files, target);
    }

    // ---- Self-check ----

    /// <summary>For the CI self-check: reads Windows' desktop folder the same way a page does, without showing anything.</summary>
    public static int CountDesktopItems()
    {
        using var folder = new ShellFolder(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), 0, loadAsync: false, watchChanges: false);
        return folder.Files.Count;
    }
}

/// <summary>Folders first, then by name the way Explorer sorts ("2" before "10").</summary>
internal sealed class IconOrder : IComparer
{
    public static readonly IconOrder Instance = new();

    public int Compare(object? x, object? y)
    {
        if (x is not ShellItem a || y is not ShellItem b) return 0;
        if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
        return FileOps.CompareNames(a.DisplayName, b.DisplayName);
    }
}
