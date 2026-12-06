using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ManagedShell.WindowsTasks;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// NewDesk's Alt+Tab, used while NewDesk is the only shell (Windows 11's own one lives in Explorer).
/// Live previews of the open windows, most recently used first, in the middle of the screen. Alt+Tab
/// moves on, Alt+Shift+Tab or the arrows move back, letting go of Alt switches, Esc cancels, a click on a
/// preview switches to it. It also opens from a three-finger swipe up, and then stays until a click.
/// </summary>
internal sealed class WindowSwitcher : Window
{
    private const double ThumbWidth = 230, ThumbHeight = 150;
    private readonly Func<IReadOnlyList<ApplicationWindow>> _windows;
    private readonly WrapPanel _cards = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly List<(nint Thumbnail, Border Area)> _thumbnails = [];
    private readonly List<(ApplicationWindow Window, Border Card)> _items = [];
    private readonly List<CardLook> _looks = [];
    private nint _handle;
    private int _selected;
    private DateTime _openedAt;
    private int _reclaims;

    public WindowSwitcher(Func<IReadOnlyList<ApplicationWindow>> windows)
    {
        _windows = windows;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        FlowDirection = FlowDirection.RightToLeft;
        SourceInitialized += (_, _) => NoActivate.Apply(new WindowInteropHelper(this).Handle);
        Deactivated += (_, _) =>
        {
            if (!Sticky || !IsVisible) return;
            var front = Flyouts.Foreground();
            // Right after opening by a swipe, Windows (or the touchpad driver) can take the front for a
            // moment as the fingers lift: take it back instead of closing at once.
            if (DateTime.Now - _openedAt < TimeSpan.FromMilliseconds(1200) && _reclaims++ < 3)
            {
                Log.Write($"Window view: lost the front to {ShellActions.ClassOf(front)} right after opening; taking it back.");
                Dispatcher.BeginInvoke(() => { if (IsVisible && Sticky) Popups.BringToFront(_handle); }, DispatcherPriority.Input);
                return;
            }
            Cancel();
        };
        KeyDown += (_, e) =>
        {
            if (!Sticky) return;
            if (e.Key == Key.Escape) Cancel();
            else if (e.Key == Key.Enter) Switch(_selected);
            else if (e.Key is Key.Right or Key.Tab) Move(forward: true);
            else if (e.Key == Key.Left) Move(forward: false);
            else return;
            e.Handled = true;
        };
    }

    public bool IsOpen => IsVisible;

    /// <summary>NewDesk's virtual desktops, shown under the windows when opened with Win+Tab (or a swipe).</summary>
    public VirtualDesktops? Desktops { get; set; }

    /// <summary>Opened by a gesture: stays open until a preview is clicked or anything else happens.</summary>
    private bool Sticky { get; set; }

    /// <summary>Alt+Tab pressed: opens on the window used before the current one, or moves on.</summary>
    public void Move(bool forward, bool sticky = false)
    {
        if (!IsVisible)
        {
            Sticky = sticky;
            if (!Open()) return;
            Select(_items.Count > 1 ? (forward ? 1 : _items.Count - 1) : 0);
            return;
        }
        Select((_selected + (forward ? 1 : -1) + _items.Count) % _items.Count);
    }

    /// <summary>Alt let go: switches to the chosen window.</summary>
    public void Commit()
    {
        if (!IsVisible || Sticky) return;
        Switch(_selected);
    }

    public void Cancel()
    {
        Finish(null);
    }

    /// <summary>The open windows, most recently used first (the order on screen, front to back).</summary>
    private List<ApplicationWindow> Ordered()
    {
        var order = new Dictionary<nint, int>();
        foreach (var (h, i) in ShellActions.FrontToBack().Select((h, i) => (h, i))) order.TryAdd(h, i);
        return _windows().OrderBy(w => w.IsMinimized ? 1 : 0)
                         .ThenBy(w => order.TryGetValue(w.Handle, out var i) ? i : int.MaxValue)
                         .ToList();
    }

    /// <summary>A quick switch to the window used before the current one (a three-finger swipe sideways).</summary>
    public void SwitchToPrevious()
    {
        if (IsVisible) return;
        var windows = Ordered();
        if (windows.Count < 2) return;
        Popups.AllowAnyForeground();
        windows[1].BringToFront();
    }

