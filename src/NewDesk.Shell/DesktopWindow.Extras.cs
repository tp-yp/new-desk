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
        _groupPopup.Closed += (_, _) => CommitName();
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
            CornerRadius = new CornerRadius(theme.IsMaterial ? 16 : 6), Cursor = Cursors.Hand, ToolTip = item.DisplayName,
        };
        cell.MouseEnter += (_, _) => cell.Background = theme.Hover;
        cell.MouseLeave += (_, _) => cell.Background = Brushes.Transparent;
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
    }

    /// <summary>Puts a new widget on the current page: at <paramref name="at"/>, or at the top of the reading-end side.</summary>
    internal void AddWidget(WidgetKind kind, Point? at = null)
    {
        var widget = new PlacedWidget { Kind = kind, PageId = Page.Id ?? "", Size = WidgetSize.Small };
        var width = WidgetViews.SmallWidth + 28;
        var area = new Size(WidgetLayer.ActualWidth, WidgetLayer.ActualHeight);
        var point = at ?? new Point(_rtl ? 24 + 30 * (_widgetCards.Count % 5) : area.Width - width - 24 - 30 * (_widgetCards.Count % 5), 24 + 30 * (_widgetCards.Count % 5));
        widget.X = Math.Clamp(point.X, 0, Math.Max(0, area.Width - width));
        widget.Y = Math.Clamp(point.Y, 0, Math.Max(0, area.Height - 80));
        _extras.Widgets.Add(widget);
        AddCard(widget);
        if (_widgetCards.TryGetValue(widget.Id, out var added))
            added.Loaded += (_, _) => Dispatcher.BeginInvoke(() => SnapAndKeep(added, widget), DispatcherPriority.Loaded);
        ExtrasChanged();
        Log.Write($"Desktop: added a {kind} widget.");
    }

    private void AddCard(PlacedWidget widget)
    {
        var card = WidgetCard(widget, ExtrasChanged, _rtl);
        Canvas.SetLeft(card, widget.X);
        Canvas.SetTop(card, widget.Y);
        HookWidgetMoves(card, widget);
        card.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowWidgetMenu(card, widget);
        };
        WidgetLayer.Children.Add(card);
        _widgetCards[widget.Id] = card;
    }

    /// <summary>A widget on its card, in the look's shape and colours.</summary>
    internal static Border WidgetCard(PlacedWidget widget, Action changed, bool rtl)
    {
        var theme = Theme.Current;
        return new Border
        {
            Width = (widget.Size == WidgetSize.Small ? WidgetViews.SmallWidth : WidgetViews.LargeWidth) + 28,
            Padding = new Thickness(14),
            Background = WidgetBrush(theme),
            BorderBrush = theme.MenuBorder,
            BorderThickness = new Thickness(theme.IsMaterial ? 0 : 1),
            CornerRadius = new CornerRadius(theme.IsMaterial ? 28 : theme.IsMac ? 20 : 8),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.25 },
            FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Child = WidgetViews.Create(widget, changed),
            Tag = widget,
        };
    }

    /// <summary>The card: the look's panel colour, a little see-through over the wallpaper.</summary>
    private static Brush WidgetBrush(ShellTheme theme)
    {
        var color = theme.SolidMenu is SolidColorBrush solid ? solid.Color : theme.IsLight ? Color.FromRgb(0xF3, 0xF3, 0xF3) : Color.FromRgb(0x20, 0x20, 0x20);
        color.A = theme.Transparent ? (byte)(255 * (1 - theme.TransparencyLevel / 100.0 * 0.6)) : (byte)240;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>Dragging a widget by any spot that is not a button or a text box moves it.</summary>
    private void HookWidgetMoves(Border card, PlacedWidget widget)
    {
        Point? grab = null;
        var moved = false;
        card.PreviewMouseLeftButtonDown += (_, e) =>
        {
            for (var d = e.OriginalSource as DependencyObject; d is not null && d != card; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            {
                // Typing into a widget (a note, a reminder): the desktop takes the keyboard, as when renaming.
                if (d is TextBoxBase) Activate();
                if (d is ButtonBase or TextBoxBase or ScrollBar) return;
            }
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
        };
        card.MouseLeftButtonUp += (_, _) =>
        {
            if (grab is null) return;
            grab = null;
            card.ReleaseMouseCapture();
            if (!moved) return;
            SnapToGrid(card);
            widget.X = Canvas.GetLeft(card);
            widget.Y = Canvas.GetTop(card);
            ExtrasChanged();
        };
    }

    /// <summary>
    /// With "align icons to grid" on, a widget's starting corner (top right in Hebrew) goes to the corner
    /// of the nearest icon cell, so widgets line up with the icons and each other.
    /// </summary>
    private void SnapToGrid(FrameworkElement card)
    {
        if (!_snap || _panel is null || !_panel.IsLoaded) return;
        var left = Canvas.GetLeft(card);
        var top = Canvas.GetTop(card);
        var width = card.ActualWidth;
        try
        {
            // The corner the icons count from, in the icon panel's own coordinates.
            var corner = WidgetLayer.TranslatePoint(new Point(_rtl ? left + width : left, top), _panel);
            var cell = _panel.CellAt(new Point(corner.X + IconPanel.CellWidth / 2, corner.Y + _panel.RowHeight / 2));
            var start = _panel.TranslatePoint(_panel.RectOf(cell).TopLeft, WidgetLayer);
            var x = _rtl ? start.X - width : start.X;
            Canvas.SetLeft(card, Math.Clamp(x, 0, Math.Max(0, WidgetLayer.ActualWidth - width)));
            Canvas.SetTop(card, Math.Clamp(start.Y, 0, Math.Max(0, WidgetLayer.ActualHeight - card.ActualHeight)));
        }
        catch (InvalidOperationException) { }
    }

    private void SnapAndKeep(FrameworkElement card, PlacedWidget widget)
    {
        SnapToGrid(card);
        widget.X = Canvas.GetLeft(card);
        widget.Y = Canvas.GetTop(card);
        ExtrasChanged();
    }

    /// <summary>"Align icons to grid" was just turned on: the widgets line up too.</summary>
    private void SnapAllWidgets()
    {
        foreach (var card in _widgetCards.Values)
            if (card.Tag is PlacedWidget widget) SnapAndKeep(card, widget);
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
        foreach (var (size, text) in new[] { (WidgetSize.Small, Strings.WidgetSmall), (WidgetSize.Large, Strings.WidgetLarge) })
        {
            var item = Item(text, "", () =>
            {
                if (widget.Size == size) return;
                widget.Size = size;
                WidgetLayer.Children.Remove(card);
                _widgetCards.Remove(widget.Id);
                AddCard(widget);
                ExtrasChanged();
            });
            item.IsChecked = widget.Size == size;
            menu.Items.Add(item);
        }
        if (widget.Kind == WidgetKind.Pictures)
        {
            menu.Items.Add(new Separator());
            void Rebuild()
            {
                WidgetLayer.Children.Remove(card);
                _widgetCards.Remove(widget.Id);
                AddCard(widget);
                ExtrasChanged();
            }
            menu.Items.Add(Item(Strings.WidgetPicturesChoose, "\uE8B7", () => { if (WidgetViews.ChoosePictureFolder(widget)) Rebuild(); }));
            var every = Item(Strings.WidgetPicturesEvery, "\uE916", null);
            foreach (var (seconds, text) in WidgetViews.PictureTimes)
            {
                var chosen = seconds;
                var time = Item(text, "", () =>
                {
                    if (widget.Seconds == chosen) return;
                    widget.Seconds = chosen;
                    Rebuild();
                });
                time.IsChecked = widget.Seconds == seconds;
                every.Items.Add(time);
            }
            menu.Items.Add(every);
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
            AddWidget(kind, new Point(p.X - 40, p.Y - 20));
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
        ExtraLargeIcon = image;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ExtraLargeIcon)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
    }
}
