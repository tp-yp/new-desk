using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>One line of the results.</summary>
internal sealed class FileRow
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public required string Folder { get; init; }
    public required bool IsFolder { get; init; }
    public required string SizeText { get; init; }
    public required string ModifiedText { get; init; }
    public ImageSource? Icon { get; init; }
}

/// <summary>
/// Search by name over the whole computer, answered from the name index as you type (like "Everything").
/// The results are a list with name, folder, size and date; clicking a column heading sorts by it (again: the
/// other way). Double-click or Enter opens; the right-click menu has every action, Windows' items included.
/// </summary>
internal sealed class FileSearchWindow : Window
{
    private const int Shown = 2000;
    private static FileSearchWindow? _current;

    private readonly TextBox _box;
    private readonly ComboBox _kind;

    /// <summary>The kinds of items to show: all, folders, or files of some types.</summary>
    private static readonly (string Name, bool? Folders, string[]? Extensions)[] Kinds =
    [
        (Strings.FsKindAll, null, null),
        (Strings.FsKindFolders, true, null),
        (Strings.FsKindDocuments, false, ["pdf", "doc", "docx", "rtf", "txt", "odt", "xls", "xlsx", "csv", "ppt", "pptx", "md", "htm", "html", "epub"]),
        (Strings.FsKindPictures, false, ["jpg", "jpeg", "png", "gif", "bmp", "webp", "heic", "tif", "tiff", "svg", "ico"]),
        (Strings.FsKindAudio, false, ["mp3", "wav", "flac", "m4a", "aac", "ogg", "wma", "opus"]),
        (Strings.FsKindVideo, false, ["mp4", "mkv", "avi", "mov", "wmv", "webm", "m4v", "mpg", "mpeg"]),
        (Strings.FsKindArchives, false, ["zip", "rar", "7z", "tar", "gz", "bz2", "xz", "iso"]),
        (Strings.FsKindPrograms, false, ["exe", "msi", "lnk", "bat", "cmd", "ps1", "appref-ms"]),
    ];
    private readonly TextBlock _placeholder;
    private readonly ListView _list;
    private readonly TextBlock _status;
    private readonly GridView _grid;
    private readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly ShellTheme _theme = Theme.Current;
    private CancellationTokenSource? _search;
    private NameSort _sort = NameSort.Best;
    private bool _descending;
    private nint _handle;
    private Point? _dragStart;

    /// <summary>Opens the search (or brings it to the front), optionally with words already typed.</summary>
    public static void Open(string? text = null)
    {
        _current ??= new FileSearchWindow();
        var window = _current;
        if (text is not null) window._box.Text = text;
        Popups.AllowAnyForeground();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Show();
        window.Activate();
        if (window._handle != 0) Popups.BringToFront(window._handle);
        window._box.Focus();
        window._box.SelectAll();
        window.Refresh();
    }

    /// <summary>The key: opens the search, or puts it away when it is already in front.</summary>
    public static void Toggle()
    {
        if (_current is { IsVisible: true, IsActive: true } window) window.Hide();
        else Open();
    }

