using System.Collections;
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ManagedShell.ShellFolders;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>The desktop's icons: grid places, selecting, opening, renaming in place, clipboard, drag and drop.</summary>
public partial class DesktopWindow
{
    private static readonly string IconsFile =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "desktop-icons.json");

    private const double EdgeWidth = 44;

    private Dictionary<string, Dictionary<string, Cell>> _savedGrids = [];
    private readonly Dictionary<string, IconGrid> _grids = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Folder, string Key), Cell> _pending = [];
    private readonly Dictionary<(string Folder, string Key), FreeSpot> _pendingFree = [];
    private Dictionary<string, Dictionary<string, Cell>> _savedFree = [];

    private static readonly string FreeIconsFile =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "desktop-icons-free.json");

    /// <summary>Icons snap to the grid (settings: "align icons to grid"). Off: they stay where they are dropped.</summary>
    private bool _snap = true;
    private bool _widgetGrid = UiSettings.Current.WidgetsDesktopGrid;
    private (string Folder, string Key)? _renameWhenAppears;
    private DispatcherTimer _saveIcons = null!, _renameTimer = null!, _flipTimer = null!;
    private IconPanel? _panel;
    private int _rows = 0;

    // Pressing and dragging.
    private Point _pressPoint, _pressPanelPoint;
    private ShellItem? _pressItem, _deferredSelect, _renameCandidate;
    private bool _dragged;
    private int _flipDirection;
    private OwnDrag? _ownDrag;

    /// <summary>Icons being dragged by the user from this desktop: their folder, grid cells and where they showed.</summary>
    private sealed record OwnDrag(string Folder, Cell Primary, Point Press, List<(string Key, Cell Cell, Point TopLeft)> Items);

    private Renaming? _renaming;

    // Selecting with a rectangle drawn on empty space.
    private Point? _bandStart;
    private HashSet<ShellItem> _bandBase = [];
    private bool _bandToggles;

    private sealed record Renaming(ShellItem Item, TextBox Editor, TextBlock Label, string Extension, string Folder);

    private void InitIcons()
    {
        Icons.LostMouseCapture += (_, _) => { if (_bandStart is not null) EndBand(); };
        _savedGrids = IconGridFile.Load(IconsFile);
        _savedFree = IconGridFile.Load(FreeIconsFile);
        _saveIcons = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _saveIcons.Tick += (_, _) => SaveIcons();
        _renameTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime + 60) };
        _renameTimer.Tick += (_, _) =>
        {
            _renameTimer.Stop();
            if (_renameCandidate is { } item && Icons.SelectedItems.Count == 1 && Icons.SelectedItem == item) BeginRename(item);
            _renameCandidate = null;
        };
        // Holding dragged icons at the screen's side flips to the next page, as on Android.
        _flipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _flipTimer.Tick += (_, _) => { if (_flipDirection != 0) Step(_flipDirection); };
    }

    private void CleanupIcons()
    {
        _renameTimer.Stop();
        _flipTimer.Stop();
        if (_saveIcons.IsEnabled) SaveIcons();
        _saveIcons.Stop();
    }

    // ---- Grid places ----

    private static string KeyOf(ShellItem item) => item.IsFileSystem ? Path.GetFileName(Path.TrimEndingDirectorySeparator(item.Path)) : item.Path;

    private IconGrid GridFor(string folder)
    {
        if (_grids.TryGetValue(folder, out var grid)) return grid;
        grid = new IconGrid(_savedGrids.TryGetValue(folder, out var saved) ? saved : null,
            _savedFree.TryGetValue(folder, out var free) ? free.ToDictionary(f => f.Key, f => new FreeSpot(f.Value.Col, f.Value.Row), StringComparer.OrdinalIgnoreCase) : null);
        grid.SetRows(Math.Max(1, _rows));
        // New and moved icons don't go under the page's widgets.
        grid.Blocked = cell => WidgetCovers(folder, cell);
        grid.Changed += () => { _saveIcons.Stop(); _saveIcons.Start(); };
        _grids[folder] = grid;
        return grid;
    }

    private void SaveIcons()
    {
        _saveIcons.Stop();
        var all = new Dictionary<string, IReadOnlyDictionary<string, Cell>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (folder, cells) in _savedGrids) all[folder] = cells;
        foreach (var (folder, grid) in _grids) all[folder] = grid.Cells.ToDictionary(c => c.Key, c => c.Value, StringComparer.OrdinalIgnoreCase);
        // Free spots ([x, y]) go to a file of their own, in the same format.
        var free = new Dictionary<string, IReadOnlyDictionary<string, Cell>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (folder, spots) in _savedFree) free[folder] = spots;
        foreach (var (folder, grid) in _grids) free[folder] = grid.FreeSpots.ToDictionary(f => f.Key, f => new Cell(f.Value.X, f.Value.Y), StringComparer.OrdinalIgnoreCase);
        try
        {
            IconGridFile.Save(IconsFile, all);
            IconGridFile.Save(FreeIconsFile, free);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Desktop: could not save icon places: {ex.Message}");
        }
    }

    private void OnPanelLoaded(object sender, RoutedEventArgs e)
    {
        _panel = (IconPanel)sender;
        _panel.RowsAvailable = rows =>
        {
            if (rows == _rows) return;
            _rows = rows;
            foreach (var grid in _grids.Values) grid.SetRows(rows);
        };
        _panel.CellOf = item =>
        {
            if (_folder is null || _rows == 0) return default;
            if (item is GroupTile tile) return GridFor(_folder.Path).CellOf(tile.Group.Key);
            if (item is not ShellItem shellItem) return default;
            var key = KeyOf(shellItem);
            var grid = GridFor(_folder.Path);
            var cell = _pending.Remove((_folder.Path, key), out var wanted) ? grid.CellOf(key, wanted) : grid.CellOf(key);
            if (_pendingFree.Remove((_folder.Path, key), out var spot)) grid.SetFree(key, spot);
            return cell;
        };
        _panel.FreeOf = item =>
        {
            if (_snap || _folder is null || _rows == 0) return null;
            if (item is GroupTile tile) return GridFor(_folder.Path).FreeOf(tile.Group.Key);
            if (item is not ShellItem shellItem) return null;
            return GridFor(_folder.Path).FreeOf(KeyOf(shellItem));
        };
        ApplyDesktopSettings();
        _panel.InvalidateArrange();
    }

    private void OnPanelSizeChanged(object sender, SizeChangedEventArgs e) => _panel?.InvalidateArrange();

    private void OnFilesChanged(string folder, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is { } removed && e.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace
            && _grids.TryGetValue(folder, out var grid))
        {
            foreach (var item in removed.OfType<ShellItem>()) grid.Forget(KeyOf(item));
        }
        // A grouped file that was deleted or moved away leaves its group.
        if (e.OldItems is { } gone && e.Action is NotifyCollectionChangedAction.Remove && _groups.TryGetValue(folder, out var groups))
            foreach (var item in gone.OfType<ShellItem>()) groups.Set.Remove(KeyOf(item));
        RedrawTilesSoon(folder);
        if (e.NewItems is { } added && _renameWhenAppears is { } wanted && string.Equals(wanted.Folder, folder, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var item in added.OfType<ShellItem>())
            {
                if (!string.Equals(KeyOf(item), wanted.Key, StringComparison.OrdinalIgnoreCase)) continue;
                _renameWhenAppears = null;
                Dispatcher.BeginInvoke(() =>
                {
                    Icons.UnselectAll();
                    Icons.SelectedItem = item;
                    BeginRename(item);
                }, DispatcherPriority.Loaded);
            }
        }
    }

    /// <summary>Only what Explorer's desktop shows: files of the two Desktop folders and the chosen system icons.</summary>
    private static Predicate<object> WindowsDesktopFilter()
    {
        var settings = DesktopIconSettings.Read();
        string[] folders =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
        ];
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return o => o is ShellItem item && DesktopItems.Show(item.Path, folders, profile, c => settings.TryGetValue(c, out var v) ? v : null);
    }

    // ---- Selecting and opening ----

    private List<ShellItem> Selected() => Icons.SelectedItems.OfType<ShellItem>().ToList();

    private ShellItem? ItemAt(DependencyObject? source) =>
        source is null ? null : (ItemsControl.ContainerFromElement(Icons, source) as ListBoxItem)?.DataContext as ShellItem;

    private void OnItemDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || _renaming is not null) return;
        e.Handled = true;
        _renameTimer.Stop();
        _renameCandidate = null;
        Open(Selected());
    }

    /// <summary>Opens items the way a double-click on Explorer's desktop does (their default action).</summary>
    private void Open(IReadOnlyList<ShellItem> items)
    {
        if (items.Count == 0 || _folder is null) return;
        Popups.AllowAnyForeground();
        // Folders go to Files when it is in use; anything else opens as on Explorer's desktop.
        if (FilesApp.InUse && items.All(i => System.IO.Directory.Exists(i.Path)))
        {
            foreach (var item in items) FilesApp.TryOpenFolder(item.Path);
            return;
        }
        try { _ = new ShellItemContextMenu([.. items], _folder, _handle, null, false); }
        catch (Exception ex) { Log.Write($"Desktop: could not open {items[0].Path}: {ex.Message}"); }
    }

    private void OnIconsMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_renaming is { } renaming)
        {
            if (renaming.Editor.IsAncestorOf((DependencyObject)e.OriginalSource) || renaming.Editor == e.OriginalSource) return;
            EndRename(commit: true);
        }
        _renameTimer.Stop();
        if (TileMouseDown(e)) return;
        _pressPoint = e.GetPosition(this);
        _pressPanelPoint = _panel is not null ? e.GetPosition(_panel) : default;
        _dragged = false;
        var item = ItemAt(e.OriginalSource as DependencyObject);
        if (item is not null && IsCheckBox(e.OriginalSource as DependencyObject))
        {
            // The icon's check box adds it to the selection or takes it out, keeping the others (like Ctrl+click).
            if (Icons.SelectedItems.Contains(item)) Icons.SelectedItems.Remove(item);
            else Icons.SelectedItems.Add(item);
            _pressItem = null;
            _renameCandidate = null;
            _deferredSelect = null;
            e.Handled = true;
            Keyboard.Focus(Icons);
            return;
        }
        _pressItem = item;
        var plain = Keyboard.Modifiers == ModifierKeys.None;
        // A second, slow click on the one selected icon renames it, as on Windows.
        _renameCandidate = item is not null && plain && IsActive && e.ClickCount == 1
                           && Icons.SelectedItems.Count == 1 && Icons.SelectedItem == item ? item : null;
        _deferredSelect = null;
        if (item is null)
        {
            // A press on empty space clears the selection (Ctrl keeps it) and starts a selection rectangle.
            var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (!ctrl) Icons.UnselectAll();
            if (_panel is not null && e.ClickCount == 1)
            {
                _bandStart = e.GetPosition(_panel);
                _bandToggles = ctrl;
                _bandBase = ctrl ? Selected().ToHashSet() : [];
                Icons.CaptureMouse();
                e.Handled = true;
            }
        }
        else if (plain && e.ClickCount == 1 && Icons.SelectedItems.Count > 1 && Icons.SelectedItems.Contains(item))
        {
            // Keep a group selected while it may be dragged; a plain click selects just this one on release.
            _deferredSelect = item;
            e.Handled = true;
        }
        Keyboard.Focus(Icons);
    }

    private void OnIconsMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (TileMouseUp(e)) return;
        if (_bandStart is not null)
        {
            EndBand();
            e.Handled = true;
            return;
        }
        if (_dragged) return;
        if (_deferredSelect is { } only)
        {
            Icons.UnselectAll();
            Icons.SelectedItem = only;
            _deferredSelect = null;
        }
        if (_renameCandidate is not null) _renameTimer.Start();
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
                DeleteItems(items, permanently: shift);
                break;
            case Key.F2 when items.Count == 1:
                BeginRename(items[0]);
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
            case Key.Apps:
            case Key.F10 when shift:
                // The menu key / Shift+F10: the right-click menu of the selection, or of the desktop.
                if (items.Count > 0) ShowItemMenu(items, classic: false);
                else ShowBackgroundMenu(classic: false);
                break;
            case Key.Escape:
                Icons.UnselectAll();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private static void DeleteItems(IReadOnlyList<ShellItem> items, bool permanently)
    {
        var paths = items.Where(i => i.IsFileSystem).Select(i => i.Path).ToList();
        if (paths.Count > 0) FileOps.Delete(paths, permanently);
    }

    private void Refresh()
    {
        EndRename(commit: false);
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

    // ---- Renaming in place ----

    private void BeginRename(ShellItem item)
    {
        EndRename(commit: true);
        if (!item.IsFileSystem || _folder is null) return;
        if (Icons.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem container) return;
        var presenter = FindChild<ContentPresenter>(container);
        if (presenter?.ContentTemplate?.FindName("Editor", presenter) is not TextBox editor
            || presenter.ContentTemplate.FindName("Label", presenter) is not TextBlock label) return;

        var path = item.Path;
        var fileName = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var shown = item.DisplayName;
        // When Windows hides the extension (shortcuts always, other files by the user's choice), the name
        // to edit is the shown one and the extension is kept, as Explorer does.
        var hiddenExtension = !item.IsFolder && !string.Equals(shown, fileName, StringComparison.OrdinalIgnoreCase)
                              && string.Equals(shown, Path.GetFileNameWithoutExtension(fileName), StringComparison.OrdinalIgnoreCase)
            ? Path.GetExtension(fileName) : "";
        var text = hiddenExtension.Length > 0 ? shown : fileName;

        _renaming = new Renaming(item, editor, label, hiddenExtension, _folder.Path);
        editor.Text = text;
        label.Visibility = Visibility.Hidden;
        editor.Visibility = Visibility.Visible;
        Activate();
        editor.Focus();
        Keyboard.Focus(editor);
        // Like Explorer: renaming "report.docx" selects "report" only.
        var dot = hiddenExtension.Length == 0 && !item.IsFolder ? text.LastIndexOf('.') : -1;
        if (dot > 0) editor.Select(0, dot);
        else editor.SelectAll();
    }

    private void OnEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { EndRename(commit: true); e.Handled = true; }
        else if (e.Key == Key.Escape) { EndRename(commit: false); e.Handled = true; }
    }

    private void OnEditorLostFocus(object sender, KeyboardFocusChangedEventArgs e) => EndRename(commit: true);

    private void EndRename(bool commit)
    {
        if (_renaming is not { } r) return;
        _renaming = null;
        r.Editor.Visibility = Visibility.Collapsed;
        r.Label.Visibility = Visibility.Visible;
        if (Icons.IsKeyboardFocusWithin || r.Editor.IsKeyboardFocusWithin) Keyboard.Focus(Icons);
        if (!commit) return;

        var oldName = Path.GetFileName(Path.TrimEndingDirectorySeparator(r.Item.Path));
        var newName = r.Editor.Text.Trim() + r.Extension;
        if (string.Equals(newName, oldName, StringComparison.Ordinal) || r.Editor.Text.Trim().Length == 0) return;
        if (!FileOps.IsValidName(newName))
        {
            MessageBox.Show(Strings.DesktopBadName, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        // The renamed icon keeps its place.
        if (_grids.TryGetValue(r.Folder, out var grid) && grid.Has(oldName)) _pending[(r.Folder, newName)] = grid.CellOf(oldName);
        FileOps.Rename(r.Item.Path, newName);
    }

    private void CreateFolder(Cell? at, Point? point)
    {
        if (_folder?.Path is not { } folder || !Directory.Exists(folder)) return;
        var name = FileOps.FreeName(folder, Strings.DesktopNewFolderName);
        try
        {
            if (at is { } cell) _pending[(folder, name)] = cell;
            if (!_snap && point is { } p && _panel is not null)
            {
                var spot = _panel.ClampSpot(new Point(p.X - IconPanel.CellWidth / 2, p.Y - 24));
                _pending[(folder, name)] = _panel.CellOfSpot(spot);
                _pendingFree[(folder, name)] = spot;
            }
            _renameWhenAppears = (folder, name);
            Directory.CreateDirectory(Path.Combine(folder, name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _renameWhenAppears = null;
            Log.Write($"Desktop: could not create a folder: {ex.Message}");
            MessageBox.Show(ex.Message, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found) return found;
            if (FindChild<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    // ---- Clipboard ----

    private static void ToClipboard(IReadOnlyList<ShellItem> items, bool cut)
    {
        var paths = items.Where(i => i.IsFileSystem).Select(i => i.Path).ToArray();
        if (paths.Length == 0) return;
        try
        {
            var files = new StringCollection();
            files.AddRange(paths);
            var data = new DataObject();
            data.SetFileDropList(files);
            // Tells Explorer, Files and NewDesk whether pasting should move (cut) or copy.
            data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
            Clipboard.SetDataObject(data, copy: true);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException)
        {
            Log.Write($"Desktop: clipboard busy: {ex.Message}");
        }
    }

    private static void CopyPaths(IReadOnlyList<ShellItem> items)
    {
        try { Clipboard.SetText(string.Join(Environment.NewLine, items.Select(i => $"\"{i.Path}\""))); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException) { Log.Write($"Desktop: clipboard busy: {ex.Message}"); }
    }

    private static bool ClipboardHasFiles()
    {
        try { return Clipboard.ContainsFileDropList(); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException) { return false; }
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
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException)
        {
            Log.Write($"Desktop: clipboard busy: {ex.Message}");
        }
    }

    // ---- Drag and drop ----

    private void EndBand()
    {
        _bandStart = null;
        _bandBase = [];
        if (_panel is not null) _panel.Band = null;
        if (Icons.IsMouseCaptured) Icons.ReleaseMouseCapture();
    }

    /// <summary>Selects the icons the rectangle touches (with Ctrl: flips them, keeping the rest).</summary>
    private void UpdateBand(Point to)
    {
        if (_bandStart is not { } from || _panel is null) return;
        var band = new Rect(from, to);
        if (band.Width < 3 && band.Height < 3) return;
        _panel.Band = band;
        foreach (var data in Icons.Items)
        {
            if (data is not ShellItem item || Icons.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem container) continue;
            bool hit;
            try { hit = band.IntersectsWith(container.TransformToAncestor(_panel).TransformBounds(new Rect(container.RenderSize))); }
            catch (InvalidOperationException) { continue; }
            var wanted = _bandToggles ? _bandBase.Contains(item) ^ hit : hit;
            var selected = Icons.SelectedItems.Contains(item);
            if (wanted && !selected) Icons.SelectedItems.Add(item);
            else if (!wanted && selected) Icons.SelectedItems.Remove(item);
        }
    }

    private void OnIconsMouseMove(object sender, MouseEventArgs e)
    {
        if (TileMouseMove(e)) return;
        if (_bandStart is not null)
        {
            if (e.LeftButton != MouseButtonState.Pressed) EndBand();
            else if (_panel is not null) UpdateBand(e.GetPosition(_panel));
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed || _pressItem is null || _ownDrag is not null || _renaming is not null) return;
        var moved = e.GetPosition(this) - _pressPoint;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var pressed = _pressItem;
        _pressItem = null;
        _dragged = true;
        _renameCandidate = null;
        _deferredSelect = null;
        if (!Icons.SelectedItems.Contains(pressed))
        {
            Icons.UnselectAll();
            Icons.SelectedItem = pressed;
        }
        var items = Selected().Where(i => i.IsFileSystem).ToList();
        if (items.Count == 0 || _folder is null) return;
        var grid = GridFor(_folder.Path);
        _ownDrag = new OwnDrag(_folder.Path, grid.CellOf(KeyOf(pressed)), _pressPanelPoint,
            items.Select(i => (KeyOf(i), grid.CellOf(KeyOf(i)), TopLeftOf(i))).ToList());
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
            _ownDrag = null;
            StopDragFeedback();
        }
    }

    /// <summary>Where a drop would go: a page dot (that page's folder), a folder icon, or this page at a grid cell.</summary>
    private (string Folder, Cell? Cell)? DropTarget(DragEventArgs e, string[] files)
    {
        var hit = InputHitTest(e.GetPosition(this)) as DependencyObject;
        for (var d = hit; d is not null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : null)
        {
            if (d is FrameworkElement { DataContext: PageDot dot } && Dots.IsAncestorOf(d))
            {
                var folder = FolderOf(_set.Pages[dot.Index]);
                return Directory.Exists(folder) ? (folder, null) : null;
            }
        }
        var over = ItemAt(hit);
        if (over is { IsFolder: true, IsFileSystem: true } && !files.Contains(over.Path, StringComparer.OrdinalIgnoreCase)) return (over.Path, null);
        if (_folder?.Path is not { } path || !Directory.Exists(path) || _panel is null) return null;
        return (path, _panel.CellAt(e.GetPosition(_panel)));
    }

    private static DragDropEffects ChooseEffect(DragEventArgs e, string[] files, string target)
    {
        var allowed = e.AllowedEffects;
        // Icons dragged around on their own page just move to another place.
        if (files.All(f => FileOps.SameFolder(Path.GetDirectoryName(f), target)))
            return (allowed & DragDropEffects.Move) != 0 ? DragDropEffects.Move : DragDropEffects.Copy & allowed;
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
        if (DropWidget(e, drop: false)) return;
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        UpdateFlip(e);
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files || DropTarget(e, files) is not { } target)
        {
            if (_panel is not null) _panel.Marker = null;
            return;
        }
        e.Effects = ChooseEffect(e, files, target.Folder);
        // Without grid alignment the icons land right under the mouse, so no cell is marked.
        if (_panel is not null) _panel.Marker = e.Effects != DragDropEffects.None && _snap ? target.Cell : null;
    }

    private void OnDragLeave(object sender, DragEventArgs e) => StopDragFeedback();

    /// <summary>Dragging icons to the left or right edge of the screen and holding there flips pages.</summary>
    private void UpdateFlip(DragEventArgs e)
    {
        var x = e.GetPosition(WorkArea).X;
        var width = WorkArea.ActualWidth;
        var side = x < EdgeWidth ? -1 : x > width - EdgeWidth ? 1 : 0;
        // In right-to-left the next page is on the left.
        var direction = _set.Count < 2 ? 0 : _rtl ? -side : side;
        if (direction == _flipDirection) return;
        _flipDirection = direction;
        _flipTimer.Stop();
        if (direction != 0) _flipTimer.Start();
    }

    private void StopDragFeedback()
    {
        _flipDirection = 0;
        _flipTimer.Stop();
        if (_panel is not null) _panel.Marker = null;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        StopDragFeedback();
        if (DropWidget(e, drop: true)) return;
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } dropped) return;
        // Onto another icon or a folder tile: a folder on screen only, as on Android.
        if (DropIntoGroup(e, dropped))
        {
            e.Effects = DragDropEffects.Move;
            return;
        }
        // Out of an open folder: the icon leaves its group and lands where it was dropped.
        if (e.Data.GetData(FromGroupFormat) is string fromGroup) TakeOut([fromGroup], null);
        var files = dropped;
        if (DropTarget(e, files) is not { } target) return;
        var effect = ChooseEffect(e, files, target.Folder);
        e.Effects = effect;
        if (effect == DragDropEffects.None) return;

        var own = _ownDrag is { } drag && FileOps.SameFolder(drag.Folder, Path.GetDirectoryName(files[0])) ? drag : null;
        // Where each icon should land: the drop cell, and for a dragged group the same spacing as before.
        List<(string Key, Cell Cell)> places = [];
        if (target.Cell is { } at)
        {
            places = own is not null
                ? own.Items.Select(i => (i.Key, new Cell(at.Col + i.Cell.Col - own.Primary.Col, at.Row + i.Cell.Row - own.Primary.Row))).ToList()
                : files.Select(f => (Path.GetFileName(Path.TrimEndingDirectorySeparator(f)), at)).ToList();
        }

        // Without grid alignment: the exact spots, keeping the dragged group's shape.
        List<(string Key, Cell Cell, FreeSpot Spot)> spots = [];
        if (!_snap && target.Cell is not null && _panel is not null)
        {
            var drop = e.GetPosition(_panel);
            if (own is not null)
            {
                var shift = drop - own.Press;
                spots = own.Items.Select(i => (i.Key, Spot: _panel.ClampSpot(i.TopLeft + shift)))
                    .Select(i => (i.Key, _panel.CellOfSpot(i.Spot), i.Spot)).ToList();
            }
            else
            {
                // Files from elsewhere: centred under the mouse, several fanned out a little, as on Windows.
                spots = files.Select((f, n) => (Key: Path.GetFileName(Path.TrimEndingDirectorySeparator(f)),
                        Spot: _panel.ClampSpot(new Point(drop.X - IconPanel.CellWidth / 2 + n * 16, drop.Y - 32 + n * 16))))
                    .Select(i => (i.Key, _panel.CellOfSpot(i.Spot), i.Spot)).ToList();
            }
        }

        if (files.All(f => FileOps.SameFolder(Path.GetDirectoryName(f), target.Folder)))
        {
            // Moved within the page: only the places change.
            if (spots.Count > 0) GridFor(target.Folder).MoveFree(spots);
            else if (places.Count > 0) GridFor(target.Folder).Move(places);
            _panel?.InvalidateArrange();
            return;
        }
        foreach (var (key, cell) in places) _pending[(target.Folder, key)] = cell;
        foreach (var (key, cell, spot) in spots)
        {
            _pending[(target.Folder, key)] = cell;
            _pendingFree[(target.Folder, key)] = spot;
        }
        if (effect == DragDropEffects.Move) FileOps.Move(files, target.Folder);
        else FileOps.Copy(files, target.Folder);
    }

    /// <summary>Where the icon shows now (its top-left corner in the icon panel).</summary>
    private Point TopLeftOf(ShellItem item)
    {
        if (_folder is null) return default;
        var grid = GridFor(_folder.Path);
        var key = KeyOf(item);
        if (!_snap && grid.FreeOf(key) is { } spot) return new Point(spot.X, spot.Y);
        var cell = grid.CellOf(key);
        return _panel?.RectOf(cell).TopLeft ?? default;
    }

    /// <summary>Whether the press was on an icon's check box.</summary>
    private static bool IsCheckBox(DependencyObject? source)
    {
        for (var d = source; d is not null and not ListBoxItem; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is FrameworkElement { Name: "Check" }) return true;
        return false;
    }

    // ---- Settings ----

    /// <summary>Check boxes, grid alignment and the page bar's size, from NewDesk's settings.</summary>
    private void ApplyDesktopSettings()
    {
        var s = UiSettings.Current;
        var scale = s.PageBarScale;
        PageBar.LayoutTransform = scale == 1 ? Transform.Identity : new ScaleTransform(scale, scale);
        NameToast.Margin = new Thickness(0, 0, 0, 12 + 28 * scale);
        // A plain text mark the icon template's triggers compare against (see DesktopWindow.xaml).
        Icons.Tag = s.DesktopCheckBoxes ? "checks" : null;
        var snapChanged = _snap != s.DesktopAlignToGrid;
        _snap = s.DesktopAlignToGrid;
        // Widgets have a grid of their own (not the icons'): turning it on lines them up.
        if (_widgetGrid != s.WidgetsDesktopGrid)
        {
            _widgetGrid = s.WidgetsDesktopGrid;
            if (_widgetGrid) Dispatcher.BeginInvoke(SnapAllWidgets, DispatcherPriority.Loaded);
        }
        if (_panel is null) return;
        // The page bar is 20 high and 8 above the bottom; a little room is kept above it.
        var reserve = 8 + 20 * scale + 6;
        if (snapChanged || Math.Abs(_panel.BottomReserve - reserve) > 0.1)
        {
            _panel.BottomReserve = reserve;
            _panel.InvalidateMeasure();
            _panel.InvalidateArrange();
        }
    }

    // ---- Self-check ----

    /// <summary>For the CI self-check: reads Windows' desktop folder the same way a page does, without showing anything.</summary>
    public static int CountDesktopItems()
    {
        using var folder = new ShellFolder(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), 0, loadAsync: false, watchChanges: false);
        var filter = WindowsDesktopFilter();
        return folder.Files.Count(f => filter(f));
    }
}

/// <summary>Folders first, then by name the way Explorer sorts ("2" before "10"). Used for icons that have no place yet.</summary>
internal sealed class IconOrder : IComparer
{
    public static readonly IconOrder Instance = new();

    public int Compare(object? x, object? y)
    {
        if (x is not ShellItem a || y is not ShellItem b) return 0;
        if (a.IsFileSystem != b.IsFileSystem) return a.IsFileSystem ? 1 : -1; // system icons (Recycle Bin) first, as on Windows
        if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
        return FileOps.CompareNames(a.DisplayName, b.DisplayName);
    }
}
