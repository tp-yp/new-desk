using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// The clipboard history window (Win+V): everything copied, newest first, with a search box, and a separate
/// tab for pinned items whose order is changed by dragging. A click (or Enter) pastes into the window that was
/// in front; the item's buttons pin and delete; right-click has more (paste without formatting, save a picture...).
/// </summary>
internal sealed class ClipboardPanel : Window
{
    private const string DragFormat = "NewDeskClip";
    private readonly ClipboardService _service;
    private readonly ShellTheme _theme = Theme.Current;
    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll;
    private readonly TextBox _search;
    private readonly TextBlock _empty;
    private readonly ToggleButton _allTab, _pinnedTab;
    private readonly List<(ClipItem Item, Border Card)> _cards = [];
    private readonly Dictionary<string, ImageSource?> _thumbnails = [];
    private bool _pinnedOnly;
    private int _selected = -1;
    private nint _target;
    private bool _closingForPaste;

    public ClipboardPanel(ClipboardService service)
    {
        _service = service;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Width = 380;
        Height = 520;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FlowDirection = FlowDirection.RightToLeft;
        Foreground = _theme.Text;
        Title = Strings.ClipTitle;

        _allTab = Tab(Strings.ClipAll, true);
        _pinnedTab = Tab(Strings.ClipPinned, false);
        _allTab.Click += (_, _) => ShowTab(pinned: false);
        _pinnedTab.Click += (_, _) => ShowTab(pinned: true);

        var more = new Button
        {
            Content = new TextBlock { Text = "", FontFamily = Icons, FontSize = 14 },
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = _theme.Text,
            Padding = new Thickness(8, 4, 8, 4), Cursor = Cursors.Hand, ToolTip = Strings.ClipMore, Focusable = false,
        };
        more.Click += (_, _) => ShowMoreMenu(more);
        DockPanel.SetDock(more, Dock.Right);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        tabs.Children.Add(_allTab);
        tabs.Children.Add(_pinnedTab);
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        header.Children.Add(more);
        header.Children.Add(tabs);

        _search = new TextBox
        {
            Padding = new Thickness(8, 6, 8, 6), BorderThickness = new Thickness(1), BorderBrush = _theme.MenuBorder,
            Background = _theme.Card, Foreground = _theme.Text, CaretBrush = _theme.Text, Margin = new Thickness(0, 0, 0, 8),
        };
        var hint = new TextBlock
        {
            Text = Strings.ClipSearch, Foreground = _theme.SubtleText, IsHitTestVisible = false, Margin = new Thickness(11, 7, 11, 0),
        };
        _search.TextChanged += (_, _) =>
        {
            hint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Fill();
        };
        var searchBox = new Grid { Children = { _search, hint } };

        _empty = new TextBlock
        {
            Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            Margin = new Thickness(20, 40, 20, 0), Visibility = Visibility.Collapsed,
        };
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new Grid { Children = { _list, _empty } } };
        Wheel.ScrollGently(_scroll);

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(searchBox, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(searchBox);
        root.Children.Add(_scroll);
        Content = new Border
        {
            Background = _theme.SolidMenu, BorderBrush = _theme.MenuBorder, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(_theme.IsMaterial ? 24 : 10), Padding = new Thickness(12),
            Margin = new Thickness(10), Child = root,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.3 },
        };

