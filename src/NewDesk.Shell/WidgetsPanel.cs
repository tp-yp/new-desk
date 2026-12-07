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
    private readonly Border _headlinesCard;
    private readonly TextBox _notes;

    public WidgetsPanel(SystemStatus status)
    {
        Kind = PanelKind.Widgets;
        Title = "NewDesk widgets";
        Width = 400;
        _status = status;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/NewDesk.Shell;component/PanelStyles.xaml") });

        var page = new StackPanel { Margin = new Thickness(12) };

        // ---- Time and date ----
        var today = Card();
        var todayPanel = new StackPanel { Margin = new Thickness(4, 2, 4, 4) };
        _greeting.SetResourceReference(StyleProperty, "Subtle");
        _hebrewDate.SetResourceReference(StyleProperty, "Subtle");
        todayPanel.Children.Add(_greeting);
        todayPanel.Children.Add(_time);
        todayPanel.Children.Add(_date);
        todayPanel.Children.Add(_hebrewDate);
        todayPanel.Children.Add(_weather);
        today.Child = todayPanel;
        AddRow(page, "Today", Part("Today", today));

        // ---- Small ones side by side: a clock and a timer ----
        var pair = new Grid();
        pair.ColumnDefinitions.Add(new ColumnDefinition());
        pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        pair.ColumnDefinitions.Add(new ColumnDefinition());
        var clock = Part("Clock", WidgetCard(WidgetKind.Clock));
        var timer = Part("Timer", WidgetCard(WidgetKind.Timer));
        Grid.SetColumn(timer, 2);
        pair.Children.Add(clock);
        pair.Children.Add(timer);
        AddRow(page, "ClockTimer", pair, swap: true);

        // ---- What plays now, and the battery ----
        var pair2 = new Grid();
        pair2.ColumnDefinitions.Add(new ColumnDefinition());
        pair2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        pair2.ColumnDefinitions.Add(new ColumnDefinition());
        var media = Part("Media", WidgetCard(WidgetKind.Media));
        var battery = Part("Battery", WidgetCard(WidgetKind.Battery));
        Grid.SetColumn(battery, 2);
        pair2.Children.Add(media);
        pair2.Children.Add(battery);
        AddRow(page, "MediaBattery", pair2, swap: true);

        // ---- Reminders, and the times of the day ----
        AddRow(page, "Reminders", Part("Reminders", WidgetCard(WidgetKind.Reminders)));
        AddRow(page, "Zmanim", Part("Zmanim", WidgetCard(WidgetKind.Zmanim, WidgetSize.Large)));

        // ---- News headlines (when the user turned on weather and headlines) ----
        var headlines = new StackPanel();
        headlines.Children.Add(Heading(Strings.WidgetsHeadlines, "\uE789"));
        headlines.Children.Add(_headlinesUpdated);
        // A list of its own that scrolls, so many headlines don't push the rest of the board away.
        var headlinesScroll = new ScrollViewer
        {
            Content = _headlines, MaxHeight = 420,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Wheel.ScrollGently(headlinesScroll);
        headlines.Children.Add(headlinesScroll);
        _headlinesCard = Card();
        _headlinesCard.Child = headlines;
        AddRow(page, "Headlines", Part("Headlines", _headlinesCard));

        // ---- The computer ----
        var machine = new StackPanel();
        machine.Children.Add(Heading(Strings.WidgetsComputer, ""));
        _cpu = Meter(machine, Strings.WidgetsProcessor);
        _memory = Meter(machine, Strings.WidgetsMemory);
        _disk = Meter(machine, Strings.WidgetsDisk);
        var batteryHost = new StackPanel();
        _battery = Meter(batteryHost, Strings.WidgetsBattery);
        _batteryRow = batteryHost;
        machine.Children.Add(batteryHost);
        var machineCard = Card();
        machineCard.Child = machine;
        AddRow(page, "Computer", Part("Computer", machineCard));

        // ---- Newest notifications ----
        var news = new StackPanel();
        news.Children.Add(Heading(Strings.WidgetsNotifications, "\uEA8F"));
        news.Children.Add(_notifications);
        var newsCard = Card();
        newsCard.Child = news;
        AddRow(page, "Notifications", Part("Notifications", newsCard));

        // ---- A note of the user's own ----
        var note = new StackPanel();
        note.Children.Add(Heading(Strings.WidgetsNotes, ""));
        _notes = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 84,
            MaxHeight = 180,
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
        var noteBox = new Grid();
        noteBox.Children.Add(_notes);
        noteBox.Children.Add(hint);
        note.Children.Add(noteBox);
        var noteCard = Card();
        noteCard.Child = note;
        AddRow(page, "Notes", Part("Notes", noteCard));

        // Editing: an eye on every part hides it or brings it back (kept in settings).
        var editRow = new DockPanel { Margin = new Thickness(2, 0, 2, 0) };
        _editButton = new Button { Content = Strings.WidgetsEdit, Padding = new Thickness(12, 4, 12, 4) };
        _editButton.SetResourceReference(StyleProperty, "FlatButton");
        _editButton.Click += (_, _) => SetEditing(!_editing);
        DockPanel.SetDock(_editButton, Dock.Right);
        editRow.Children.Add(_editButton);
        _editHint.SetResourceReference(StyleProperty, "Subtle");
        editRow.Children.Add(_editHint);
        page.Children.Add(editRow);
        _page = page;
        ArrangeRows();
        // While editing, a row can be dragged to another place too.
        page.AllowDrop = true;
        page.DragOver += OnRowDragOver;
        page.Drop += OnRowDrop;
        page.DragLeave += (_, _) => ShowDropMark(null);

        // Everything scrolls when the board is taller than the screen.
        _scroll = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Wheel.ScrollGently(_scroll);
        Content = _scroll;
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
    private readonly TextBlock _editHint = new() { Text = Strings.WidgetsEditHint, TextWrapping = TextWrapping.Wrap, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly List<(string Key, FrameworkElement Part, Border Card, Button Eye)> _parts = [];
    private readonly List<(string Key, FrameworkElement Row, FrameworkElement Bar)> _rows = [];
    private StackPanel _page = null!;
    private const string RowFormat = "NewDeskBoardRow";

    /// <summary>A row of the board (one widget, or two side by side), with its own bar for moving it while editing.</summary>
    private void AddRow(StackPanel page, string key, FrameworkElement content, bool swap = false)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 2, 4), Visibility = Visibility.Collapsed };
        var holder = new StackPanel();
        Button Small(string glyph, string tip, Action click)
        {
            var button = new Button
            {
                Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12 },
                Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 4, 0), ToolTip = tip,
            };
            button.SetResourceReference(StyleProperty, "FlatButton");
            button.Click += (_, _) => click();
            return button;
        }
        var grip = new TextBlock
        {
            Text = "\uE76F", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14,
            Margin = new Thickness(4, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.SizeAll, ToolTip = Strings.WidgetsDragRow,
            Background = Brushes.Transparent,
        };
        grip.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            DragDrop.DoDragDrop(grip, new DataObject(RowFormat, key), DragDropEffects.Move);
            ShowDropMark(null);
        };
        bar.Children.Add(grip);
        bar.Children.Add(Small("\uE70E", Strings.WidgetsMoveUp, () => MoveRow(key, -1)));
        bar.Children.Add(Small("\uE70D", Strings.WidgetsMoveDown, () => MoveRow(key, +1)));
        if (swap && content is Grid pair)
        {
            void Swap()
            {
                foreach (UIElement child in pair.Children) Grid.SetColumn(child, Grid.GetColumn(child) == 0 ? 2 : 0);
            }
            if (UiSettings.Current.WidgetsSwapped.Contains(key)) Swap();
            bar.Children.Add(Small("\uE8AB", Strings.WidgetsSwap, () =>
            {
                Swap();
                ApplyHidden();
                var swapped = UiSettings.Current.WidgetsSwapped;
                if (!swapped.Remove(key)) swapped.Add(key);
                UiSettings.Save();
            }));
        }
        holder.Children.Add(bar);
        holder.Children.Add(content);
        _rows.Add((key, holder, bar));
        page.Children.Add(holder);
    }

    /// <summary>The rows in the order the user chose (new rows keep their place at the end).</summary>
    private void ArrangeRows()
    {
        var order = UiSettings.Current.WidgetsOrder;
        var sorted = _rows.OrderBy(r => order.IndexOf(r.Key) is var i and >= 0 ? i : order.Count + _rows.IndexOf(r)).ToList();
        foreach (var (_, row, _) in _rows) _page.Children.Remove(row);
        for (var i = 0; i < sorted.Count; i++) _page.Children.Insert(i, sorted[i].Row);
    }

    private List<string> CurrentOrder() =>
        _page.Children.OfType<FrameworkElement>().Select(c => _rows.FirstOrDefault(r => r.Row == c).Key).Where(k => k is not null).ToList()!;

    /// <summary>Whether a row has something to show (the headlines row is empty when headlines are off).</summary>
    private static bool Shown(FrameworkElement row) => ((StackPanel)row).Children[1].Visibility == Visibility.Visible;

    private void MoveRow(string key, int by)
    {
        var order = CurrentOrder();
        var at = order.IndexOf(key);
        // Skip over rows that are not shown (headlines that are off), so a press always moves it visibly.
        var to = at + by;
        while (to >= 0 && to < order.Count && !Shown(_rows.First(r => r.Key == order[to]).Row)) to += by;
        if (at < 0 || to < 0 || to >= order.Count) return;
        order.RemoveAt(at);
        order.Insert(to, key);
        SaveOrder(order);
    }

    private void SaveOrder(List<string> order)
    {
        UiSettings.Current.WidgetsOrder = order;
        UiSettings.Save();
        ArrangeRows();
    }

    private readonly Border _dropMark = new() { Height = 3, CornerRadius = new CornerRadius(2), Margin = new Thickness(4, 0, 4, 4), IsHitTestVisible = false };

    /// <summary>Where a dragged row would land: before the row under the mouse (or at the end).</summary>
    private int DropIndex(DragEventArgs e)
    {
        var order = CurrentOrder();
        for (var i = 0; i < order.Count; i++)
        {
            var row = _rows.First(r => r.Key == order[i]).Row;
            if (!Shown(row)) continue;
            if (e.GetPosition(row).Y < row.ActualHeight / 2) return i;
        }
        return order.Count;
    }

    private void OnRowDragOver(object sender, DragEventArgs e)
    {
        if (!_editing || !e.Data.GetDataPresent(RowFormat)) return;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        ShowDropMark(DropIndex(e));
    }

    private void OnRowDrop(object sender, DragEventArgs e)
    {
        ShowDropMark(null);
        if (!_editing || e.Data.GetData(RowFormat) is not string key) return;
        e.Handled = true;
        var order = CurrentOrder();
        var to = DropIndex(e);
        var at = order.IndexOf(key);
        if (at < 0) return;
        order.RemoveAt(at);
        if (to > at) to--;
        order.Insert(Math.Clamp(to, 0, order.Count), key);
        SaveOrder(order);
    }

    /// <summary>A line between rows where the dragged one would go.</summary>
    private void ShowDropMark(int? index)
    {
        _page.Children.Remove(_dropMark);
        if (index is not { } i) return;
        _dropMark.Background = Theme.Current.Accent;
        var order = CurrentOrder();
        var at = i < order.Count ? _page.Children.IndexOf(_rows.First(r => r.Key == order[i]).Row) : _rows.Max(r => _page.Children.IndexOf(r.Row)) + 1;
        _page.Children.Insert(Math.Max(0, at), _dropMark);
    }
    private bool _editing;

    /// <summary>A part of the board, with the eye that hides it while editing.</summary>
    private FrameworkElement Part(string key, Border card)
    {
        var eye = new Button
        {
            Content = new TextBlock { Text = "\uE7B3", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14 },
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
        var holder = new Grid();
        holder.Children.Add(card);
        holder.Children.Add(eye);
        if (KindOf(key) is { } kind) LetOut(card, kind);
        _parts.Add((key, holder, card, eye));
        return holder;
    }

    /// <summary>One of the widgets that the desktop can show too, in its small size, on a card of the board.</summary>
    private Border WidgetCard(WidgetKind kind, WidgetSize size = WidgetSize.Small)
    {
        var card = Card();
        card.Child = WidgetViews.Create(new PlacedWidget { Kind = kind, Size = size }, () => { });
        return card;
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
        _ => null,
    };

    /// <summary>
    /// A part can go to the desktop: dragged there (by any spot that is not a button or a text box), or
    /// with "Add to desktop" on its right-click menu.
    /// </summary>
    private void LetOut(Border card, WidgetKind kind)
    {
        card.ToolTip = Strings.WidgetDragHint;
        Point? press = null;
        card.PreviewMouseLeftButtonDown += (_, e) =>
        {
            press = null;
            if (_editing) return;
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
            var result = DragDrop.DoDragDrop(card, new DataObject(WidgetViews.DragFormat, kind.ToString()), DragDropEffects.Copy);
            if (result == DragDropEffects.Copy) HidePanel(fromDeactivate: false);
        };
        card.PreviewMouseLeftButtonUp += (_, _) => press = null;
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        var add = new MenuItem { Header = Strings.WidgetAddToDesktop };
        add.Click += (_, _) =>
        {
            if (Application.Current is App app && app.AddWidgetToDesktop(kind)) HidePanel(fromDeactivate: false);
        };
        menu.Items.Add(add);
        card.ContextMenu = menu;
    }

    private void SetEditing(bool on)
    {
        _editing = on;
        _editButton.Content = on ? Strings.WidgetsEditDone : Strings.WidgetsEdit;
        _editHint.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ApplyHidden();
    }

    /// <summary>Hidden parts are gone, or (while editing) shown faded with their eye crossed out.</summary>
    private void ApplyHidden()
    {
        var hidden = UiSettings.Current.WidgetsHidden;
        foreach (var (key, part, card, eye) in _parts)
        {
            var off = hidden.Contains(key);
            // The headlines only when there are some (weather and headlines may be turned off).
            var empty = key == "Headlines" && _headlines.Children.Count == 0;
            part.Visibility = empty || (off && !_editing) ? Visibility.Collapsed : Visibility.Visible;
            card.Opacity = off ? 0.4 : 1;
            eye.Visibility = _editing ? Visibility.Visible : Visibility.Collapsed;
            eye.ToolTip = off ? Strings.WidgetsShow : Strings.WidgetsHide;
            ((TextBlock)eye.Content).Text = off ? "\uED1A" : "\uE7B3";
        }
        foreach (var (_, row, bar) in _rows) bar.Visibility = _editing && Shown(row) ? Visibility.Visible : Visibility.Collapsed;
        // Two side by side with one of them hidden: the other takes the whole width (no empty half).
        foreach (var pair in _parts.Select(p => p.Part.Parent).OfType<Grid>().Where(g => g.ColumnDefinitions.Count == 3).Distinct())
        {
            bool On(int column) => pair.Children.OfType<UIElement>().Any(c => Grid.GetColumn(c) == column && c.Visibility == Visibility.Visible);
            var (left, right) = (On(0), On(2));
            pair.ColumnDefinitions[0].Width = left ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            pair.ColumnDefinitions[1].Width = left && right ? new GridLength(8) : new GridLength(0);
            pair.ColumnDefinitions[2].Width = right ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        }
    }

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
        var card = new Border { Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(14, 12, 14, 12) };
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