    private FileSearchWindow()
    {
        Title = Strings.FsTitle;
        Width = 980;
        Height = 600;
        MinWidth = 480;
        MinHeight = 260;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = _theme.SolidMenu;
        Foreground = _theme.Text;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FlowDirection = FlowDirection.RightToLeft;
        ShowInTaskbar = true;

        // ---- The box ----
        _box = new TextBox
        {
            FontSize = 16, Padding = new Thickness(34, 7, 8, 7), Background = _theme.Card, Foreground = _theme.Text,
            BorderBrush = _theme.MenuBorder, CaretBrush = _theme.Text, VerticalContentAlignment = VerticalAlignment.Center,
        };
        _placeholder = new TextBlock
        {
            Text = Strings.FsHint, FontSize = 16, Foreground = _theme.SubtleText, IsHitTestVisible = false,
            Margin = new Thickness(38, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        var glass = new TextBlock
        {
            Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 15,
            Foreground = _theme.SubtleText, IsHitTestVisible = false, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        var boxGrid = new Grid();
        boxGrid.Children.Add(_box);
        boxGrid.Children.Add(glass);
        boxGrid.Children.Add(_placeholder);
        // Beside the box: what kind of items, and the search's own settings.
        _kind = new ComboBox { MinWidth = 120, Margin = new Thickness(8, 0, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
        foreach (var (name, _, _) in Kinds) _kind.Items.Add(name);
        _kind.SelectedIndex = 0;
        _kind.SelectionChanged += (_, _) => Refresh();
        var settings = new Button
        {
            Content = new TextBlock { Text = "\uE713", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 15 },
            Width = 38, Margin = new Thickness(8, 0, 0, 0), ToolTip = Strings.FsSettings,
        };
        settings.Click += (_, _) =>
        {
            SettingsWindow.OpenNextAt(Strings.SetFileSearch);
            ((App)Application.Current).OpenSettings();
        };
        var boxArea = new DockPanel { Margin = new Thickness(12, 12, 12, 8) };
        DockPanel.SetDock(settings, Dock.Right);
        DockPanel.SetDock(_kind, Dock.Right);
        boxArea.Children.Add(settings);
        boxArea.Children.Add(_kind);
        boxArea.Children.Add(boxGrid);

        // ---- The list ----
        _grid = new GridView { AllowsColumnReorder = true, ColumnHeaderContainerStyle = HeaderStyle() };
        _grid.Columns.Add(Column(Strings.FsColName, NameSort.Name, 300, NameCell()));
        _grid.Columns.Add(Column(Strings.FsColPath, NameSort.Path, 380, TextCell(nameof(FileRow.Folder), subtle: true)));
        _grid.Columns.Add(Column(Strings.FsColSize, NameSort.Size, 100, TextCell(nameof(FileRow.SizeText), subtle: false, right: true)));
        _grid.Columns.Add(Column(Strings.FsColModified, NameSort.Modified, 150, TextCell(nameof(FileRow.ModifiedText), subtle: true)));
        _list = new ListView
        {
            View = _grid, SelectionMode = SelectionMode.Extended, Background = Brushes.Transparent, Foreground = _theme.Text,
            BorderThickness = new Thickness(0), Margin = new Thickness(6, 0, 6, 0), ItemContainerStyle = RowStyle(),
        };
        VirtualizingPanel.SetIsVirtualizing(_list, true);
        VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Auto);

        _status = new TextBlock { Foreground = _theme.SubtleText, FontSize = 12, Margin = new Thickness(14, 6, 14, 8), TextTrimming = TextTrimming.CharacterEllipsis };

        var root = new DockPanel();
        DockPanel.SetDock(boxArea, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(boxArea);
        root.Children.Add(_status);
        root.Children.Add(_list);
        Content = root;

        _box.TextChanged += (_, _) =>
        {
            _placeholder.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _typing.Stop();
            _typing.Start();
        };
        _typing.Tick += (_, _) => { _typing.Stop(); Refresh(); };
        _box.PreviewKeyDown += OnBoxKey;
        _list.PreviewKeyDown += OnListKey;
        _list.MouseDoubleClick += (_, e) =>
        {
            if (ItemUnder(e.OriginalSource) is not null) OpenSelected();
        };
        _list.PreviewMouseRightButtonDown += (_, e) =>
        {
            // Right-click on a line that is not selected picks it alone, as in Explorer.
            if (ItemUnder(e.OriginalSource) is { } item && !item.IsSelected)
            {
                _list.SelectedItems.Clear();
                item.IsSelected = true;
            }
        };
        _list.MouseRightButtonUp += (_, e) =>
        {
            if (ItemUnder(e.OriginalSource) is null) return;
            e.Handled = true;
            ShowMenu();
        };
        _list.PreviewMouseLeftButtonDown += (_, e) => _dragStart = ItemUnder(e.OriginalSource) is not null ? e.GetPosition(_list) : null;
        _list.PreviewMouseMove += OnDragMove;

        FileIndexService.Changed += OnIndexChanged;
        Closing += (_, e) =>
        {
            // Kept for next time (quick to show again); when NewDesk exits, Windows' "cancel" is ignored and it closes.
            e.Cancel = true;
            Hide();
        };
        Closed += (_, _) => { FileIndexService.Changed -= OnIndexChanged; _current = null; };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        Popups.DarkTitleBar(_handle, !_theme.IsLight);
    }

    // ---- Searching ----

    private void OnIndexChanged()
    {
        // Many calls while the drives are read: the status line follows at most a few times a second.
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsVisible) return;
            if (_list.Items.Count == 0 && FileIndexService.Index is not null) Refresh();
            else ShowStatus(null);
        }, DispatcherPriority.Background);
    }

    private void Refresh()
    {
        _search?.Cancel();
        var text = _box.Text.Trim();
        // An empty box shows everything; typing narrows it.
        if (FileIndexService.Index is not { } index)
        {
            _list.ItemsSource = null;
            ShowStatus(null);
            return;
        }
        var cancel = _search = new CancellationTokenSource();
        var (sort, descending) = (_sort, _descending);
        var kind = Kinds[Math.Max(0, _kind.SelectedIndex)];
        var filter = FileIndexService.Filter(index, kind.Extensions, kind.Folders);
        Task.Run(() =>
        {
            var results = index.Search(text, Shown, sort, descending, cancel.Token, filter);
            var rows = results.Hits.Select(h => (Hit: h, Path: index.PathOf(h.Entry))).ToList();
            return (results.Total, rows);
        }, cancel.Token).ContinueWith(t =>
        {
            if (cancel.IsCancellationRequested || t.Status != TaskStatus.RanToCompletion) return;
            var (total, rows) = t.Result;
            _list.ItemsSource = rows.Select(r => Row(r.Hit, r.Path)).ToList();
            if (_list.Items.Count > 0) _list.ScrollIntoView(_list.Items[0]);
            ShowStatus((total, rows.Count));
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void ShowStatus((int Total, int Shown)? found)
    {
        var culture = CultureInfo.CurrentCulture;
        var index = FileIndexService.Index;
        string text;
        if (!UiSettings.Current.FileIndex) text = Strings.FsOff;
        else if (index is null) text = string.Format(culture, Strings.FsScanningFirst, FileIndexService.ScanCount);
        else if (found is { } f)
            text = f.Total > f.Shown ? string.Format(culture, Strings.FsResultsShown, f.Total, f.Shown) : string.Format(culture, Strings.FsResults, f.Total);
        else text = string.Format(culture, Strings.FsIndexed, index.Count) + "   ·   " + Strings.FsTips;
        if (FileIndexService.Scanning && index is not null) text += "   ·   " + string.Format(culture, Strings.FsScanning, FileIndexService.ScanCount);
        _status.Text = text;
    }

    private FileRow Row(NameHit hit, string path) => new()
    {
        Name = hit.Name,
        FullPath = path,
        Folder = Path.GetDirectoryName(path) ?? path,
        IsFolder = hit.IsFolder,
        SizeText = hit.IsFolder ? "" : SizeText(hit.Size),
        ModifiedText = hit.ModifiedUtc.Ticks > 0 ? hit.ModifiedUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.CurrentCulture) : "",
        Icon = IconOf(path, hit.IsFolder),
    };

    private static string SizeText(long bytes)
    {
        var culture = CultureInfo.CurrentCulture;
        if (bytes < 1024) return bytes.ToString("N0", culture) + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("N0", culture) + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024).ToString("N1", culture) + " MB";
        return (bytes / 1024.0 / 1024 / 1024).ToString("N2", culture) + " GB";
    }

    /// <summary>The icon of the file's type (one per type, so a long list stays quick); programs and shortcuts their own.</summary>
    private ImageSource? IconOf(string path, bool folder)
    {
        var ext = folder ? "<folder>" : Path.GetExtension(path);
        var own = !folder && ext.ToLowerInvariant() is ".exe" or ".lnk" or ".ico" or ".url" or ".appref-ms";
        var key = own ? path : ext;
        if (_icons.TryGetValue(key, out var cached)) return cached;
        ImageSource? image = null;
        var handle = FileTypeIcons.Small(own ? path : "file" + ext, folder, own);
        if (handle != 0)
        {
            try
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                image = source;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException) { }
            finally { ShellVerbs.DestroyIcon(handle); }
        }
        if (_icons.Count > 4000) _icons.Clear();
        _icons[key] = image;
        return image;
    }

    // ---- Columns ----

    private GridViewColumn Column(string title, NameSort sort, double width, DataTemplate cell)
    {
        var header = new GridViewColumnHeader { Content = title, Tag = sort };
        header.Click += (_, _) =>
        {
            // The same heading again turns the order around; a third time goes back to "best first".
            if (_sort == sort && !_descending) _descending = true;
            else if (_sort == sort) { _sort = NameSort.Best; _descending = false; }
            else { _sort = sort; _descending = sort is NameSort.Size or NameSort.Modified; }
            MarkSorted();
            Refresh();
        };
        return new GridViewColumn { Header = header, Width = width, CellTemplate = cell };
    }

    private void MarkSorted()
    {
        foreach (var column in _grid.Columns)
        {
            if (column.Header is not GridViewColumnHeader { Tag: NameSort sort } header) continue;
            var title = header.Content is string s ? s.TrimEnd(' ', '▲', '▼') : "";
            header.Content = sort == _sort ? title + (_descending ? " ▼" : " ▲") : title;
        }
    }

    private static DataTemplate NameCell()
    {
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var icon = new FrameworkElementFactory(typeof(Image));
        icon.SetBinding(Image.SourceProperty, new Binding(nameof(FileRow.Icon)));
        icon.SetValue(WidthProperty, 16.0);
        icon.SetValue(HeightProperty, 16.0);
        icon.SetValue(MarginProperty, new Thickness(0, 0, 8, 0));
        panel.AppendChild(icon);
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(nameof(FileRow.Name)));
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        panel.AppendChild(text);
        return new DataTemplate { VisualTree = panel };
    }

    private DataTemplate TextCell(string property, bool subtle, bool right = false)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(property));
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        if (subtle) text.SetValue(TextBlock.ForegroundProperty, _theme.SubtleText);
        // Paths and numbers read left to right, also in a right-to-left window.
        text.SetValue(FlowDirectionProperty, FlowDirection.LeftToRight);
        text.SetValue(TextBlock.TextAlignmentProperty, right ? TextAlignment.Right : TextAlignment.Left);
        return new DataTemplate { VisualTree = text };
    }

    private Style HeaderStyle()
    {
        var style = new Style(typeof(GridViewColumnHeader));
        style.Setters.Add(new Setter(BackgroundProperty, _theme.SolidMenu));
        style.Setters.Add(new Setter(ForegroundProperty, _theme.SubtleText));
        style.Setters.Add(new Setter(BorderBrushProperty, _theme.MenuBorder));
        style.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
        style.Setters.Add(new Setter(PaddingProperty, new Thickness(8, 5, 8, 5)));
        style.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
        // Plain look (the default heading is drawn light, whatever the colours).
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(BorderThicknessProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, new TemplateBindingExtension(HorizontalContentAlignmentProperty));
        border.AppendChild(content);
        var grip = new FrameworkElementFactory(typeof(Thumb));
        grip.Name = "PART_HeaderGripper";
        grip.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Right);
        grip.SetValue(WidthProperty, 6.0);
        grip.SetValue(OpacityProperty, 0.0);
        grip.SetValue(CursorProperty, Cursors.SizeWE);
        var grid = new FrameworkElementFactory(typeof(Grid));
        grid.AppendChild(border);
        grid.AppendChild(grip);
        style.Setters.Add(new Setter(TemplateProperty, new ControlTemplate(typeof(GridViewColumnHeader)) { VisualTree = grid }));
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(BackgroundProperty, _theme.Hover));
        style.Triggers.Add(hover);
        return style;
    }

    private Style RowStyle()
    {
        var style = new Style(typeof(ListViewItem));
        style.Setters.Add(new Setter(ForegroundProperty, _theme.Text));
        style.Setters.Add(new Setter(PaddingProperty, new Thickness(2, 3, 2, 3)));
        style.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        var border = new FrameworkElementFactory(typeof(Border));
        border.Name = "Back";
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(PaddingProperty));
        var presenter = new FrameworkElementFactory(typeof(GridViewRowPresenter));
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(ListViewItem)) { VisualTree = border };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, _theme.Hover, "Back"));
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, _theme.AccentSoft, "Back"));
        selected.Setters.Add(new Setter(ForegroundProperty, _theme.OnAccentSoft));
        template.Triggers.Add(hover);
        template.Triggers.Add(selected);
        style.Setters.Add(new Setter(TemplateProperty, template));
        return style;
    }

    // ---- Keys and mouse ----

    private void OnBoxKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Hide();
                e.Handled = true;
                break;
            case Key.Down when _list.Items.Count > 0:
                _list.SelectedIndex = Math.Max(0, _list.SelectedIndex);
                FocusSelected();
                e.Handled = true;
                break;
            case Key.Enter when _list.Items.Count > 0:
                if (_list.SelectedIndex < 0) _list.SelectedIndex = 0;
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) OpenLocation(); else OpenSelected();
                e.Handled = true;
                break;
        }
    }

    private void OnListKey(object sender, KeyEventArgs e)
    {
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Enter when ctrl: OpenLocation(); break;
            case Key.Enter: OpenSelected(); break;
            case Key.Escape: Hide(); break;
            case Key.Delete: Delete(permanently: shift); break;
            case Key.F2: Rename(); break;
            case Key.C when ctrl && shift: CopyText(r => $"\"{r.FullPath}\""); break;
            case Key.C when ctrl: ToClipboard(cut: false); break;
            case Key.X when ctrl: ToClipboard(cut: true); break;
            case Key.Apps:
            case Key.F10 when shift:
                ShowMenu();
                break;
            case Key.Up when _list.SelectedIndex <= 0:
                _box.Focus();
                break;
            default:
                // Typing goes back to the box.
                if (!ctrl && e.Key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or Key.Space or Key.Back)
                {
                    _box.Focus();
                    return;
                }
                return;
        }
        e.Handled = true;
    }

    private void FocusSelected()
    {
        if (_list.SelectedItem is null) return;
        _list.ScrollIntoView(_list.SelectedItem);
        if (_list.ItemContainerGenerator.ContainerFromItem(_list.SelectedItem) is ListViewItem item) item.Focus();
        else _list.Focus();
    }

    private ListViewItem? ItemUnder(object source)
    {
        for (var d = source as DependencyObject; d is not null && d != _list; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is ListViewItem item) return item;
        return null;
    }

    /// <summary>Dragging lines out drops the files where they land (a folder, a mail, the desktop).</summary>
    private void OnDragMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        var now = e.GetPosition(_list);
        if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragStart = null;
        var paths = Selected().Select(r => r.FullPath).ToArray();
        if (paths.Length == 0) return;
        var data = new DataObject(DataFormats.FileDrop, paths);
        try { DragDrop.DoDragDrop(_list, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
    }

    // ---- Actions ----

    private List<FileRow> Selected() => _list.SelectedItems.OfType<FileRow>().ToList();

    private void OpenSelected()
    {
        var rows = Selected();
        if (rows.Count == 0 && _list.Items.Count > 0) rows = [(FileRow)_list.Items[0]];
        Popups.AllowAnyForeground();
        foreach (var row in rows.Take(15)) Launcher.Open(row.FullPath);
        if (rows.Count > 0) Hide();
    }

    private void OpenLocation()
    {
        if (Selected().FirstOrDefault() is not { } row) return;
        Popups.AllowAnyForeground();
        Popups.ShowInFolder(row.FullPath);
        Hide();
    }

    private void ToClipboard(bool cut)
    {
        var paths = Selected().Select(r => r.FullPath).ToArray();
        if (paths.Length == 0) return;
        try
        {
            var files = new StringCollection();
            files.AddRange(paths);
            var data = new DataObject();
            data.SetFileDropList(files);
            data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
            Clipboard.SetDataObject(data, copy: true);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException)
        {
            Log.Write($"File search: clipboard busy: {ex.Message}");
        }
    }

    private void CopyText(Func<FileRow, string> text)
    {
        var rows = Selected();
        if (rows.Count == 0) return;
        try { Clipboard.SetText(string.Join(Environment.NewLine, rows.Select(text))); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException) { Log.Write($"File search: clipboard busy: {ex.Message}"); }
    }

    private void Delete(bool permanently)
    {
        var paths = Selected().Select(r => r.FullPath).ToList();
        if (paths.Count == 0) return;
        // Windows asks and shows progress (and the Recycle Bin can bring them back); the list follows the drive.
        FileOps.Delete(paths, permanently);
        Dispatcher.BeginInvoke(Refresh, DispatcherPriority.Background);
    }

    private void Rename()
    {
        if (Selected() is not [var row]) return;
        var name = InputDialog.Ask(Strings.FsRenameTitle, Strings.FsRenamePrompt, row.Name, selectStemOnly: !row.IsFolder);
        if (string.IsNullOrWhiteSpace(name) || name == row.Name) return;
        try { FileOps.Rename(row.FullPath, name.Trim()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            MessageBox.Show(this, ex.Message, Strings.FsTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        Dispatcher.BeginInvoke(Refresh, DispatcherPriority.Background);
    }

    private void ShowMenu()
    {
        var rows = Selected();
        if (rows.Count == 0) return;
        var single = rows.Count == 1 ? rows[0] : null;
        var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft, Placement = PlacementMode.MousePoint, PlacementTarget = _list, MinWidth = 250 };
        if (single is null)
            menu.Items.Add(new MenuItem { Header = string.Format(CultureInfo.CurrentCulture, Strings.MenuSelectedCount, rows.Count), IsEnabled = false, FontWeight = FontWeights.SemiBold });
        var open = Item(single is null ? Strings.MenuOpenAll : Strings.MenuOpen, "", OpenSelected);
        open.FontWeight = FontWeights.SemiBold;
        menu.Items.Add(open);
        if (single is { IsFolder: false }) menu.Items.Add(OpenWithMenu(single.FullPath));
        menu.Items.Add(Item(Strings.FsOpenLocation, "", OpenLocation, single is not null));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Strings.MenuCut, "", () => ToClipboard(cut: true)));
        menu.Items.Add(Item(Strings.MenuCopy, "", () => ToClipboard(cut: false)));
        menu.Items.Add(Item(single is null ? Strings.MenuCopyPaths : Strings.MenuCopyPath, "", () => CopyText(r => $"\"{r.FullPath}\"")));
        menu.Items.Add(Item(Strings.FsCopyName, "", () => CopyText(r => r.Name)));
        menu.Items.Add(Item(Strings.MenuRename, "", Rename, single is not null));
        menu.Items.Add(Item(Strings.MenuDelete, "", () => Delete(permanently: false)));
        menu.Items.Add(Item(Strings.FsDeleteForever, "", () => Delete(permanently: true)));

        // The items other programs add (7-Zip, an antivirus, Send to…), for items of one folder.
        var paths = rows.Select(r => r.FullPath).ToList();
        if (rows.Select(r => r.Folder).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1
            && NewDesk.Platform.ShellMenu.For(paths, _handle) is { } shellMenu)
        {
            menu.Closed += (_, _) => Dispatcher.BeginInvoke(shellMenu.Dispose, DispatcherPriority.Background);
            menu.Items.Add(new Separator());
            if (ShellMenuItems.Fill(menu.Items, shellMenu.Entries, shellMenu, top: true) == 0) menu.Items.RemoveAt(menu.Items.Count - 1);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Strings.MenuProperties, "", () => Dispatcher.BeginInvoke(() => ShellVerbs.ShowProperties(paths, _handle))));
        menu.IsOpen = true;
    }

    private static MenuItem Item(string text, string glyph, Action action, bool enabled = true)
    {
        var item = new MenuItem
        {
            Header = text,
            IsEnabled = enabled,
            Icon = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 15, VerticalAlignment = VerticalAlignment.Center },
        };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>"Open with": the programs Windows suggests for the type, then Windows' own chooser.</summary>
    private MenuItem OpenWithMenu(string path)
    {
        var menu = new MenuItem
        {
            Header = Strings.MenuOpenWithShort,
            Icon = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 15 },
        };
        foreach (var app in ShellVerbs.OpenWithApps(path))
        {
            var id = app.Id;
            var item = new MenuItem { Header = app.Name };
            item.Click += (_, _) =>
            {
                Popups.AllowAnyForeground();
                if (!ShellVerbs.OpenWith(path, id)) ShellVerbs.ChooseOpenWith(path, _handle);
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        menu.Items.Add(Item(Strings.MenuChooseApp, "", () => Dispatcher.BeginInvoke(() => ShellVerbs.ChooseOpenWith(path, _handle))));
        return menu;
    }

    // ---- The key ----

    /// <summary>"Ctrl+Alt+F" for a combination.</summary>
    public static string KeyText(uint modifiers, uint key)
    {
        if (key == 0) return Strings.SetFileSearchKeyNone;
        var parts = new List<string>();
        if ((modifiers & GlobalHotkey.Control) != 0) parts.Add("Ctrl");
        if ((modifiers & GlobalHotkey.Alt) != 0) parts.Add("Alt");
        if ((modifiers & GlobalHotkey.Shift) != 0) parts.Add("Shift");
        if ((modifiers & GlobalHotkey.Win) != 0) parts.Add("Win");
        var k = KeyInterop.KeyFromVirtualKey((int)key);
        parts.Add(k switch
        {
            >= Key.D0 and <= Key.D9 => ((char)('0' + (k - Key.D0))).ToString(),
            Key.Space => "Space",
            Key.Oem3 => "`",
            _ => k.ToString(),
        });
        return string.Join("+", parts);
    }
}
