using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ManagedShell.ShellFolders;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// What the desktop has besides files: widgets the user put on a page, and folders that exist only on
/// screen (a group of icons shown as one tile, as on Android's home screen; nothing moves on disk).
/// </summary>
public partial class DesktopWindow
{
    private static readonly string ExtrasFile =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "desktop-extras.json");

    private const string FromGroupFormat = "NewDesk.FromGroup";

    private DesktopExtrasFile _extras = new();
    private DispatcherTimer? _saveExtras;
    private readonly Dictionary<string, FolderGroups> _groups = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>One folder's groups and the tiles that show them (next to the folder's files in the icon list).</summary>
    private sealed record FolderGroups(DesktopGroupSet Set, ObservableCollection<GroupTile> Tiles, CompositeCollection Items);

    private void InitExtras()
    {
        _extras = DesktopExtrasFile.Load(ExtrasFile);
        _saveExtras = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _saveExtras.Tick += (_, _) => SaveExtras();
        Action restyle = () => Dispatcher.BeginInvoke(RestyleExtras);
        Theme.Changed += restyle;
        Closed += (_, _) => Theme.Changed -= restyle;
    }

    private void ExtrasChanged()
    {
        _saveExtras?.Stop();
        _saveExtras?.Start();
    }

    private void SaveExtras()
    {
        _saveExtras?.Stop();
        // The groups of folders that are open now; the others as they were read.
        foreach (var (folder, groups) in _groups) _extras.Groups[folder] = groups.Set.Groups.ToList();
        try { _extras.Save(ExtrasFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Desktop: could not save widgets and folders: {ex.Message}");
        }
    }

    private void CleanupExtras()
    {
        if (_saveExtras?.IsEnabled == true) SaveExtras();
        _saveExtras?.Stop();
    }

    // =====================================================================
    // Folders that exist only on screen
    // =====================================================================

    /// <summary>The icon list of a folder: its files (without the grouped ones) and its group tiles.</summary>
    private CompositeCollection ItemsWithGroups(string path, ListCollectionView view, Predicate<object>? baseFilter)
    {
        var groups = GroupsOf(path);
        view.Filter = o => (baseFilter is null || baseFilter(o)) && !(o is ShellItem item && groups.Set.IsGrouped(KeyOf(item)));
        if (groups.Items.Count == 0)
        {
            groups.Items.Add(new CollectionContainer { Collection = view });
            groups.Items.Add(new CollectionContainer { Collection = groups.Tiles });
        }
        return groups.Items;
    }

    private DispatcherTimer? _redrawTiles;

    /// <summary>Redraws the tiles a moment after the folder's files changed (icons arrive one by one while it loads).</summary>
    private void RedrawTilesSoon(string path)
    {
        if (!_groups.TryGetValue(path, out var groups) || groups.Set.Groups.Count == 0) return;
        if (_redrawTiles is null)
        {
            _redrawTiles = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _redrawTiles.Tick += (_, _) =>
            {
                _redrawTiles.Stop();
                foreach (var folder in _groups.Keys.ToList()) SyncTiles(folder);
            };
        }
        _redrawTiles.Stop();
        _redrawTiles.Start();
    }

    private FolderGroups GroupsOf(string path)
    {
        if (_groups.TryGetValue(path, out var known)) return known;
        var set = new DesktopGroupSet(_extras.Groups.TryGetValue(path, out var saved) ? saved : null);
        var tiles = new ObservableCollection<GroupTile>();
        var items = new CompositeCollection();
        var groups = new FolderGroups(set, tiles, items);
        _groups[path] = groups;
        set.Changed += () =>
        {
            ExtrasChanged();
            if (_folders.TryGetValue(path, out var open)) open.View.Refresh();
            SyncTiles(path);
        };
        SyncTiles(path);
        return groups;
    }

    /// <summary>Makes the tiles match the groups, and redraws each tile's picture from its icons.</summary>
    private void SyncTiles(string path)
    {
        if (!_groups.TryGetValue(path, out var groups)) return;
        foreach (var gone in groups.Tiles.Where(t => !groups.Set.Groups.Contains(t.Group)).ToList())
        {
            groups.Tiles.Remove(gone);
            if (_grids.TryGetValue(path, out var grid)) grid.Forget(gone.Group.Key);
        }
        foreach (var group in groups.Set.Groups)
            if (groups.Tiles.All(t => t.Group != group)) groups.Tiles.Add(new GroupTile(group));
        foreach (var tile in groups.Tiles) tile.Redraw(MembersOf(path, tile.Group));
    }

    /// <summary>The group's icons that exist in the folder now, in the group's order.</summary>
    private List<ShellItem> MembersOf(string path, DesktopGroup group)
    {
        if (!_folders.TryGetValue(path, out var open)) return [];
        var files = open.Folder.Files.OfType<ShellItem>().ToList();
        return group.Members.Select(m => files.FirstOrDefault(f => string.Equals(KeyOf(f), m, StringComparison.OrdinalIgnoreCase)))
            .OfType<ShellItem>().ToList();
    }

    private static GroupTile? TileAt(ItemsControl list, DependencyObject? source) =>
        source is null ? null : (ItemsControl.ContainerFromElement(list, source) as ListBoxItem)?.DataContext as GroupTile;

    /// <summary>Makes a group of icons; its tile takes the place of <paramref name="at"/> (or the first icon's).</summary>
    private void Group(IReadOnlyList<string> keys, Cell? at)
    {
        if (_folder?.Path is not { } path || keys.Count < 2) return;
        var grid = GridFor(path);
        var cell = at ?? grid.CellOf(keys[0]);
        var group = GroupsOf(path).Set.Create(keys, Strings.GroupDefaultName);
        if (group is null) return;
        foreach (var key in keys) grid.Forget(key);
        grid.Move([(group.Key, cell)]);
        _panel?.InvalidateArrange();
        Log.Write($"Desktop: grouped {keys.Count} icons.");
    }

    /// <summary>Takes icons out of their group; they show next to the tile (or at <paramref name="at"/>).</summary>
    private void TakeOut(IReadOnlyList<string> keys, Cell? at)
    {
        if (_folder?.Path is not { } path) return;
        var groups = GroupsOf(path);
        var grid = GridFor(path);
        foreach (var key in keys)
        {
            var group = groups.Set.GroupOf(key);
            if (group is null) continue;
            var near = at ?? (grid.Has(group.Key) ? grid.CellOf(group.Key) : (Cell?)null);
            groups.Set.Remove(key);
            if (near is { } cell) _pending[(path, key)] = cell;
        }
        _panel?.InvalidateArrange();
    }

    private void Ungroup(GroupTile tile)
    {
        if (_folder?.Path is not { } path) return;
        var grid = GridFor(path);
        var near = grid.Has(tile.Group.Key) ? grid.CellOf(tile.Group.Key) : (Cell?)null;
        foreach (var key in tile.Group.Members.ToList())
            if (near is { } cell) _pending[(path, key)] = cell;
        GroupsOf(path).Set.Ungroup(tile.Group);
    }

    // ---- The tile on the desktop: press, drag to another place, right-click ----

    private GroupTile? _pressTile;
    private bool _movingTile;

    /// <summary>A press on a group tile. True when it was one (the icon code then does nothing more).</summary>
    private bool TileMouseDown(MouseButtonEventArgs e)
    {
        if (TileAt(Icons, e.OriginalSource as DependencyObject) is not { } tile) return false;
        if (e.ClickCount > 1)
        {
            // The first click already opened it.
            e.Handled = true;
            return true;
        }
        Icons.UnselectAll();
        Icons.SelectedItem = tile;
        _pressTile = tile;
        _movingTile = false;
        _pressPoint = e.GetPosition(this);
        Icons.CaptureMouse();
        Keyboard.Focus(Icons);
        e.Handled = true;
        return true;
    }

    private bool TileMouseMove(MouseEventArgs e)
    {
        if (_pressTile is null) return false;
        if (e.LeftButton != MouseButtonState.Pressed) { EndTileMove(null); return true; }
        var moved = e.GetPosition(this) - _pressPoint;
        if (!_movingTile && Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return true;
        _movingTile = true;
        if (_panel is not null) _panel.Marker = _panel.CellAt(e.GetPosition(_panel));
        return true;
    }

    private bool TileMouseUp(MouseButtonEventArgs e)
    {
        if (_pressTile is null) return false;
        EndTileMove(_movingTile && _panel is not null ? e.GetPosition(_panel) : null);
        e.Handled = true;
        return true;
    }

    private void EndTileMove(Point? drop)
    {
        var tile = _pressTile;
        var moving = _movingTile;
        _pressTile = null;
        _movingTile = false;
        if (Icons.IsMouseCaptured) Icons.ReleaseMouseCapture();
        if (_panel is not null) _panel.Marker = null;
        if (tile is null || _folder?.Path is not { } path || _panel is null) return;
        if (!moving)
        {
            // A plain click opens the folder, as on Android.
            OpenGroup(tile);
            return;
        }
        if (drop is not { } point) return;
        var grid = GridFor(path);
        if (_snap) grid.Move([(tile.Group.Key, _panel.CellAt(point))]);
        else
        {
            var spot = _panel.ClampSpot(new Point(point.X - IconPanel.CellWidth / 2, point.Y - 32));
            grid.MoveFree([(tile.Group.Key, _panel.CellOfSpot(spot), spot)]);
        }
        _panel.InvalidateArrange();
    }

    private void ShowGroupMenu(GroupTile tile)
    {
        var menu = NewMenu();
        var open = Item(Strings.GroupOpen, "", () => OpenGroup(tile));
        open.FontWeight = FontWeights.SemiBold;
        menu.Items.Add(open);
        menu.Items.Add(Item(Strings.GroupRename, "", () => OpenGroup(tile, rename: true)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Strings.GroupUngroup, "", () => Ungroup(tile)));
        menu.IsOpen = true;
    }

    // ---- Dropping icons onto an icon or a tile makes or fills a folder ----

    /// <summary>
    /// Icons dragged on their own page and let go on another icon (not a real folder) or on a tile: they
    /// go into a group with it, as on Android. True when that happened.
    /// </summary>
    private bool DropIntoGroup(DragEventArgs e, string[] files)
    {
        if (_ownDrag is not { } own || _folder?.Path is not { } path || !files.All(f => FileOps.SameFolder(Path.GetDirectoryName(f), path))) return false;
        var hit = InputHitTest(e.GetPosition(this)) as DependencyObject;
        var keys = files.Select(f => Path.GetFileName(Path.TrimEndingDirectorySeparator(f))).ToList();
        if (TileAt(Icons, hit) is { } tile)
        {
            var grid = GridFor(path);
            GroupsOf(path).Set.Add(tile.Group, keys);
            foreach (var key in keys) grid.Forget(key);
            _panel?.InvalidateArrange();
            return true;
        }
        if (ItemAt(hit) is { } target && !target.IsFolder && target.IsFileSystem && !files.Contains(target.Path, StringComparer.OrdinalIgnoreCase)
            && OverMiddle(e, target))
        {
            var targetKey = KeyOf(target);
            Group([targetKey, .. keys], GridFor(path).CellOf(targetKey));
            return true;
        }
        return false;
    }

    /// <summary>Only the middle of an icon groups; near its edges a drop just places the icons, as before.</summary>
    private bool OverMiddle(DragEventArgs e, ShellItem item)
    {
        if (Icons.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem container) return false;
        var p = e.GetPosition(container);
        var w = container.ActualWidth;
        var h = Math.Min(container.ActualHeight, 64);
        return p.X > w * 0.2 && p.X < w * 0.8 && p.Y > 0 && p.Y < h;
    }

    // ---- The open folder ----

    private Popup? _groupPopup;

    private void OpenGroup(GroupTile tile, bool rename = false)
    {
        if (_folder?.Path is not { } path) return;
        _groupPopup?.SetCurrentValue(Popup.IsOpenProperty, false);
        var theme = Theme.Current;
        var members = MembersOf(path, tile.Group);

        var name = new TextBox
        {
            Text = tile.Group.Name, FontSize = 16, FontWeight = FontWeights.SemiBold, HorizontalContentAlignment = HorizontalAlignment.Center,
            Background = Brushes.Transparent, Foreground = theme.Text, CaretBrush = theme.Text, BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = theme.MenuBorder, Margin = new Thickness(0, 0, 0, 12), Padding = new Thickness(4),
        };
        void CommitName() => GroupsOf(path).Set.Rename(tile.Group, name.Text);
        name.LostKeyboardFocus += (_, _) => CommitName();
        name.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitName(); Keyboard.ClearFocus(); e.Handled = true; } };

        var icons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var member in members) icons.Children.Add(GroupMember(tile, member, theme));

        var hint = new TextBlock { Text = Strings.GroupHint, FontSize = 11, Foreground = theme.SubtleText, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        var body = new StackPanel();
        body.Children.Add(name);
        body.Children.Add(icons);
        body.Children.Add(hint);
        var columns = Math.Clamp(members.Count, 3, theme.IsMac ? 5 : 4);
        var sheet = new Border
        {
            Width = columns * 92 + 44,
            Background = theme.SolidMenu,
            BorderBrush = theme.MenuBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(theme.IsMaterial ? 28 : theme.IsMac ? 20 : 8),
            Padding = new Thickness(20, 16, 20, 16),
            Child = body,
            FlowDirection = _rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.3 },
            Margin = new Thickness(16),
        };
        _groupPopup = new Popup
        {
            Child = sheet, Placement = PlacementMode.Center, PlacementTarget = WorkArea, StaysOpen = false,
            AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade,
        };
        _groupPopup.Closed += (_, _) => { CommitName(); HideTip(); };
        Activate(); // so the folder's name can be typed into
        _groupPopup.IsOpen = true;
        if (rename)
        {
            name.Focus();
            name.SelectAll();
        }
    }

    /// <summary>One icon in the open folder: a click opens it, a drag takes it out onto the desktop, right-click for more.</summary>
    private FrameworkElement GroupMember(GroupTile tile, ShellItem item, ShellTheme theme)
    {
        var picture = new Image { Source = item.ExtraLargeIcon, Width = 48, Height = 48, HorizontalAlignment = HorizontalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        var label = new TextBlock
        {
            Text = item.DisplayName, Foreground = theme.Text, FontSize = 12, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 34, Margin = new Thickness(0, 4, 0, 0),
        };
        var stack = new StackPanel { Width = 84 };
        stack.Children.Add(picture);
        stack.Children.Add(label);
        var cell = new Border
        {
            Child = stack, Padding = new Thickness(4, 8, 4, 6), Margin = new Thickness(2), Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(theme.IsMaterial ? 16 : 6), Cursor = Cursors.Hand,
        };
        cell.MouseEnter += (_, _) => { cell.Background = theme.Hover; TipSoon(cell, item); };
        cell.MouseLeave += (_, _) => { cell.Background = Brushes.Transparent; HideTip(); };
        cell.PreviewMouseDown += (_, _) => HideTip();
        var key = KeyOf(item);
        Point? press = null;
        cell.MouseLeftButtonDown += (_, e) => { press = e.GetPosition(this); cell.CaptureMouse(); e.Handled = true; };
        cell.MouseMove += (_, e) =>
        {
            if (press is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var moved = e.GetPosition(this) - start;
            if (Math.Abs(moved.X) < 8 && Math.Abs(moved.Y) < 8) return;
            press = null;
            cell.ReleaseMouseCapture();
            // Out of the folder: the folder closes so the desktop under it can take the icon.
            if (_groupPopup is not null) _groupPopup.IsOpen = false;
            var data = new DataObject(DataFormats.FileDrop, new[] { item.Path });
            data.SetData(FromGroupFormat, key);
            try { DragDrop.DoDragDrop(Icons, data, DragDropEffects.Move | DragDropEffects.Copy | DragDropEffects.Link); }
            catch (Exception ex) { Log.Write($"Desktop: drag out of a folder failed: {ex.Message}"); }
        };
        cell.MouseLeftButtonUp += (_, _) =>
        {
            if (press is null) return;
            press = null;
            cell.ReleaseMouseCapture();
            if (_groupPopup is not null) _groupPopup.IsOpen = false;
            Open([item]);
        };
        cell.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var menu = NewMenu();
            menu.PlacementTarget = cell;
            var open = Item(Strings.MenuOpen, "", () => { if (_groupPopup is not null) _groupPopup.IsOpen = false; Open([item]); });
            open.FontWeight = FontWeights.SemiBold;
            menu.Items.Add(open);
            menu.Items.Add(Item(Strings.GroupTakeOut, "", () =>
            {
                if (_groupPopup is not null) _groupPopup.IsOpen = false;
                TakeOut([key], null);
            }));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(Strings.MenuMoreOptions, "", () => Dispatcher.BeginInvoke(() => ShowClassicItemMenu([item]))));
            menu.IsOpen = true;
        };
        return cell;
    }

    // =====================================================================
    // Widgets
    // =====================================================================

    private readonly Dictionary<string, FrameworkElement> _widgetCards = [];

    /// <summary>Shows the current page's widgets (called when the page changes).</summary>
    private void ShowWidgets()
    {
        var page = Page.Id ?? "";
        foreach (var (id, card) in _widgetCards.ToList())
        {
            if (_extras.Widgets.Any(w => w.Id == id && w.PageId == page)) continue;
            WidgetLayer.Children.Remove(card);
            _widgetCards.Remove(id);
        }
        foreach (var widget in _extras.Widgets.Where(w => w.PageId == page))
            if (!_widgetCards.ContainsKey(widget.Id)) AddCard(widget);
        KeepAllOffIconsSoon();
    }

    private DispatcherTimer? _offIcons;

    /// <summary>
    /// A moment after a page shows (once its icons are laid out): a widget that sits on icons (from before
    /// widgets kept off them, or the icons came after) moves to the nearest place with none.
    /// </summary>
    private void KeepAllOffIconsSoon()
    {
        if (_offIcons is null)
        {
            _offIcons = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(2) };
            _offIcons.Tick += (_, _) =>
            {
                _offIcons.Stop();
                foreach (var (_, card) in _widgetCards.ToList())
                    if (card.Tag is PlacedWidget widget) KeepOffIcons(card, widget);
            };
        }
        _offIcons.Stop();
        _offIcons.Start();
    }

    /// <summary>Moves a card that covers icons or another widget to the nearest free place (it stays if there is none).</summary>
    private void KeepOffIcons(FrameworkElement card, PlacedWidget widget)
    {
        if (card.ActualWidth <= 0) return;
        var now = new Rect(Canvas.GetLeft(card), Canvas.GetTop(card), card.ActualWidth, card.ActualHeight);
        if (FreePlace(now, widget.Id) is not { } place || place == now) return;
        Canvas.SetLeft(card, place.X);
        Canvas.SetTop(card, place.Y);
        widget.X = place.X;
        widget.Y = place.Y;
        ExtrasChanged();
        Log.Write($"Desktop: moved a {widget.Kind} widget off the icons.");
    }

    /// <summary>The page's icons, each as the room it takes on the widgets' layer (a little smaller, so touching is fine).</summary>
    private List<Box> IconBoxes()
    {
        var boxes = new List<Box>();
        if (_panel is null || !_panel.IsLoaded || !WidgetLayer.IsLoaded) return boxes;
        GeneralTransform to;
        try { to = _panel.TransformToVisual(WidgetLayer); }
        catch (InvalidOperationException) { return boxes; }
        foreach (UIElement child in _panel.Children)
        {
            if (child.Visibility != Visibility.Visible || child.RenderSize.Width <= 0) continue;
            var slot = LayoutInformation.GetLayoutSlot((FrameworkElement)child);
            var rect = new Rect(slot.X, slot.Y, slot.Width, Math.Min(slot.Height, _panel.RowHeight));
            rect.Inflate(-6, -6);
            if (rect.IsEmpty) continue;
            var on = to.TransformBounds(rect);
            boxes.Add(new Box(on.X, on.Y, on.Width, on.Height));
        }
        return boxes;
    }

    /// <summary>
    /// The nearest place to <paramref name="wanted"/> where a widget covers no icon and no other widget (on the
    /// widgets' grid when it snaps). <paramref name="wanted"/> itself when it is free; null when no place is.
    /// </summary>
    private Rect? FreePlace(Rect wanted, string id)
    {
        var area = new Size(WidgetLayer.ActualWidth, WidgetLayer.ActualHeight);
        if (area.Width <= 0 || area.Height <= 0 || wanted.Width <= 0) return wanted;
        var blocked = IconBoxes();
        foreach (var (otherId, other) in _widgetCards)
        {
            if (otherId == id || other.ActualWidth <= 0) continue;
            blocked.Add(new Box(Canvas.GetLeft(other) + 2, Canvas.GetTop(other) + 2, Math.Max(0, other.ActualWidth - 4), Math.Max(0, other.ActualHeight - 4)));
        }
        if (blocked.Count == 0) return wanted;
        IEnumerable<double> xs, ys;
        if (SnapWidgets)
        {
            var w = wanted.Width;
            xs = Enumerable.Range(0, Cells.CountIn(area.Width)).Select(i => Cells.Margin + i * Cells.Pitch).Select(start => _rtl ? area.Width - start - w : start);
            ys = Enumerable.Range(0, Cells.CountIn(area.Height)).Select(i => Cells.Margin + i * Cells.Pitch);
        }
        else
        {
            xs = WidgetPlacement.Steps(area.Width, wanted.Width, 8);
            ys = WidgetPlacement.Steps(area.Height, wanted.Height, 8);
        }
        var box = WidgetPlacement.Nearest(new Box(wanted.X, wanted.Y, wanted.Width, wanted.Height), blocked, area.Width, area.Height, xs, ys);
        return box is { } b ? new Rect(b.X, b.Y, b.Width, b.Height) : null;
    }

    /// <summary>Whether a widget of the current page covers an icon cell of <paramref name="folder"/> (new and moved icons skip it).</summary>
    private bool WidgetCovers(string folder, Cell cell)
    {
        if (_panel is null || _widgetCards.Count == 0 || !WidgetLayer.IsLoaded) return false;
        if (!string.Equals(folder, FolderOf(Page), StringComparison.OrdinalIgnoreCase)) return false;
        var rect = _panel.RectOf(cell);
        rect.Inflate(-6, -6);
        Rect on;
        try { on = _panel.TransformToVisual(WidgetLayer).TransformBounds(rect); }
        catch (InvalidOperationException) { return false; }
        foreach (var card in _widgetCards.Values)
            if (card.ActualWidth > 0 && new Rect(Canvas.GetLeft(card), Canvas.GetTop(card), card.ActualWidth, card.ActualHeight).IntersectsWith(on)) return true;
        return false;
    }

    /// <summary>
    /// The widgets' own grid on the desktop, apart from the icons' grid: square cells a margin away from the
    /// screen's edges, so widgets line up with each other and never hug an edge (as on Android).
    /// </summary>
    private static readonly WidgetGrid Cells = new();

    /// <summary>Widgets snap to their grid: as set, or the other way round while Alt is held.</summary>
    private static bool SnapWidgets =>
        UiSettings.Current.WidgetsDesktopGrid != ((Keyboard.Modifiers & ModifierKeys.Alt) != 0);

    /// <summary>The smallest a card can be made in free sizing.</summary>
    private const double MinWidgetWidth = 72, MinWidgetHeight = 60;

    /// <summary>Puts a new widget on the current page: at <paramref name="at"/>, or at the top of the reading-end side.</summary>
    internal void AddWidget(WidgetKind kind, Point? at = null, PlacedWidget? like = null)
    {
        var widget = new PlacedWidget { Kind = kind, PageId = Page.Id ?? "", Size = WidgetSize.Small };
        // From the board: its own settings come along (the website's address and zoom, the pictures' folder).
        if (like is not null && like.Kind == kind)
        {
            widget.Url = like.Url;
            widget.Zoom = like.Zoom;
            widget.Mobile = like.Mobile;
            widget.LockToSite = like.LockToSite;
            widget.Folder = like.Folder;
            widget.Seconds = like.Seconds;
        }
        if (kind == WidgetKind.Web && widget.Url is not null) widget.Size = WidgetSize.Large;
        // A website: which one is asked first (nothing is added when the user cancels).
        else if (kind == WidgetKind.Web)
        {
            if (!WidgetViews.ChooseSite(widget)) return;
            widget.Size = WidgetSize.Large;
        }
        if (kind == WidgetKind.Mail) widget.Size = WidgetSize.Medium;
        var width = WidgetViews.SmallWidth + 2 * WidgetViews.CardPadding;
        var area = new Size(WidgetLayer.ActualWidth, WidgetLayer.ActualHeight);
        var point = at ?? new Point(_rtl ? 24 + 30 * (_widgetCards.Count % 5) : area.Width - width - 24 - 30 * (_widgetCards.Count % 5), 24 + 30 * (_widgetCards.Count % 5));
        widget.X = Math.Clamp(point.X, 0, Math.Max(0, area.Width - width));
        widget.Y = Math.Clamp(point.Y, 0, Math.Max(0, area.Height - 80));
        _extras.Widgets.Add(widget);
        AddCard(widget);
        if (_widgetCards.TryGetValue(widget.Id, out var added))
            added.Loaded += (_, _) => Dispatcher.BeginInvoke(() =>
            {
                SnapAndKeep(added, widget, size: true);
                // Not on top of icons: the nearest free place.
                if (_widgetCards.TryGetValue(widget.Id, out var now)) KeepOffIcons(now, widget);
            }, DispatcherPriority.Loaded);
        ExtrasChanged();
        Log.Write($"Desktop: added a {kind} widget.");
    }

    private void AddCard(PlacedWidget widget)
    {
        var card = WidgetCard(widget, ExtrasChanged, _rtl);
        Canvas.SetLeft(card, widget.X);
        Canvas.SetTop(card, widget.Y);
        HookWidgetMoves(card, widget);
        HookWidgetResize(card, widget);
        card.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowWidgetMenu(card, widget);
        };
        WidgetLayer.Children.Add(card);
        _widgetCards[widget.Id] = card;
    }

    /// <summary>
    /// A widget on its card, in the look's shape and colours, as big as the user made it. A grip in the
    /// card's bottom corner (on the reading-end side) resizes it.
    /// </summary>
    internal static Border WidgetCard(PlacedWidget widget, Action changed, bool rtl)
    {
        var theme = Theme.Current;
        var grip = new System.Windows.Shapes.Path
        {
            Name = "ResizeGrip",
            Data = Geometry.Parse("M 14,3 L 3,14 M 14,8 L 8,14 M 14,13 L 13,14"),
            Stroke = theme.SubtleText, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Width = 18, Height = 18, Margin = new Thickness(0, 0, -10, -10),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Fill = Brushes.Transparent, Cursor = rtl ? Cursors.SizeNESW : Cursors.SizeNWSE, Opacity = 0,
            ToolTip = Strings.WidgetResizeHint,
        };
        var inside = new Grid();
        inside.Children.Add(WidgetViews.Fitted(widget, changed));
        inside.Children.Add(grip);
        var card = new Border
        {
            Padding = new Thickness(WidgetViews.CardPadding),
            Background = WidgetBrush(theme),
            BorderBrush = theme.MenuBorder,
            BorderThickness = new Thickness(theme.IsMaterial ? 0 : 1),
            CornerRadius = new CornerRadius(theme.IsMaterial ? 28 : theme.IsMac ? 20 : 8),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.25 },
            FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Child = inside,
            Tag = widget,
        };
        SizeCard(card, widget);
        card.MouseEnter += (_, _) => grip.Opacity = 0.9;
        card.MouseLeave += (_, _) => { if (!grip.IsMouseCaptured) grip.Opacity = 0; };
        return card;
    }

    /// <summary>The card's size: the one the user dragged it to, else its layout's width and its content's height.</summary>
    private static void SizeCard(FrameworkElement card, PlacedWidget widget)
    {
        card.Width = widget.Width ?? WidgetViews.WidthOf(widget.Size) + 2 * WidgetViews.CardPadding;
        card.Height = widget.Height ?? double.NaN;
    }

    private static System.Windows.Shapes.Path? GripOf(FrameworkElement card) =>
        (card as Border)?.Child is Grid inside ? inside.Children.OfType<System.Windows.Shapes.Path>().FirstOrDefault() : null;

    /// <summary>The card again with fresh content (after a size that needs another layout, or a new picture folder).</summary>
    private void RebuildCard(FrameworkElement card, PlacedWidget widget)
    {
        WidgetLayer.Children.Remove(card);
        _widgetCards.Remove(widget.Id);
        AddCard(widget);
    }

    /// <summary>The card's brush: the look's panel colour, a little see-through over the wallpaper.</summary>
    private static Brush WidgetBrush(ShellTheme theme)
    {
        var color = theme.SolidMenu is SolidColorBrush solid ? solid.Color : theme.IsLight ? Color.FromRgb(0xF3, 0xF3, 0xF3) : Color.FromRgb(0x20, 0x20, 0x20);
        color.A = theme.Transparent ? (byte)(255 * (1 - theme.TransparencyLevel / 100.0 * 0.6)) : (byte)240;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>Whether a press on the card fell on something of its own (a button, a text box, the resize grip).</summary>
    private static bool OnControl(DependencyObject? source, FrameworkElement card, bool focusText, Action? activate = null)
    {
        for (var d = source; d is not null && d != card; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            // Typing into a widget (a note, a reminder): the desktop takes the keyboard, as when renaming.
            if (d is TextBoxBase && focusText) activate?.Invoke();
            if (d is ButtonBase or TextBoxBase or ScrollBar) return true;
            if (d is FrameworkElement { Name: "ResizeGrip" }) return true;
        }
        return false;
    }

    /// <summary>Dragging a widget by any spot that is not a button or a text box moves it.</summary>
    private void HookWidgetMoves(Border card, PlacedWidget widget)
    {
        Point? grab = null;
        var moved = false;
        card.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (OnControl(e.OriginalSource as DependencyObject, card, focusText: true, () => Activate())) return;
            // Measured on the desktop, not on the card: the card is laid out right to left in Hebrew,
            // so a point on it would count from its other side and the widget would jump.
            var at = e.GetPosition(WidgetLayer);
            grab = new Point(at.X - Canvas.GetLeft(card), at.Y - Canvas.GetTop(card));
            moved = false;
            card.CaptureMouse();
            e.Handled = true;
        };
        card.MouseMove += (_, e) =>
        {
            if (grab is not { } g || !card.IsMouseCaptured) return;
            var p = e.GetPosition(WidgetLayer);
            if (!moved && Math.Abs(p.X - g.X - Canvas.GetLeft(card)) < 3 && Math.Abs(p.Y - g.Y - Canvas.GetTop(card)) < 3) return;
            moved = true;
            var x = Math.Clamp(p.X - g.X, 0, Math.Max(0, WidgetLayer.ActualWidth - card.ActualWidth));
            var y = Math.Clamp(p.Y - g.Y, 0, Math.Max(0, WidgetLayer.ActualHeight - card.ActualHeight));
            Canvas.SetLeft(card, x);
            Canvas.SetTop(card, y);
            // Where it will land: the cell it snaps to, shown while dragging.
            // Where it will land: the cell it snaps to, or the nearest place beside it with no icons.
            var at = new Rect(x, y, card.ActualWidth, card.ActualHeight);
            if (SnapWidgets) at = SnappedRect(at);
            var free = FreePlace(at, widget.Id);
            ShowGhost(SnapWidgets || free != at ? free ?? at : null);
        };
        card.MouseLeftButtonUp += (_, _) =>
        {
            if (grab is null) return;
            grab = null;
            card.ReleaseMouseCapture();
            ShowGhost(null);
            if (!moved) return;
            if (SnapWidgets) SnapToCells(card, widget, size: false);
            // Widgets go only where there are no icons: the nearest free place, else back where it was.
            var place = FreePlace(new Rect(Canvas.GetLeft(card), Canvas.GetTop(card), card.ActualWidth, card.ActualHeight), widget.Id);
            Canvas.SetLeft(card, place?.X ?? widget.X);
            Canvas.SetTop(card, place?.Y ?? widget.Y);
            widget.X = Canvas.GetLeft(card);
            widget.Y = Canvas.GetTop(card);
            ExtrasChanged();
        };
        card.LostMouseCapture += (_, _) => { if (grab is not null && !card.IsMouseCaptured) { grab = null; ShowGhost(null); } };
    }

    /// <summary>
    /// The grip in the card's corner: dragging it makes the card bigger or smaller, by whole cells of the
    /// widgets' grid, or to any size when snapping is off (or Alt is held). The card's other corner stays.
    /// </summary>
    private void HookWidgetResize(Border card, PlacedWidget widget)
    {
        if (GripOf(card) is not { } grip) return;
        double anchor = 0, top = 0;
        var sizing = false;
        grip.MouseLeftButtonDown += (_, e) =>
        {
            var left = Canvas.GetLeft(card);
            // The corner that stays: the reading-start side (the right in Hebrew) and the top.
            anchor = _rtl ? left + card.ActualWidth : left;
            top = Canvas.GetTop(card);
            card.Width = card.ActualWidth;
            card.Height = card.ActualHeight;
            sizing = grip.CaptureMouse();
            e.Handled = true;
        };
        grip.MouseMove += (_, e) =>
        {
            if (!sizing || !grip.IsMouseCaptured) return;
            var p = e.GetPosition(WidgetLayer);
            var area = new Size(WidgetLayer.ActualWidth, WidgetLayer.ActualHeight);
            var width = Math.Clamp(_rtl ? anchor - p.X : p.X - anchor, MinWidgetWidth, Math.Max(MinWidgetWidth, _rtl ? anchor : area.Width - anchor));
            var height = Math.Clamp(p.Y - top, MinWidgetHeight, Math.Max(MinWidgetHeight, area.Height - top));
            var snap = SnapWidgets;
            if (snap)
            {
                width = Math.Min(Cells.SnapLength(width, area.Width), Math.Max(Cells.Cell, _rtl ? anchor : area.Width - anchor));
                height = Math.Min(Cells.SnapLength(height, area.Height), Math.Max(Cells.Cell, area.Height - top));
            }
            card.Width = width;
            card.Height = height;
            if (_rtl) Canvas.SetLeft(card, Math.Max(0, anchor - width));
            ShowSizeBadge(card, snap
                ? $"{Cells.CellsOf(width)} × {Cells.CellsOf(height)}"
                : $"{Math.Round(width)} × {Math.Round(height)}");
        };
        grip.MouseLeftButtonUp += (_, _) =>
        {
            if (!sizing) return;
            sizing = false;
            grip.ReleaseMouseCapture();
            ShowSizeBadge(null, null);
            // Grown over icons: moved to the nearest place it fits whole, else back to its size before.
            var place = FreePlace(new Rect(Canvas.GetLeft(card), Canvas.GetTop(card), card.Width, card.Height), widget.Id);
            if (place is { } p)
            {
                Canvas.SetLeft(card, p.X);
                Canvas.SetTop(card, p.Y);
            }
            else
            {
                SizeCard(card, widget);
                Canvas.SetLeft(card, widget.X);
                Canvas.SetTop(card, widget.Y);
                return;
            }
            var variant = WidgetViews.VariantOf(widget);
            widget.Width = card.Width;
            widget.Height = card.Height;
            widget.X = Canvas.GetLeft(card);
            widget.Y = Canvas.GetTop(card);
            // A width that calls for the widget's other layout (more lines, a bigger clock): drawn again.
            if (WidgetViews.VariantOf(widget) != variant && widget.Kind is not (WidgetKind.Web or WidgetKind.Mail)) RebuildCard(card, widget);
            ExtrasChanged();
        };
    }

    private System.Windows.Shapes.Rectangle? _ghost;
    private Border? _sizeBadge;

    /// <summary>The place a dragged widget will land on the widgets' grid (null hides it).</summary>
    private void ShowGhost(Rect? rect)
    {
        if (rect is not { } r)
        {
            if (_ghost is not null) _ghost.Visibility = Visibility.Collapsed;
            return;
        }
        if (_ghost is null)
        {
            var radius = Theme.Current.IsMaterial ? 28 : Theme.Current.IsMac ? 20 : 8;
            _ghost = new System.Windows.Shapes.Rectangle
            {
                RadiusX = radius, RadiusY = radius, StrokeThickness = 2, StrokeDashArray = [4, 3], IsHitTestVisible = false,
                Stroke = Brushes.White, Fill = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            };
            WidgetLayer.Children.Insert(0, _ghost);
        }
        _ghost.Width = r.Width;
        _ghost.Height = r.Height;
        Canvas.SetLeft(_ghost, r.X);
        Canvas.SetTop(_ghost, r.Y);
        _ghost.Visibility = Visibility.Visible;
    }

    /// <summary>The card's size while it is being resized, in cells or in points, shown beside its grip.</summary>
    private void ShowSizeBadge(FrameworkElement? card, string? text)
    {
        if (card is null || text is null)
        {
            if (_sizeBadge is not null) _sizeBadge.Visibility = Visibility.Collapsed;
            return;
        }
        if (_sizeBadge is null)
        {
            _sizeBadge = new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 3), IsHitTestVisible = false,
                Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x20, 0x20, 0x20)),
                Child = new TextBlock { Foreground = Brushes.White, FontSize = 12, FlowDirection = FlowDirection.LeftToRight },
            };
            WidgetLayer.Children.Add(_sizeBadge);
        }
        ((TextBlock)_sizeBadge.Child).Text = text;
        var left = Canvas.GetLeft(card);
        Canvas.SetLeft(_sizeBadge, _rtl ? Math.Max(0, left - 70) : left + card.Width + 6);
        Canvas.SetTop(_sizeBadge, Canvas.GetTop(card) + card.Height - 24);
        _sizeBadge.Visibility = Visibility.Visible;
        System.Windows.Controls.Panel.SetZIndex(_sizeBadge, 10);
    }

    /// <summary>Where a card at <paramref name="rect"/> lands on the widgets' grid.</summary>
    private Rect SnappedRect(Rect rect)
    {
        var area = new Size(WidgetLayer.ActualWidth, WidgetLayer.ActualHeight);
        var start = _rtl ? area.Width - rect.X - rect.Width : rect.X;
        var x = Cells.SnapStart(start, rect.Width, area.Width);
        var y = Cells.SnapStart(rect.Y, rect.Height, area.Height);
        return new Rect(_rtl ? area.Width - x - rect.Width : x, y, rect.Width, rect.Height);
    }

    /// <summary>
    /// Puts a card on the widgets' grid: its corner to the nearest cell (a margin from the edges), and with
    /// <paramref name="size"/> its size too, to whole cells.
    /// </summary>
    private void SnapToCells(FrameworkElement card, PlacedWidget widget, bool size)
    {
        var area = new Size(WidgetLayer.ActualWidth, WidgetLayer.ActualHeight);
        if (area.Width <= 0 || area.Height <= 0 || card.ActualWidth <= 0) return;
        if (size)
        {
            var variant = WidgetViews.VariantOf(widget);
            widget.Width = Cells.SnapLength(card.ActualWidth, area.Width);
            widget.Height = Cells.SnapLength(card.ActualHeight, area.Height);
            SizeCard(card, widget);
            // A website or the mail just grows with its card; others may need their other layout.
            if (WidgetViews.VariantOf(widget) != variant && widget.Kind is not (WidgetKind.Web or WidgetKind.Mail))
            {
                RebuildCard(card, widget);
                if (_widgetCards.TryGetValue(widget.Id, out var again)) card = again;
            }
        }
        var width = double.IsNaN(card.Width) ? card.ActualWidth : card.Width;
        var height = double.IsNaN(card.Height) ? card.ActualHeight : card.Height;
        var r = SnappedRect(new Rect(Canvas.GetLeft(card), Canvas.GetTop(card), width, height));
        Canvas.SetLeft(card, r.X);
        Canvas.SetTop(card, r.Y);
    }

    private void SnapAndKeep(FrameworkElement card, PlacedWidget widget, bool size = false)
    {
        if (!UiSettings.Current.WidgetsDesktopGrid) return;
        SnapToCells(card, widget, size);
        if (_widgetCards.TryGetValue(widget.Id, out var now)) card = now;
        widget.X = Canvas.GetLeft(card);
        widget.Y = Canvas.GetTop(card);
        ExtrasChanged();
    }

    /// <summary>Snapping to the widgets' grid was just turned on: the widgets line up, each to whole cells.</summary>
    private void SnapAllWidgets()
    {
        foreach (var (_, card) in _widgetCards.ToList())
            if (card.Tag is PlacedWidget widget) SnapAndKeep(card, widget, size: true);
    }

    /// <summary>The look changed: folder tiles and widget cards are drawn again in the new one.</summary>
    private void RestyleExtras()
    {
        foreach (var folder in _groups.Keys.ToList()) SyncTiles(folder);
        foreach (var card in _widgetCards.Values) WidgetLayer.Children.Remove(card);
        _widgetCards.Clear();
        ShowWidgets();
    }

    private void ShowWidgetMenu(Border card, PlacedWidget widget)
    {
        var menu = NewMenu();
        var title = Item(WidgetViews.NameOf(widget.Kind), WidgetViews.GlyphOf(widget.Kind), null, enabled: false);
        title.FontWeight = FontWeights.SemiBold;
        menu.Items.Add(title);
        menu.Items.Add(new Separator());
        foreach (var (size, text) in new[] { (WidgetSize.Small, Strings.WidgetSmall), (WidgetSize.Medium, Strings.WidgetMedium), (WidgetSize.Large, Strings.WidgetLarge) })
        {
            var item = Item(text, "", () =>
            {
                // One of the ready sizes: the size the user dragged it to goes.
                widget.Size = size;
                widget.Width = null;
                widget.Height = null;
                RebuildCard(card, widget);
                if (_widgetCards.TryGetValue(widget.Id, out var fresh))
                    fresh.Loaded += (_, _) => Dispatcher.BeginInvoke(() => SnapAndKeep(fresh, widget, size: true), DispatcherPriority.Loaded);
                ExtrasChanged();
            });
            item.IsChecked = widget.Width is null && widget.Size == size;
            menu.Items.Add(item);
        }
        var grid = Item(Strings.WidgetSnapToCells, "\uE80A", () =>
        {
            UiSettings.Current.WidgetsDesktopGrid = !UiSettings.Current.WidgetsDesktopGrid;
            UiSettings.Save();
        });
        grid.IsChecked = UiSettings.Current.WidgetsDesktopGrid;
        grid.ToolTip = Strings.WidgetSnapToCellsHint;
        menu.Items.Add(grid);
        // The widget's own options (a website's address, zoom and lock; the mail; the pictures' folder).
        var options = WidgetMenus.Options(widget, () =>
        {
            RebuildCard(card, widget);
            ExtrasChanged();
        }, (text, glyph, click) => Item(text, glyph, click));
        if (options.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var option in options) menu.Items.Add(option);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Strings.WidgetRemove, "", () =>
        {
            _extras.Widgets.Remove(widget);
            WidgetLayer.Children.Remove(card);
            _widgetCards.Remove(widget.Id);
            ExtrasChanged();
        }));
        menu.IsOpen = true;
    }

    /// <summary>The background menu's "Add widget" item.</summary>
    private MenuItem AddWidgetMenu(Point? at)
    {
        var add = Item(Strings.MenuAddWidget, "", null);
        foreach (var kind in WidgetViews.Offered)
        {
            var k = kind;
            add.Items.Add(Item(WidgetViews.NameOf(kind), WidgetViews.GlyphOf(kind), () => AddWidget(k, at)));
        }
        return add;
    }

    /// <summary>A widget dragged from the board: where it lands (its top-left a little up and back from the mouse).</summary>
    private bool DropWidget(DragEventArgs e, bool drop)
    {
        if (!e.Data.GetDataPresent(WidgetViews.DragFormat)) return false;
        e.Handled = true;
        e.Effects = DragDropEffects.Copy;
        if (!drop) return true;
        if (e.Data.GetData(WidgetViews.DragFormat) is string name && Enum.TryParse<WidgetKind>(name, out var kind))
        {
            var p = e.GetPosition(WidgetLayer);
            AddWidget(kind, new Point(p.X - 40, p.Y - 20), UiSettings.Current.WidgetsBoardItems.GetValueOrDefault(name));
        }
        return true;
    }
}