    private bool Open()
    {
        var windows = Ordered();
        var withDesktops = Sticky && Desktops is not null;
        if (windows.Count == 0 && !withDesktops) return false;
        _handle = new WindowInteropHelper(this).EnsureHandle();
        ClearThumbnails();
        _cards.Children.Clear();
        _items.Clear();
        _looks.Clear();
        if (Content is Border oldPanel) oldPanel.Child = null;
        // The cards may still sit in last time's panel with the virtual desktops' row (Win+Tab): take them out.
        if (_cards.Parent is Panel holder) holder.Children.Remove(_cards);
        if (withDesktops)
        {
            var both = new StackPanel();
            both.Children.Add(_cards);
            both.Children.Add(Desktops!.BuildStrip(() => Finish(null)));
            Content = BuildPanel(both);
        }
        else Content = BuildPanel(_cards);

        // The screen of the window in front.
        var work = Popups.WorkAreaOf(Flyouts.Foreground() is var f and not 0 ? f : _handle);
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var perRow = Math.Max(1, Math.Min(windows.Count, (int)((work.Width / scale - 80) / (ThumbWidth + 32))));
        _cards.MaxWidth = perRow * (ThumbWidth + 32);
        foreach (var window in windows) _cards.Children.Add(Card(window, scale));

        _cards.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        ((FrameworkElement)Content).Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = ((FrameworkElement)Content).DesiredSize;
        var width = (int)Math.Ceiling(size.Width * scale);
        var height = (int)Math.Ceiling(Math.Min(size.Height, work.Height / scale - 40) * scale);
        Width = width / scale;
        Height = height / scale;
        Popups.Place(_handle, work.Left + (work.Width - width) / 2, work.Top + (work.Height - height) / 2, width, height);
        Show();
        Dispatcher.BeginInvoke(PlaceThumbnails, DispatcherPriority.Loaded);
        _openedAt = DateTime.Now;
        _reclaims = 0;
        if (Sticky) Popups.BringToFront(_handle);
        return true;
    }

