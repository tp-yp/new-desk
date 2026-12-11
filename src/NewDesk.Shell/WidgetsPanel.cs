using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// NewDesk's widgets board, opened from its button on the bar: a greeting with the time and both
/// dates, the computer's state (processor, memory, drive, battery), the newest notifications, and a
/// note of the user's own that is kept between sessions. Everything is read on this computer; nothing
/// is fetched from the internet.
/// </summary>
internal sealed class WidgetsPanel : PanelWindow
{
    private static readonly string NotesFile =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "notes.txt");

    private readonly SystemStatus _status;
    private readonly MachineLoad _load = new();
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _saveNotes;

    private readonly TextBlock _greeting = new() { FontSize = 13 };
    private readonly TextBlock _time = new() { FontSize = 40, FontWeight = FontWeights.Light };
    private readonly TextBlock _date = new() { FontSize = 14 };
    private readonly TextBlock _hebrewDate = new() { FontSize = 13 };
    private readonly (TextBlock Value, Border Fill) _cpu, _memory, _disk, _battery;
    private readonly FrameworkElement _batteryRow;
    private readonly StackPanel _notifications = new();
    private readonly TextBlock _weather = new() { FontSize = 14, Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _headlines = new();
    private readonly TextBlock _headlinesUpdated = new() { FontSize = 11, Margin = new Thickness(0, -4, 0, 6) };
    private readonly TextBox _notes;

    public WidgetsPanel(SystemStatus status)
    {
        Kind = PanelKind.Widgets;
        Title = "NewDesk widgets";
        Width = 400;
        _status = status;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/NewDesk.Shell;component/PanelStyles.xaml") });

        var page = new StackPanel { Margin = new Thickness(12) };
        _board = new BoardPanel { Columns = UiSettings.Current.WidgetsBoardColumns, AllowDrop = true, Background = Brushes.Transparent };

        // ---- Time and date ----
        var todayPanel = new StackPanel { Margin = new Thickness(4, 2, 4, 4) };
        _greeting.SetResourceReference(StyleProperty, "Subtle");
        _hebrewDate.SetResourceReference(StyleProperty, "Subtle");
        todayPanel.Children.Add(_greeting);
        todayPanel.Children.Add(_time);
        todayPanel.Children.Add(_date);
        todayPanel.Children.Add(_hebrewDate);
        todayPanel.Children.Add(_weather);
        AddPart("Today", todayPanel);
        AddPart("Weather", WidgetContent(WidgetKind.Weather), center: true);
        AddPart("Currency", WidgetContent(WidgetKind.Currency, WidgetSize.Medium));

        // ---- Small ones, each its own square: two of them share a row (or more on a wider board) ----
        AddPart("Clock", WidgetContent(WidgetKind.Clock), center: true);
        AddPart("Timer", WidgetContent(WidgetKind.Timer), center: true);
        AddPart("Media", WidgetContent(WidgetKind.Media), center: true);
        AddPart("Battery", WidgetContent(WidgetKind.Battery), center: true);

        // ---- Reminders, and the times of the day ----
        AddPart("Reminders", WidgetContent(WidgetKind.Reminders));
        AddPart("Zmanim", WidgetContent(WidgetKind.Zmanim, WidgetSize.Large));

        // ---- News headlines (when the user turned on weather and headlines) ----
        var headlines = new DockPanel { LastChildFill = true };
        var headlinesTitle = WidgetViews.WithRefresh(Heading(Strings.WidgetsHeadlines, ""), WidgetViews.RefreshOnline, Strings.WidgetRefresh);
        DockPanel.SetDock(headlinesTitle, Dock.Top);
        headlines.Children.Add(headlinesTitle);
        DockPanel.SetDock(_headlinesUpdated, Dock.Top);
        headlines.Children.Add(_headlinesUpdated);
        // A list of its own that scrolls, so many headlines don't push the rest of the board away.
        var headlinesScroll = new ScrollViewer
        {
            Content = _headlines, MaxHeight = 420,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Wheel.ScrollGently(headlinesScroll);
        WidgetFit.SetGrow(headlinesScroll, true);
        headlines.Children.Add(headlinesScroll);
        AddPart("Headlines", headlines);
        AddPart("Mail", WidgetContent(WidgetKind.Mail, WidgetSize.Medium));

        // ---- The computer ----
        var machine = new StackPanel();
        machine.Children.Add(Heading(Strings.WidgetsComputer, ""));
        _cpu = Meter(machine, Strings.WidgetsProcessor);
        _memory = Meter(machine, Strings.WidgetsMemory);
        _disk = Meter(machine, Strings.WidgetsDisk);
        var batteryHost = new StackPanel();
        _battery = Meter(batteryHost, Strings.WidgetsBattery);
        _batteryRow = batteryHost;
        machine.Children.Add(batteryHost);
        AddPart("Computer", machine);

        // ---- Newest notifications ----
        var news = new StackPanel();
        news.Children.Add(Heading(Strings.WidgetsNotifications, ""));
        news.Children.Add(_notifications);
        AddPart("Notifications", news);

        // ---- A note of the user's own ----
        var note = new DockPanel { LastChildFill = true };
        var noteTitle = Heading(Strings.WidgetsNotes, "");
        DockPanel.SetDock(noteTitle, Dock.Top);
        note.Children.Add(noteTitle);
        _notes = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 40,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.Transparent,
            Foreground = TextBrush,
            CaretBrush = TextBrush,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2),
            FontSize = 13,
            Text = ReadNotes(),
        };
        var hint = new TextBlock { Text = Strings.WidgetsNotesHint, IsHitTestVisible = false, Margin = new Thickness(4, 2, 0, 0) };
        hint.SetResourceReference(StyleProperty, "Subtle");
        _notes.TextChanged += (_, _) =>
        {
            hint.Visibility = _notes.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _saveNotes!.Stop();
            _saveNotes.Start();
        };
        hint.Visibility = _notes.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var noteBox = new Grid { MinHeight = 84, MaxHeight = 180 };
        noteBox.Children.Add(_notes);
        noteBox.Children.Add(hint);
        WidgetFit.SetGrow(noteBox, true);
        note.Children.Add(noteBox);
        AddPart("Notes", note);
        AddPart("Pictures", WidgetContent(WidgetKind.Pictures));
        AddPart("Web", WidgetContent(WidgetKind.Web, WidgetSize.Large));

        var boardHost = new Grid();
        boardHost.Children.Add(_board);
        boardHost.Children.Add(_ghostLayer);
        page.Children.Add(boardHost);

        // Editing: an eye on every part hides it or brings it back (kept in settings); parts move and resize.
        var editRow = new DockPanel { Margin = new Thickness(2, 8, 2, 0) };
        _editButton = new Button { Content = Strings.WidgetsEdit, Padding = new Thickness(12, 4, 12, 4) };
        _editButton.SetResourceReference(StyleProperty, "FlatButton");
        _editButton.Click += (_, _) => SetEditing(!_editing);
        DockPanel.SetDock(_editButton, Dock.Right);
        editRow.Children.Add(_editButton);
        // Back to the board's own order: every part flows again, nothing stays where it was dragged.
        _tidyButton = new Button { Content = Strings.WidgetsTidy, Padding = new Thickness(12, 4, 12, 4), ToolTip = Strings.WidgetsTidyHint, Visibility = Visibility.Collapsed };
        _tidyButton.SetResourceReference(StyleProperty, "FlatButton");
        _tidyButton.Click += (_, _) => Tidy();
        DockPanel.SetDock(_tidyButton, Dock.Right);
        editRow.Children.Add(_tidyButton);
        _editHint.SetResourceReference(StyleProperty, "Subtle");
        editRow.Children.Add(_editHint);
        page.Children.Add(editRow);
        _page = page;
        ArrangeParts();
        // A part dragged inside the board goes to the place it is let go (out of the board: to the desktop).
        _board.DragOver += OnPartDragOver;
        _board.Drop += OnPartDrop;
        _board.DragLeave += (_, _) => ShowGhost(null);

        // Everything scrolls when the board is taller than the screen.
        _scroll = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Wheel.ScrollGently(_scroll);
        // The board's free edge (away from the screen's edge) widens or narrows it by whole columns.
        var frame = new Grid();
        frame.Children.Add(_scroll);
        frame.Children.Add(_edgeLeft = Edge(left: true));
        frame.Children.Add(_edgeRight = Edge(left: false));
        Content = frame;
        Width = BoardWidth(_board.Columns);
        ApplyHidden();

        _saveNotes = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _saveNotes.Tick += (_, _) => { _saveNotes.Stop(); SaveNotes(); };
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => UpdateAll();
        NotificationCenter.Changed += UpdateNotifications;
        OnlineFeeds.Changed += UpdateOnline;
        UiSettings.Changed += OnSettingsChanged;
        Closed += (_, _) =>
        {
            UiSettings.Changed -= OnSettingsChanged;
            NotificationCenter.Changed -= UpdateNotifications;
            OnlineFeeds.Changed -= UpdateOnline;
        };
        UpdateOnline();
    }

    private readonly ScrollViewer _scroll;
    private readonly Button _editButton;
    private Button _tidyButton = null!;
    private readonly Canvas _ghostLayer = new() { IsHitTestVisible = false };
    private System.Windows.Shapes.Rectangle? _ghost;
    private (string Key, int Column, int Row)? _grab;
    private readonly TextBlock _editHint = new() { Text = Strings.WidgetsEditHint, TextWrapping = TextWrapping.Wrap, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly List<BoardPart> _parts = [];
    private readonly BoardPanel _board;
    private readonly Border _edgeLeft, _edgeRight;
    private StackPanel _page = null!;
    private const string RowFormat = "NewDeskBoardRow";
    private bool _editing;

    /// <summary>A part of the board: its card, and what it shows while editing (eye, moving bar, drop mark, resize grip).</summary>
    private sealed record BoardPart(string Key, Grid Holder, Border Card, Button Eye, FrameworkElement Bar, FrameworkElement Grip, TextBlock Badge);

    /// <summary>The board's width for a number of columns: four columns is the width it always had.</summary>
    private static double BoardWidth(int columns) => 400 + (columns - BoardLayout.DefaultColumns) * (BoardLayout.ColumnWidth + BoardLayout.Gap);

    /// <summary>How many columns a part takes until the user resizes it: the small squares half the board, the rest all of it.</summary>
    private static int DefaultSpan(string key) => key is "Clock" or "Timer" or "Media" or "Battery" or "Weather" or "Currency" ? 2 : BoardLayout.DefaultColumns;

    private static TextBlock IconText(string glyph, double size = 12) =>
        new() { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Adds a part to the board: <paramref name="content"/> on a card, sized as the user left it.</summary>
    private Border AddPart(string key, FrameworkElement content, bool center = false)
    {
        var card = Card();
        card.Child = new WidgetFit { Child = content, Center = center, NoScale = key == "Web" };

        var eye = new Button
        {
            Content = IconText("", 14),
            Padding = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 6, 0), Visibility = Visibility.Collapsed,
        };
        eye.SetResourceReference(StyleProperty, "FlatButton");
        eye.Click += (_, _) =>
        {
            var hidden = UiSettings.Current.WidgetsHidden;
            if (!hidden.Remove(key)) hidden.Add(key);
            UiSettings.Save();
            ApplyHidden();
        };

        // While editing: a bar at the card's start corner to move the part (drag the handle, or the arrows).
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        var barBack = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(2), Background = ChipBrush, Child = bar,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(6, 6, 0, 0), Visibility = Visibility.Collapsed,
        };
        var grip = IconText("", 14);
        grip.Margin = new Thickness(6, 0, 6, 0);
        grip.Cursor = Cursors.SizeAll;
        grip.ToolTip = Strings.WidgetsDragRow;
        grip.Background = Brushes.Transparent;
        grip.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            var holder = _parts.First(p => p.Key == key).Holder;
            BeginMove(key, e.GetPosition(holder));
            DragDrop.DoDragDrop(grip, new DataObject(RowFormat, key), DragDropEffects.Move);
            EndMove();
        };
        bar.Children.Add(grip);
        Button Small(string glyph, string tip, Action click)
        {
            var button = new Button { Content = IconText(glyph), Padding = new Thickness(7, 4, 7, 4), ToolTip = tip };
            button.SetResourceReference(StyleProperty, "FlatButton");
            button.Click += (_, _) => click();
            return button;
        }
        bar.Children.Add(Small("", Strings.WidgetsMoveUp, () => MovePart(key, -1)));
        bar.Children.Add(Small("", Strings.WidgetsMoveDown, () => MovePart(key, +1)));

        // The corner grip (bottom, reading-end side): drag to a size of whole columns and rows.
        var resize = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 14,3 L 3,14 M 14,8 L 8,14 M 14,13 L 13,14"),
            Stroke = SubtleBrush, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Width = 18, Height = 18, Margin = new Thickness(0, 0, 3, 3), Fill = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Cursor = IsRightToLeft ? Cursors.SizeNESW : Cursors.SizeNWSE, Opacity = 0, ToolTip = Strings.WidgetBoardResizeHint,
        };
        var badge = new TextBlock
        {
            FontSize = 12, Padding = new Thickness(8, 3, 8, 3), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x20, 0x20, 0x20)), Foreground = Brushes.White, Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };

        var holder = new Grid();
        holder.Children.Add(card);
        holder.Children.Add(eye);
        holder.Children.Add(barBack);
        holder.Children.Add(resize);
        holder.Children.Add(badge);
        holder.MouseEnter += (_, _) => resize.Opacity = 0.9;
        holder.MouseLeave += (_, _) => { if (!resize.IsMouseCaptured) resize.Opacity = _editing ? 0.9 : 0; };
        var part = new BoardPart(key, holder, card, eye, barBack, resize, badge);
        _parts.Add(part);
        HookResize(part);
        if (KindOf(key) is { } kind) LetOut(card, kind, key);
        _board.Children.Add(holder);
        ApplySize(part);
        return card;
    }

    /// <summary>The part's span and height, from what the user dragged it to (or its default).</summary>
    private void ApplySize(BoardPart part)
    {
        var size = UiSettings.Current.WidgetsBoardSizes.GetValueOrDefault(part.Key);
        BoardPanel.SetSpan(part.Holder, size is { Span: > 0 } ? size.Span : DefaultSpan(part.Key));
        // Older versions kept an exact height: it becomes the nearest number of rows.
        var rows = size?.Rows ?? (size?.Height is { } height ? BoardLayout.RowsNear(height) : 0);
        BoardPanel.SetRows(part.Holder, rows);
        // A height of its own tells the widget inside to fit it (a list grows, a clock shrinks).
        part.Holder.Height = rows > 0 ? BoardLayout.HeightOf(rows) : double.NaN;
        part.Card.Height = double.NaN;
        BoardPanel.SetPin(part.Holder, size is { Column: { } column, Row: { } row } ? new BoardSpot(column, row) : null);
    }

    /// <summary>Dragging the grip: the width goes by whole columns, the height to the point (double-click: back to normal).</summary>
    private void HookResize(BoardPart part)
    {
        var grip = part.Grip;
        var sizing = false;
        grip.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (e.ClickCount == 2)
            {
                UiSettings.Current.WidgetsBoardSizes.Remove(part.Key);
                UiSettings.Save();
                ApplySize(part);
                return;
            }
            sizing = grip.CaptureMouse();
        };
        grip.MouseMove += (_, e) =>
        {
            if (!sizing || !grip.IsMouseCaptured) return;
            // Measured on the part itself: in Hebrew its coordinates run from its right edge, so this is
            // the width from the side that stays to the mouse, in either direction of reading.
            var p = e.GetPosition(part.Holder);
            var columns = _board.Columns;
            var unit = BoardLayout.UnitIn(_board.ActualWidth, columns);
            var span = BoardLayout.SpanOf(p.X, unit, columns);
            var rows = BoardLayout.RowsNear(Math.Max(BoardLayout.RowHeight, p.Y));
            var size = SizeOf(part.Key);
            part.Badge.Text = string.Format(CultureInfo.CurrentCulture, Strings.WidgetBoardRowsBadge, span, rows, columns);
            part.Badge.Visibility = Visibility.Visible;
            if (size.Span == span && size.Rows == rows) return;
            size.Span = span;
            size.Rows = rows;
            size.Height = null;
            ApplySize(part);
            part.Badge.Visibility = Visibility.Visible;
        };
        grip.MouseLeftButtonUp += (_, _) =>
        {
            if (!sizing) return;
            sizing = false;
            grip.ReleaseMouseCapture();
            part.Badge.Visibility = Visibility.Collapsed;
            UiSettings.Save();
        };
    }

    /// <summary>The part's saved size and place (made when missing).</summary>
    private static BoardPartSize SizeOf(string key)
    {
        var sizes = UiSettings.Current.WidgetsBoardSizes;
        if (!sizes.TryGetValue(key, out var size)) sizes[key] = size = new BoardPartSize();
        return size;
    }

    /// <summary>Every part flows again in the board's order (none stays where it was dragged).</summary>
    private void Tidy()
    {
        foreach (var size in UiSettings.Current.WidgetsBoardSizes.Values) size.Column = size.Row = null;
        UiSettings.Save();
        foreach (var part in _parts) ApplySize(part);
    }

    /// <summary>A thin strip on one side of the board that widens or narrows it a column at a time.</summary>
    private Border Edge(bool left)
    {
        // In Hebrew the panel's left and right are mirrored: put the strip on the screen's side it names.
        var edge = new Border
        {
            Width = 7, Background = Brushes.Transparent, Cursor = Cursors.SizeWE, ToolTip = Strings.WidgetBoardWidenHint,
            HorizontalAlignment = left != IsRightToLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        double startX = 0, startWidth = 0;
        var dragging = false;
        edge.MouseLeftButtonDown += (_, e) =>
        {
            startX = edge.PointToScreen(e.GetPosition(edge)).X;
            startWidth = ActualWidth;
            dragging = edge.CaptureMouse();
            e.Handled = true;
        };
        edge.MouseMove += (_, e) =>
        {
            if (!dragging || !edge.IsMouseCaptured) return;
            var scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            var moved = (edge.PointToScreen(e.GetPosition(edge)).X - startX) / scale;
            // Pulling the left edge to the left widens; a board centred on its button grows on both sides.
            var grow = (left ? -moved : moved) * (FreeSide == 0 ? 2 : 1);
            var wanted = startWidth + grow;
            var room = Math.Max(BoardWidth(BoardLayout.MinColumns), SystemParameters.WorkArea.Width - 16);
            var columns = Math.Clamp(
                BoardLayout.DefaultColumns + (int)Math.Round((wanted - BoardWidth(BoardLayout.DefaultColumns)) / (BoardLayout.ColumnWidth + BoardLayout.Gap)),
                BoardLayout.MinColumns, BoardLayout.MaxColumns);
            while (columns > BoardLayout.MinColumns && BoardWidth(columns) > room) columns--;
            if (columns == _board.Columns) return;
            _board.Columns = columns;
            Width = BoardWidth(columns);
        };
        edge.MouseLeftButtonUp += (_, _) =>
        {
            if (!dragging) return;
            dragging = false;
            edge.ReleaseMouseCapture();
            UiSettings.Current.WidgetsBoardColumns = _board.Columns;
            UiSettings.Save();
        };
        return edge;
    }

    /// <summary>The parts in the order the user chose (new parts keep their place at the end).</summary>
    private void ArrangeParts()
    {
        var order = UiSettings.Current.WidgetsOrder;
        var sorted = _parts.OrderBy(p => order.IndexOf(p.Key) is var i and >= 0 ? i : order.Count + _parts.IndexOf(p)).ToList();
        _board.Children.Clear();
        foreach (var part in sorted) _board.Children.Add(part.Holder);
    }

    private List<string> CurrentOrder() =>
        _board.Children.OfType<Grid>().Select(c => _parts.First(p => p.Holder == c).Key).ToList();

    private static bool Shown(BoardPart part) => part.Holder.Visibility == Visibility.Visible;

    private void MovePart(string key, int by)
    {
        var order = CurrentOrder();
        var at = order.IndexOf(key);
        // Skip over parts that are not shown (headlines that are off), so a press always moves it visibly.
        var to = at + by;
        while (to >= 0 && to < order.Count && !Shown(_parts.First(p => p.Key == order[to]))) to += by;
        if (at < 0 || to < 0 || to >= order.Count) return;
        // A part the arrows move goes back into the board's order.
        if (UiSettings.Current.WidgetsBoardSizes.TryGetValue(key, out var size)) size.Column = size.Row = null;
        if (_parts.FirstOrDefault(p => p.Key == key) is { } moved) ApplySize(moved);
        order.RemoveAt(at);
        order.Insert(to, key);
        SaveOrder(order);
    }

    private void SaveOrder(List<string> order)
    {
        UiSettings.Current.WidgetsOrder = order;
        UiSettings.Save();
        ArrangeParts();
    }

    /// <summary>A part starts moving: which of its cells the mouse holds, so it lands with that cell under the mouse.</summary>
    private void BeginMove(string key, Point inPart) =>
        _grab = (key, (int)Math.Floor(Math.Max(0, inPart.X) / _board.ColumnPitch), (int)Math.Floor(Math.Max(0, inPart.Y) / BoardLayout.RowPitch));

    private void EndMove()
    {
        _grab = null;
        ShowGhost(null);
    }

    /// <summary>Where the dragged part would land, and how big it would be there (null: not one of the board's parts).</summary>
    private (int Index, BoardSpot Spot, int Columns, int Rows, List<int> Unpinned)? DropPlace(DragEventArgs e)
    {
        if (e.Data.GetData(RowFormat) is not string key || _parts.FirstOrDefault(p => p.Key == key) is not { } part) return null;
        var index = _board.Children.IndexOf(part.Holder);
        if (index < 0 || index >= _board.Items.Count) return null;
        var cell = _board.CellAt(e.GetPosition(_board));
        var (grabColumn, grabRow) = _grab is { } g && g.Key == key ? (g.Column, g.Row) : (0, 0);
        var target = new BoardSpot(Math.Max(0, cell.Column - grabColumn), Math.Max(0, cell.Row - grabRow));
        var (spot, columns, rows, unpinned) = BoardLayout.Drop(_board.Items, _board.Spots, index, target, _board.Columns);
        return (index, spot, columns, rows, unpinned);
    }

    private void OnPartDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(RowFormat)) return;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        ShowGhost(DropPlace(e) is { } place ? _board.RectOf(place.Spot, place.Columns, place.Rows) : null);
    }

    private void OnPartDrop(object sender, DragEventArgs e)
    {
        var place = DropPlace(e);
        ShowGhost(null);
        if (place is not { } p) return;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        var holders = _board.Children.OfType<Grid>().ToList();
        BoardPart PartAt(int index) => _parts.First(x => x.Holder == holders[index]);
        var moved = PartAt(p.Index);
        var size = SizeOf(moved.Key);
        size.Column = p.Spot.Column;
        size.Row = p.Spot.Row;
        // Fitted to the free place it was let go in.
        if (p.Columns != _board.Items[p.Index].Columns) size.Span = p.Columns;
        if (p.Rows != _board.Items[p.Index].Rows)
        {
            size.Rows = p.Rows;
            size.Height = null;
        }
        foreach (var other in p.Unpinned)
        {
            var otherPart = PartAt(other);
            if (UiSettings.Current.WidgetsBoardSizes.TryGetValue(otherPart.Key, out var otherSize)) otherSize.Column = otherSize.Row = null;
            ApplySize(otherPart);
        }
        UiSettings.Save();
        ApplySize(moved);
    }

    /// <summary>The outline of the place a dragged part would land (null hides it).</summary>
    private void ShowGhost(Rect? rect)
    {
        if (rect is not { } r)
        {
            if (_ghost is not null) _ghost.Visibility = Visibility.Collapsed;
            return;
        }
        if (_ghost is null)
        {
            _ghost = new System.Windows.Shapes.Rectangle
            {
                RadiusX = 10, RadiusY = 10, StrokeThickness = 2, StrokeDashArray = [4, 3],
                Stroke = Theme.Current.Accent, Fill = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80)),
            };
            _ghostLayer.Children.Add(_ghost);
        }
        _ghost.Width = r.Width;
        _ghost.Height = r.Height;
        Canvas.SetLeft(_ghost, r.X);
        Canvas.SetTop(_ghost, r.Y);
        _ghost.Visibility = Visibility.Visible;
    }

    /// <summary>One of the widgets that the desktop can show too, in its small size.</summary>
    private static FrameworkElement WidgetContent(WidgetKind kind, WidgetSize size = WidgetSize.Small) =>
        WidgetViews.Create(BoardWidget(kind, size), UiSettings.Save);

    /// <summary>The board's own copy of a widget that keeps data (a website's address), saved in settings by its kind.</summary>
    internal static PlacedWidget BoardWidget(WidgetKind kind, WidgetSize size = WidgetSize.Small)
    {
        var items = UiSettings.Current.WidgetsBoardItems;
        var key = kind.ToString();
        if (!items.TryGetValue(key, out var widget) || widget.Kind != kind)
            items[key] = widget = new PlacedWidget { Kind = kind, Size = size };
        widget.Size = size;
        widget.Width = widget.Height = null;
        return widget;
    }

    private static WidgetKind? KindOf(string key) => key switch
    {
        "Today" => WidgetKind.Today,
        "Headlines" => WidgetKind.Headlines,
        "Computer" => WidgetKind.Computer,
        "Notifications" => WidgetKind.Notifications,
        "Notes" => WidgetKind.Notes,
        "Clock" => WidgetKind.Clock,
        "Timer" => WidgetKind.Timer,
        "Reminders" => WidgetKind.Reminders,
        "Zmanim" => WidgetKind.Zmanim,
        "Media" => WidgetKind.Media,
        "Battery" => WidgetKind.Battery,
        "Weather" => WidgetKind.Weather,
        "Currency" => WidgetKind.Currency,
        "Mail" => WidgetKind.Mail,
        "Pictures" => WidgetKind.Pictures,
        "Web" => WidgetKind.Web,
        _ => null,
    };

    /// <summary>
    /// Dragging a part (by any spot that is not a button or a text box) moves it inside the board, to the
    /// place it is let go; let go on the desktop, the widget is added there. Its right-click menu has
    /// "Add to desktop" too, and the widget's own options.
    /// </summary>
    private void LetOut(Border card, WidgetKind kind, string key)
    {
        card.ToolTip = Strings.WidgetBoardDragHint;
        Point? press = null;
        card.PreviewMouseLeftButtonDown += (_, e) =>
        {
            press = null;
            for (var d = e.OriginalSource as DependencyObject; d is not null && d != card; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.Primitives.TextBoxBase or System.Windows.Controls.Primitives.ScrollBar) return;
            press = e.GetPosition(card);
        };
        card.PreviewMouseMove += (_, e) =>
        {
            if (press is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var moved = e.GetPosition(card) - start;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            press = null;
            var data = new DataObject(WidgetViews.DragFormat, kind.ToString());
            data.SetData(RowFormat, key);
            BeginMove(key, start);
            var result = DragDrop.DoDragDrop(card, data, DragDropEffects.Copy | DragDropEffects.Move);
            EndMove();
            if (result == DragDropEffects.Copy) HidePanel(fromDeactivate: false);
        };
        card.PreviewMouseLeftButtonUp += (_, _) => press = null;
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        var add = new MenuItem { Header = Strings.WidgetAddToDesktop };
        add.Click += (_, _) =>
        {
            var like = UiSettings.Current.WidgetsBoardItems.GetValueOrDefault(kind.ToString());
            if (Application.Current is App app && app.AddWidgetToDesktop(kind, like)) HidePanel(fromDeactivate: false);
        };
        menu.Items.Add(add);
        // The widget's own options (a website's address and zoom, the pictures' folder…), as on the desktop.
        menu.Opened += (_, _) =>
        {
            while (menu.Items.Count > 1) menu.Items.RemoveAt(1);
            if (!UiSettings.Current.WidgetsBoardItems.TryGetValue(kind.ToString(), out var widget)) return;
            var options = WidgetMenus.Options(widget, () =>
            {
                UiSettings.Save();
                if (card.Child is WidgetFit fit) fit.Child = WidgetViews.Create(widget, UiSettings.Save);
            }, (text, glyph, click) =>
            {
                var item = new MenuItem { Header = text };
                if (click is not null) item.Click += (_, _) => click();
                return item;
            });
            if (options.Count == 0) return;
            menu.Items.Add(new Separator());
            foreach (var option in options) menu.Items.Add(option);
        };
        card.ContextMenu = menu;
    }

    private void SetEditing(bool on)
    {
        _editing = on;
        _editButton.Content = on ? Strings.WidgetsEditDone : Strings.WidgetsEdit;
        _editHint.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _tidyButton.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ApplyHidden();
    }

    /// <summary>Hidden parts are gone, or (while editing) shown faded with their eye crossed out.</summary>
    private void ApplyHidden()
    {
        var hidden = UiSettings.Current.WidgetsHidden;
        foreach (var part in _parts)
        {
            var off = hidden.Contains(part.Key);
            // The headlines only when there are some (weather and headlines may be turned off).
            var empty = part.Key == "Headlines" && _headlines.Children.Count == 0;
            part.Holder.Visibility = empty || (off && !_editing) ? Visibility.Collapsed : Visibility.Visible;
            part.Card.Opacity = off ? 0.4 : 1;
            part.Eye.Visibility = _editing ? Visibility.Visible : Visibility.Collapsed;
            part.Eye.ToolTip = off ? Strings.WidgetsShow : Strings.WidgetsHide;
            ((TextBlock)part.Eye.Content).Text = off ? "\uED1A" : "\uE7B3";
            part.Bar.Visibility = _editing ? Visibility.Visible : Visibility.Collapsed;
            if (!part.Grip.IsMouseCaptured) part.Grip.Opacity = _editing ? 0.9 : 0;
        }
        // The board's free edge widens it (only that edge: the other one is against the screen's edge).
        var free = FreeSide;
        _edgeLeft.Visibility = free <= 0 ? Visibility.Visible : Visibility.Collapsed;
        _edgeRight.Visibility = free >= 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Once open, the board knows which of its edges is free to widen it.</summary>
    protected override void OnOpened() => ApplyHidden();

    protected override void OnOpening()
    {
        _load.Processor(); // the first reading starts the count
        UpdateAll();
        UpdateNotifications();
        _timer.Start();
    }

    /// <summary>As tall as the screen allows; the rest scrolls.</summary>
    protected override void FitHeight(double room)
    {
        // The board is all one scrolling list: it gets the whole room, less the sheet's own frame. (Measuring
        // the rest of the panel, as other panels do, sometimes came out as the whole board, which left
        // the list at its smallest, a strip just above the bar.)
        var frame = Content is Border sheet
            ? sheet.Padding.Top + sheet.Padding.Bottom + sheet.BorderThickness.Top + sheet.BorderThickness.Bottom
            : 0;
        _scroll.MaxHeight = Math.Max(160, room - frame - 2);
    }

    protected override void OnHidden()
    {
        if (_editing) SetEditing(false);
        _timer.Stop();
        if (_saveNotes.IsEnabled)
        {
            _saveNotes.Stop();
            SaveNotes();
        }
    }

    private void UpdateAll()
    {
        var now = DateTime.Now;
        var culture = CultureInfo.CurrentCulture;
        _greeting.Text = now.Hour switch
        {
            >= 5 and < 12 => Strings.WidgetsMorning,
            >= 12 and < 17 => Strings.WidgetsAfternoon,
            >= 17 and < 21 => Strings.WidgetsEvening,
            _ => Strings.WidgetsNight,
        };
        _time.Text = now.ToString("t", culture);
        _date.Text = now.ToString("D", culture);
        var hebrew = HebrewDate.Format(now);
        _hebrewDate.Text = hebrew ?? "";
        _hebrewDate.Visibility = hebrew is null ? Visibility.Collapsed : Visibility.Visible;

        var cpu = _load.Processor();
        Show(_cpu, cpu, $"{cpu}%");
        var (memory, used, total) = MachineLoad.Memory();
        Show(_memory, memory, total == 0 ? "" : $"{Gigabytes(used)} / {Gigabytes(total)}");
        if (MachineLoad.SystemDrive() is { } drive && drive.Total > 0)
        {
            var usedPercent = (int)Math.Round(100.0 * (drive.Total - drive.Free) / drive.Total);
            Show(_disk, usedPercent, string.Format(culture, Strings.WidgetsDiskFree, Gigabytes(drive.Free)));
        }
        _batteryRow.Visibility = _status.HasBattery ? Visibility.Visible : Visibility.Collapsed;
        if (_status.HasBattery) Show(_battery, _status.BatteryPercent, _status.BatteryText);
    }

    private void OnSettingsChanged() => Dispatcher.BeginInvoke(UpdateOnline);

    private void UpdateOnline()
    {
        var weather = OnlineFeeds.BoardWeather;
        _weather.Text = weather is null ? "" : $"{weather.Glyph}  {weather.Degrees} {weather.Sky} · {weather.Place}";
        _weather.FontFamily = new FontFamily("Segoe UI Symbol, Segoe UI");
        _weather.Visibility = weather is null ? Visibility.Collapsed : Visibility.Visible;
        _headlines.Children.Clear();
        // All of them, as the bar's button takes turns showing them all.
        foreach (var headline in OnlineFeeds.BoardHeadlines)
            _headlines.Children.Add(WidgetViews.HeadlineButton(headline, picture: true, () => HidePanel(fromDeactivate: false)));
        _headlinesUpdated.Text = WidgetViews.UpdatedText();
        _headlinesUpdated.Foreground = Theme.Current.SubtleText;
        ApplyHidden();
    }

    private static string Gigabytes(ulong bytes) => (bytes / 1024.0 / 1024 / 1024).ToString("0.#", CultureInfo.CurrentCulture) + " GB";

    private void UpdateNotifications()
    {
        _notifications.Children.Clear();
        var entries = NotificationCenter.Entries.Take(3).ToList();
        if (entries.Count == 0)
        {
            var none = new TextBlock { Text = Strings.WidgetsNoNotifications, Margin = new Thickness(4, 2, 4, 2) };
            none.SetResourceReference(StyleProperty, "Subtle");
            _notifications.Children.Add(none);
            return;
        }
        foreach (var entry in entries)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            if (entry.AppIcon is { } icon)
            {
                var image = new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
                DockPanel.SetDock(image, Dock.Left);
                row.Children.Add(image);
            }
            var time = new TextBlock { Text = entry.Time, FontSize = 11, Margin = new Thickness(8, 0, 0, 0), Foreground = SubtleBrush };
            DockPanel.SetDock(time, Dock.Right);
            row.Children.Add(time);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = entry.App, FontSize = 11, Foreground = SubtleBrush, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(entry.Title) ? entry.Text : entry.Title,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            row.Children.Add(text);
            var button = new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6, 4, 6, 4) };
            button.SetResourceReference(StyleProperty, "FlatButton");
            button.Click += (_, _) =>
            {
                HidePanel(fromDeactivate: false);
                entry.Activate();
            };
            _notifications.Children.Add(button);
        }
    }

    // ---- Building blocks ----

    private Border Card()
    {
        var card = new Border { Padding = new Thickness(14, 12, 14, 12) };
        card.SetResourceReference(StyleProperty, "Card");
        return card;
    }

    private UIElement Heading(string text, string glyph)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var icon = new TextBlock { Text = glyph, FontSize = 14, Margin = new Thickness(0, 0, 8, 0), Foreground = AccentBrush };
        icon.SetResourceReference(StyleProperty, "Glyph");
        row.Children.Add(icon);
        var title = new TextBlock { Text = text };
        title.SetResourceReference(StyleProperty, "Title");
        row.Children.Add(title);
        return row;
    }

    /// <summary>A labelled bar: the name, the value at the other end, a thin bar filled to the percent.</summary>
    private (TextBlock Value, Border Fill) Meter(Panel host, string name)
    {
        var top = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var value = new TextBlock { FontSize = 12, Foreground = SubtleBrush };
        DockPanel.SetDock(value, Dock.Right);
        top.Children.Add(value);
        top.Children.Add(new TextBlock { Text = name, FontSize = 13 });
        host.Children.Add(top);
        var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = HoverBrush, Margin = new Thickness(0, 0, 0, 6) };
        var fill = new Border { CornerRadius = new CornerRadius(3), Background = AccentBrush, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        track.Child = fill;
        track.SizeChanged += (_, _) => fill.Width = track.ActualWidth * ((fill.Tag as double?) ?? 0);
        host.Children.Add(track);
        return (value, fill);
    }

    private static void Show((TextBlock Value, Border Fill) meter, int percent, string text)
    {
        meter.Value.Text = text;
        var share = Math.Clamp(percent, 0, 100) / 100.0;
        meter.Fill.Tag = share;
        if (meter.Fill.Parent is Border track && track.ActualWidth > 0) meter.Fill.Width = track.ActualWidth * share;
    }

    private static string ReadNotes()
    {
        try { return File.Exists(NotesFile) ? File.ReadAllText(NotesFile) : ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Widgets: could not read the note: {ex.Message}");
            return "";
        }
    }

    private void SaveNotes()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(NotesFile)!);
            File.WriteAllText(NotesFile, _notes.Text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Widgets: could not save the note: {ex.Message}");
        }
    }
}