/// <summary>A folder tile on the desktop: the group's name and a picture of its first icons on a plate in the look's shape.</summary>
internal sealed class GroupTile(DesktopGroup group) : INotifyPropertyChanged
{
    public DesktopGroup Group { get; } = group;

    public string DisplayName => Group.Name;

    public ImageSource? ExtraLargeIcon { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    private IReadOnlyList<ShellItem> _members = [];
    private readonly List<ShellItem> _waiting = [];

    private void OnMemberChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(ShellItem.ExtraLargeIcon) or null or "")) return;
        if (sender is ShellItem { ExtraLargeIcon: null }) return;
        var members = _members;
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Redraw(members));
    }

    /// <summary>
    /// Draws the tile: Windows 11 a softly rounded square with four icons, Android a circle with four,
    /// Mac a rounded square with nine (like their folders).
    /// </summary>
    public void Redraw(IReadOnlyList<ShellItem> members)
    {
        // Windows hands out icons a moment after they are asked for: draw again when each arrives.
        foreach (var waiting in _waiting) waiting.PropertyChanged -= OnMemberChanged;
        _waiting.Clear();
        _members = members;
        foreach (var member in members.Take(9).Where(m => m.ExtraLargeIcon is null))
        {
            member.PropertyChanged += OnMemberChanged;
            _waiting.Add(member);
        }
        Draw(members.Select(m => m.ExtraLargeIcon).OfType<ImageSource>());
    }

    /// <summary>Draws the plate with up to four (Mac: nine) icons.</summary>
    public void Draw(IEnumerable<ImageSource> icons)
    {
        ExtraLargeIcon = Plate(icons);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ExtraLargeIcon)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
    }

    /// <summary>The plate itself, also for launch groups.</summary>
    internal static ImageSource Plate(IEnumerable<ImageSource> icons)
    {
        var theme = Theme.Current;
        const double size = 96;
        var drawing = new DrawingGroup();
        var plate = new SolidColorBrush(theme.IsLight ? Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x90, 0x30, 0x30, 0x30));
        var rim = new Pen(new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)), 1.5);
        Geometry shape = theme.IsMaterial
            ? new EllipseGeometry(new Point(size / 2, size / 2), size / 2 - 1, size / 2 - 1)
            : new RectangleGeometry(new Rect(1, 1, size - 2, size - 2), theme.IsMac ? 22 : 14, theme.IsMac ? 22 : 14);
        drawing.Children.Add(new GeometryDrawing(plate, rim, shape));
        var per = theme.IsMac ? 3 : 2;
        var inset = theme.IsMaterial ? 22.0 : 14.0;
        var gap = theme.IsMac ? 4.0 : 6.0;
        var icon = (size - 2 * inset - (per - 1) * gap) / per;
        var shown = icons.Take(per * per).ToList();
        for (var i = 0; i < shown.Count; i++)
        {
            var col = i % per;
            var row = i / per;
            drawing.Children.Add(new ImageDrawing(shown[i], new Rect(inset + col * (icon + gap), inset + row * (icon + gap), icon, icon)));
        }
        // Keeps the picture square even when fewer icons fill it.
        drawing.Children.Add(new GeometryDrawing(null, null, new RectangleGeometry(new Rect(0, 0, size, size))));
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
}