    private Border Card(ApplicationWindow window, double scale)
    {
        var thumbnail = Thumbnails.Register(_handle, window.Handle);
        var (pw, ph) = Thumbnails.SourceSize(thumbnail);
        double w = ThumbWidth, h = ThumbHeight;
        if (thumbnail != 0 && pw >= 32 && ph >= 32)
        {
            var fit = Math.Min(ThumbWidth / (pw / scale), ThumbHeight / (ph / scale));
            w = Math.Max(60, pw / scale * fit);
            h = Math.Max(40, ph / scale * fit);
        }
        else if (thumbnail != 0)
        {
            Thumbnails.Unregister(thumbnail);
            thumbnail = 0;
        }
        var index = _items.Count;
        var look = BuildCard(window.Title, window.Icon, w, h, thumbnail != 0, () => { window.Close(); Finish(null); });
        if (thumbnail != 0) _thumbnails.Add((thumbnail, look.Area));
        var card = look.Card;
        card.MouseEnter += (_, _) => Select(index);
        card.MouseLeftButtonUp += (_, e) => { e.Handled = true; Switch(index); };
        card.MouseUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle) return;
            e.Handled = true;
            window.Close();
            Finish(null);
        };
        if (Sticky && Desktops is { } desktops)
            card.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                var menu = new ContextMenu { PlacementTarget = card };
                foreach (var item in desktops.MenuItemsFor(window.Handle))
                {
                    item.Click += (_, _) => Finish(null);
                    foreach (var sub in item.Items.OfType<MenuItem>()) sub.Click += (_, _) => Finish(null);
                    menu.Items.Add(item);
                }
                menu.IsOpen = true;
            };
        _items.Add((window, card));
        _looks.Add(look);
        return card;
    }

    /// <summary>One window's card, drawn the way the current look draws its own switcher.</summary>
    internal sealed record CardLook(Border Card, Border Area, TextBlock Title, UIElement? Close);

    /// <summary>
    /// Windows 11: the window's icon and name above its picture, a thick rounded frame round the chosen one.
    /// Android: a round icon over a rounded picture, the chosen one on a soft accent card.
    /// Mac: the picture with the program's big icon over its foot and the name below it, the chosen one on a grey card.
    /// </summary>
    internal static CardLook BuildCard(string title, ImageSource? icon, double w, double h, bool hasPreview, Action? close)
    {
        var theme = Theme.Current;
        var area = new Border
        {
            Width = w, Height = h, Background = theme.Hover,
            CornerRadius = new CornerRadius(theme.IsMaterial ? 16 : theme.IsMac ? 8 : 6),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            // The Mac look shows the program's icon over the picture's foot already.
            Child = hasPreview || theme.IsMac ? null : new Image { Source = icon, Width = 48, Height = 48 },
        };
        var name = new TextBlock
        {
            Text = title, Foreground = theme.Text, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var content = new StackPanel { Width = ThumbWidth };
        UIElement? closeButton = null;
        Border card;
        if (theme.IsMac)
        {
            var picture = new Grid { Height = ThumbHeight + 18 };
            area.VerticalAlignment = VerticalAlignment.Top;
            area.Margin = new Thickness(0, 0, 0, 18);
            picture.Children.Add(area);
            picture.Children.Add(new Image
            {
                Source = icon, Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center,
            });
            content.Children.Add(picture);
            name.TextAlignment = TextAlignment.Center;
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.Margin = new Thickness(4, 6, 4, 0);
            name.Foreground = theme.SubtleText;
            content.Children.Add(name);
            card = new Border { Padding = new Thickness(10), Margin = new Thickness(4), CornerRadius = new CornerRadius(14) };
        }
        else if (theme.IsMaterial)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Height = 32, Margin = new Thickness(0, 0, 0, 8) };
            header.Children.Add(new Border
            {
                Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = theme.Card, Margin = new Thickness(0, 0, 8, 0),
                Child = new Image { Source = icon, Width = 20, Height = 20 },
            });
            name.MaxWidth = ThumbWidth - 48;
            name.FontSize = 13;
            header.Children.Add(name);
            content.Children.Add(header);
            content.Children.Add(new Grid { Height = ThumbHeight, Children = { area } });
            card = new Border { Padding = new Thickness(10), Margin = new Thickness(4), CornerRadius = new CornerRadius(24) };
        }
        else
        {
            var header = new DockPanel { Height = 28, Margin = new Thickness(2, 0, 2, 6), LastChildFill = true };
            var image = new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) };
            DockPanel.SetDock(image, Dock.Left);
            header.Children.Add(image);
            if (close is not null)
            {
                var x = new Button
                {
                    Width = 26, Height = 26, Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                    Foreground = theme.Text, Cursor = Cursors.Hand, Visibility = Visibility.Hidden, Focusable = false,
                    ToolTip = Strings.SwitcherClose,
                    Content = new TextBlock { Text = "\uE8BB", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10 },
                };
                x.Click += (_, e) => { e.Handled = true; close(); };
                DockPanel.SetDock(x, Dock.Right);
                header.Children.Add(x);
                closeButton = x;
            }
            header.Children.Add(name);
            content.Children.Add(header);
            content.Children.Add(new Grid { Height = ThumbHeight, Children = { area } });
            card = new Border { Padding = new Thickness(7), Margin = new Thickness(3), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(3) };
        }
        card.Child = content;
        card.Cursor = Cursors.Hand;
        card.Background = Brushes.Transparent;
        card.BorderBrush = Brushes.Transparent;
        return new CardLook(card, area, name, closeButton);
    }

    /// <summary>The panel the cards sit on, in the current look.</summary>
    internal static Border BuildPanel(UIElement cards)
    {
        var theme = Theme.Current;
        var tint = theme.SolidMenu is SolidColorBrush solid ? solid.Color : Colors.Black;
        var background = new SolidColorBrush(Color.FromArgb(theme.IsMac ? (byte)0xE6 : (byte)0xF2, tint.R, tint.G, tint.B));
        background.Freeze();
        return new Border
        {
            Background = background,
            BorderBrush = theme.MenuBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(theme.IsMaterial ? 32 : theme.IsMac ? 20 : 10),
            Padding = new Thickness(theme.IsMac ? 14 : 12),
            Child = cards,
        };
    }

    /// <summary>Marks the chosen card the way the current look does.</summary>
    internal static void Mark(CardLook look, bool chosen)
    {
        var theme = Theme.Current;
        if (theme.IsMac)
        {
            look.Card.Background = chosen ? theme.Hover : Brushes.Transparent;
            look.Title.Foreground = chosen ? theme.Text : theme.SubtleText;
            look.Title.FontWeight = chosen ? FontWeights.SemiBold : FontWeights.Normal;
        }
        else if (theme.IsMaterial)
        {
            look.Card.Background = chosen ? theme.AccentSoft : Brushes.Transparent;
        }
        else
        {
            look.Card.BorderBrush = chosen ? (theme.IsLight ? new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A)) : Brushes.White) : Brushes.Transparent;
            look.Card.Background = chosen ? theme.Hover : Brushes.Transparent;
        }
        if (look.Close is not null) look.Close.Visibility = chosen ? Visibility.Visible : Visibility.Hidden;
    }

    private void Select(int index)
    {
        if (_items.Count == 0) return;
        _selected = Math.Clamp(index, 0, _items.Count - 1);
        for (var i = 0; i < _looks.Count; i++) Mark(_looks[i], i == _selected);
    }

    private void Switch(int index)
    {
        var target = index >= 0 && index < _items.Count ? _items[index].Window : null;
        Finish(target);
    }

    private void Finish(ApplicationWindow? target)
    {
        Sticky = false;
        ClearThumbnails();
        _items.Clear();
        _looks.Clear();
        _cards.Children.Clear();
        if (IsVisible) Hide();
        if (target is null) return;
        Popups.AllowAnyForeground();
        target.BringToFront();
    }

    private void ClearThumbnails()
    {
        foreach (var (thumbnail, _) in _thumbnails) Thumbnails.Unregister(thumbnail);
        _thumbnails.Clear();
    }

    private void PlaceThumbnails()
    {
        if (!IsVisible) return;
        var origin = Popups.WindowRect(_handle);
        foreach (var (thumbnail, area) in _thumbnails)
        {
            var p1 = area.PointToScreen(new Point(0, 0));
            var p2 = area.PointToScreen(new Point(area.ActualWidth, area.ActualHeight));
            Thumbnails.Place(thumbnail,
                (int)Math.Round(Math.Min(p1.X, p2.X)) - origin.Left, (int)Math.Round(Math.Min(p1.Y, p2.Y)) - origin.Top,
                (int)Math.Round(Math.Max(p1.X, p2.X)) - origin.Left, (int)Math.Round(Math.Max(p1.Y, p2.Y)) - origin.Top);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        ClearThumbnails();
        base.OnClosed(e);
    }
}