        PreviewKeyDown += OnKey;
        Deactivated += (_, _) => { if (!_closingForPaste) Hide(); };
        _service.Changed += OnHistoryChanged;
    }

    private void OnHistoryChanged()
    {
        if (IsVisible) Fill();
    }

    protected override void OnClosed(EventArgs e)
    {
        _service.Changed -= OnHistoryChanged;
        base.OnClosed(e);
    }

    private static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private ToggleButton Tab(string text, bool on) => new()
    {
        Content = text, IsChecked = on, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 6, 0),
        Focusable = false, Cursor = Cursors.Hand,
    };

    /// <summary>Opens beside the typing caret of the window in front (or by the mouse), ready to type a search.</summary>
    public void Toggle()
    {
        if (IsVisible)
        {
            Hide();
            return;
        }
        _target = Flyouts.Foreground();
        _search.Text = "";
        ShowTab(pinned: false);
        Show();
        UpdateLayout();
        Place();
        Popups.AllowAnyForeground();
        Popups.BringToFront(new WindowInteropHelper(this).Handle);
        Activate();
        _search.Focus();
    }

    /// <summary>For the screenshots: shown at the top left, on one tab, without taking the keyboard.</summary>
    internal void ShowForScreenshot(bool pinned)
    {
        ShowActivated = false;
        Left = 0;
        Top = 0;
        ShowTab(pinned);
        Show();
    }

    private void Place()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var width = (int)Math.Ceiling(ActualWidth * scale);
        var height = (int)Math.Ceiling(ActualHeight * scale);
        int x, y;
        if (_target != 0 && PasteKeys.CaretOf(_target) is { } caret)
        {
            x = caret.Left - 20;
            y = caret.Bottom + 4;
        }
        else
        {
            var (cx, cy) = PasteKeys.CursorPosition();
            x = cx - width / 2;
            y = cy - height / 2;
        }
        var work = Popups.WorkAreaOf(_target != 0 ? _target : handle);
        // On the caret's screen and inside its work area; above the caret when there is no room below.
        if (y + height > work.Bottom && _target != 0 && PasteKeys.CaretOf(_target) is { } c) y = c.Top - height - 4;
        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - width));
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - height));
        Popups.Place(handle, x, y, width, height);
    }

    private void ShowTab(bool pinned)
    {
        _pinnedOnly = pinned;
        _allTab.IsChecked = !pinned;
        _pinnedTab.IsChecked = pinned;
        Fill();
    }

    private void Fill()
    {
        _list.Children.Clear();
        _cards.Clear();
        IEnumerable<ClipItem> items = _pinnedOnly ? _service.History.Pinned : _service.History.Items;
        items = ClipHistory.Search(items, _search.Text);
        foreach (var item in items) AddCard(item);
        _empty.Text = _search.Text.Length > 0 ? Strings.ClipNothingFound
            : _pinnedOnly ? Strings.ClipNoPinned
            : UiSettings.Current.ClipboardHistory ? Strings.ClipEmpty : Strings.ClipOff;
        _empty.Visibility = _cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Select(_cards.Count > 0 ? 0 : -1);
    }

    private void AddCard(ClipItem item)
    {
        var index = _cards.Count;
        UIElement body;
        switch (item.Kind)
        {
            case ClipKind.Image:
                if (!_thumbnails.TryGetValue(item.Id, out var thumbnail))
                    _thumbnails[item.Id] = thumbnail = ClipboardService.ImageOf(item, decodeWidth: 640);
                body = thumbnail is null
                    ? new TextBlock { Text = Strings.ClipImageMissing, Foreground = _theme.SubtleText }
                    : new Image { Source = thumbnail, MaxHeight = 140, HorizontalAlignment = HorizontalAlignment.Left, Stretch = Stretch.Uniform };
                break;
            case ClipKind.Files:
                var files = item.Files;
                body = new TextBlock
                {
                    Text = "  " + string.Join("\n", files.Take(4).Select(System.IO.Path.GetFileName)) + (files.Count > 4 ? $"\n+{files.Count - 4}" : ""),
                    FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Segoe Fluent Icons"), TextWrapping = TextWrapping.Wrap,
                };
                break;
            default:
                var text = item.Text ?? "";
                body = new TextBlock
                {
                    Text = text.Length > 600 ? text[..600] : text, TextWrapping = TextWrapping.Wrap, MaxHeight = 80,
                    TextTrimming = TextTrimming.CharacterEllipsis, FlowDirection = LooksHebrew(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                    TextAlignment = TextAlignment.Left,
                };
                break;
        }

        var when = new TextBlock { Text = TimeText(item.Copied) + (item.Source == "screenshot" ? " · " + Strings.ClipScreenshot : ""), FontSize = 11, Foreground = _theme.SubtleText, VerticalAlignment = VerticalAlignment.Center };
        var pin = SmallButton(item.Pinned ? "" : "", item.Pinned ? Strings.ClipUnpin : Strings.ClipPin, () => _service.SetPinned(item, !item.Pinned));
        if (item.Pinned) ((TextBlock)pin.Content).Foreground = _theme.Accent;
        var delete = SmallButton("", Strings.ClipDelete, () => _service.Remove(item));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        if (_pinnedOnly && string.IsNullOrEmpty(_search.Text))
            buttons.Children.Add(new TextBlock { Text = "", FontFamily = Icons, Foreground = _theme.SubtleText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), ToolTip = Strings.ClipDragHint });
        buttons.Children.Add(pin);
        buttons.Children.Add(delete);
        DockPanel.SetDock(buttons, Dock.Right);
        var footer = new DockPanel { Margin = new Thickness(0, 6, 0, 0), Children = { buttons, when } };

        var content = new StackPanel();
        content.Children.Add(body);
        content.Children.Add(footer);
        var card = new Border
        {
            Child = content, Background = _theme.Card, CornerRadius = new CornerRadius(_theme.IsMaterial ? 16 : 6),
            Padding = new Thickness(12, 10, 8, 6), Margin = new Thickness(0, 0, 0, 6), BorderThickness = new Thickness(0, 2, 0, 2),
            BorderBrush = Brushes.Transparent, Cursor = Cursors.Hand,
        };
        card.MouseEnter += (_, _) => Select(index);
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled || _dragging) return;
            e.Handled = true;
            Paste(item, plain: false);
        };
        card.MouseRightButtonUp += (_, e) => { e.Handled = true; ShowItemMenu(item, card); };
        if (_pinnedOnly && string.IsNullOrEmpty(_search.Text)) MakeDraggable(card, item);
        _cards.Add((item, card));
        _list.Children.Add(card);
    }

    private Button SmallButton(string glyph, string tip, Action click)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 13, Foreground = _theme.Text },
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(7, 4, 7, 4),
            Cursor = Cursors.Hand, ToolTip = tip, Focusable = false,
        };
        button.Click += (_, e) => { e.Handled = true; click(); };
        button.MouseLeftButtonUp += (_, e) => e.Handled = true;
        return button;
    }

    private static bool LooksHebrew(string text)
    {
        foreach (var c in text.AsSpan(0, Math.Min(text.Length, 200)))
        {
            if (c is >= '֐' and <= '׿') return true;
            if (char.IsLetter(c)) return false;
        }
        return false;
    }

    private static string TimeText(DateTimeOffset when)
    {
        var ago = DateTimeOffset.Now - when;
        if (ago < TimeSpan.FromMinutes(1)) return Strings.ClipNow;
        if (ago < TimeSpan.FromHours(1)) return string.Format(CultureInfo.CurrentCulture, Strings.ClipMinutesAgo, (int)ago.TotalMinutes);
        if (when.Date == DateTimeOffset.Now.Date) return when.ToString("HH:mm", CultureInfo.CurrentCulture);
        return when.ToString("dd/MM/yy HH:mm", CultureInfo.CurrentCulture);
    }

    private void Select(int index)
    {
        _selected = index;
        for (var i = 0; i < _cards.Count; i++)
            _cards[i].Card.Background = i == index ? _theme.Hover : _theme.Card;
        if (index >= 0 && index < _cards.Count) _cards[index].Card.BringIntoView();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var current = _selected >= 0 && _selected < _cards.Count ? _cards[_selected].Item : null;
        switch (e.Key)
        {
            case Key.Escape:
                Hide();
                break;
            case Key.Down:
                Select(Math.Min(_cards.Count - 1, _selected + 1));
                break;
            case Key.Up:
                Select(Math.Max(0, _selected - 1));
                break;
            case Key.Enter when current is not null:
                Paste(current, plain: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
                break;
            case Key.Delete when current is not null && _search.Text.Length == 0:
                _service.Remove(current);
                break;
            case Key.P when current is not null && Keyboard.Modifiers == ModifierKeys.Control:
                _service.SetPinned(current, !current.Pinned);
                break;
            case Key.Tab:
                ShowTab(!_pinnedOnly);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>Puts the item on the clipboard and pastes it into the window that was in front.</summary>
    private void Paste(ClipItem item, bool plain)
    {
        if (!_service.PutOnClipboard(item, plain)) return;
        _closingForPaste = true;
        Hide();
        _closingForPaste = false;
        var target = _target;
        if (target == 0) return;
        Popups.AllowAnyForeground();
        Popups.BringToFront(target);
        var later = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        later.Tick += (_, _) =>
        {
            later.Stop();
            if (Flyouts.Foreground() == target) PasteKeys.CtrlV();
        };
        later.Start();
    }

    private void ShowItemMenu(ClipItem item, FrameworkElement anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor };
        void Add(string header, Action action, bool enabled = true)
        {
            var entry = new MenuItem { Header = header, IsEnabled = enabled };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
        }
        Add(Strings.ClipPaste, () => Paste(item, plain: false));
        if (item.Kind == ClipKind.Text && (item.Html is not null || item.Rtf is not null))
            Add(Strings.ClipPastePlain, () => Paste(item, plain: true));
        Add(Strings.ClipCopyOnly, () => { if (_service.PutOnClipboard(item)) Hide(); });
        if (item.Kind == ClipKind.Image && ClipboardService.ImagePath(item) is { } path)
        {
            Add(Strings.ClipOpenImage, () => { Hide(); Launcher.Open(path); });
            Add(Strings.ClipSaveImage, () => SaveImageAs(path));
        }
        menu.Items.Add(new Separator());
        Add(item.Pinned ? Strings.ClipUnpin : Strings.ClipPin, () => _service.SetPinned(item, !item.Pinned));
        Add(Strings.ClipDelete, () => _service.Remove(item));
        menu.IsOpen = true;
    }

    private void SaveImageAs(string path)
    {
        _closingForPaste = true; // the dialog takes the front; keep the panel
        try
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                FileName = "clipboard-" + DateTime.Now.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture) + ".png",
                Filter = "PNG|*.png",
            };
            if (dialog.ShowDialog(this) == true) System.IO.File.Copy(path, dialog.FileName, overwrite: true);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Log.Write($"Clipboard: could not save a picture: {ex.Message}");
        }
        finally { _closingForPaste = false; }
    }

    private void ShowMoreMenu(FrameworkElement anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor };
        var clear = new MenuItem { Header = Strings.ClipClear };
        clear.Click += (_, _) => _service.ClearUnpinned();
        menu.Items.Add(clear);
        var settings = new MenuItem { Header = Strings.ClipSettings };
        settings.Click += (_, _) =>
        {
            Hide();
            SettingsWindow.OpenNextAt(Strings.SetClipboard);
            ((App)Application.Current).OpenSettings();
        };
        menu.Items.Add(settings);
        menu.IsOpen = true;
    }

    // ---- Changing the pinned items' order by dragging ----

    private Point _pressedAt;
    private bool _dragging;

    private void MakeDraggable(Border card, ClipItem item)
    {
        card.AllowDrop = true;
        card.PreviewMouseLeftButtonDown += (_, e) => _pressedAt = e.GetPosition(this);
        card.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragging) return;
            var moved = e.GetPosition(this) - _pressedAt;
            if (Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
            _dragging = true;
            card.Opacity = 0.5;
            try { DragDrop.DoDragDrop(card, new DataObject(DragFormat, item.Id), DragDropEffects.Move); }
            finally
            {
                card.Opacity = 1;
                // The click that ends a drag must not paste.
                Dispatcher.BeginInvoke(() => _dragging = false, System.Windows.Threading.DispatcherPriority.Input);
            }
        };
        card.DragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DragFormat)) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
            e.Effects = DragDropEffects.Move;
            var below = e.GetPosition(card).Y > card.ActualHeight / 2;
            foreach (var (_, other) in _cards) other.BorderBrush = Brushes.Transparent;
            card.BorderBrush = _theme.Accent;
            card.BorderThickness = below ? new Thickness(0, 0, 0, 2) : new Thickness(0, 2, 0, 0);
            e.Handled = true;
        };
        card.DragLeave += (_, _) => card.BorderBrush = Brushes.Transparent;
        card.Drop += (_, e) =>
        {
            foreach (var (_, other) in _cards) { other.BorderBrush = Brushes.Transparent; other.BorderThickness = new Thickness(0, 2, 0, 2); }
            if (e.Data.GetData(DragFormat) is not string id || id == item.Id) return;
            var order = _service.History.Pinned;
            var from = order.FindIndex(i => i.Id == id);
            var to = order.FindIndex(i => i.Id == item.Id);
            if (from < 0 || to < 0) return;
            if (e.GetPosition(card).Y > card.ActualHeight / 2) to++;
            if (from < to) to--;
            _service.MovePinned(order[from], to);
            e.Handled = true;
        };
    }
}
