using System.Collections.Specialized;
using System.Globalization;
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
/// Live previews of a program's windows above its taskbar button, like Windows 11: hovering the
/// button shows them, clicking one brings that window to the front, the X (or a middle click) closes it.
/// The previews are drawn by Windows itself (DWM). The pop-up never takes focus, so the window the
/// user was in stays the active one. One pop-up serves all taskbars.
/// </summary>
public sealed class ThumbnailPreview : Window
{
    private const double MaxThumbWidth = 220, MaxThumbHeight = 130, Gap = 8;

    private readonly StackPanel _cards = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(6) };
    private readonly DispatcherTimer _hideTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly List<(nint Thumbnail, FrameworkElement Area)> _thumbnails = [];
    /// <summary>Windows closed from this pop-up: their cards go at once, without waiting for the program to finish closing.</summary>
    private readonly HashSet<nint> _closing = [];
    private readonly Brush _text, _hover, _active;
    private nint _handle;
    private nint _barHandle;
    private FrameworkElement? _anchor;
    private nint _foreground;

    public ThumbnailPreview()
    {
        var theme = Theme.Current;
        _text = theme.Text;
        _hover = theme.Hover;
        _active = theme.Active;

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = theme.SolidMenu;
        Foreground = _text;
        BorderBrush = theme.MenuBorder;
        BorderThickness = new Thickness(1);
        FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Content = _cards;

        _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); HidePreview(); };
        MouseEnter += (_, _) => _hideTimer.Stop();
        MouseLeave += (_, _) => ScheduleHide();
        SizeChanged += (_, _) => PlaceThumbnails();
    }

    /// <summary>The program whose windows are shown, or null when the pop-up is closed.</summary>
    public TaskGroup? Group { get; private set; }

    public bool AllowClose { get; set; }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            HidePreview();
        }
        base.OnClosing(e);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        NoActivate.Apply(_handle);
        Popups.RoundCorners(_handle);
    }

    /// <summary>Shows the previews of <paramref name="group"/> above its button.</summary>
    public void ShowFor(TaskGroup group, nint barHandle, FrameworkElement anchor, nint foreground)
    {
        _hideTimer.Stop();
        if (group.Count == 0)
        {
            HidePreview();
            return;
        }
        if (Group == group && IsVisible && _anchor == anchor) return;
        Forget();
        Group = group;
        Group.Windows.CollectionChanged += OnWindowsChanged;
        Group.Removed += OnGroupRemoved;
        _barHandle = barHandle;
        _anchor = anchor;
        _foreground = foreground;
        Build();
    }

    /// <summary>Closes the pop-up a moment later, unless the mouse comes back to it or to a button.</summary>
    public void ScheduleHide()
    {
        if (!IsVisible) return;
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    public void CancelHide() => _hideTimer.Stop();

    public void HidePreview()
    {
        _hideTimer.Stop();
        ClearThumbnails();
        Forget();
        _anchor = null;
        if (IsVisible) Hide();
    }

    private void Forget()
    {
        // A window that is still there next time (it asked to save, and the user cancelled) shows again.
        _closing.Clear();
        if (Group is null) return;
        Group.Windows.CollectionChanged -= OnWindowsChanged;
        Group.Removed -= OnGroupRemoved;
        Group = null;
    }

    /// <summary>The X or a middle click: the card goes right away, and with the last card the pop-up.</summary>
    private void CloseWindow(ApplicationWindow window)
    {
        _closing.Add(window.Handle);
        Build();
        window.Close();
    }

    /// <summary>The program's last window closed and its button left the bar (a program that isn't pinned).</summary>
    private void OnGroupRemoved() => Dispatcher.BeginInvoke(() =>
    {
        if (Group is { IsRemoved: true }) HidePreview();
    });

    private void OnWindowsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (Group is null) return;
            if (Group.Count == 0) HidePreview();
            else Build();
        });

    private void ClearThumbnails()
    {
        foreach (var (thumbnail, _) in _thumbnails) Thumbnails.Unregister(thumbnail);
        _thumbnails.Clear();
    }

    private void Build()
    {
        if (Group is null || _anchor is null) return;
        var windows = Group.Windows.Where(w => !_closing.Contains(w.Handle)).ToList();
        if (windows.Count == 0)
        {
            HidePreview();
            return;
        }
        _handle = new WindowInteropHelper(this).EnsureHandle();
        ClearThumbnails();
        _cards.Children.Clear();

        var scale = HwndSource.FromHwnd(_barHandle)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        foreach (var window in windows)
            _cards.Children.Add(Card(window, scale));
        // A window put side by side with others (Windows' snap menu) also shows its whole group, as on Windows 11.
        foreach (var window in windows)
        {
            var members = SnapGroups.Of(window.Handle, out var screen);
            if (members.Count < 2 || members.Any(m => _closing.Contains(m.Handle))) continue;
            _cards.Children.Add(GroupCard(members, screen, window.Handle, scale));
            break;
        }

        // Size the pop-up to its cards and put it above the button, inside the screen.
        _cards.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = _cards.DesiredSize;
        Width = size.Width + 2;
        Height = size.Height + 2;
        var bar = Popups.WindowRect(_barHandle);
        var work = Popups.WorkAreaOf(_barHandle);
        var a1 = _anchor.PointToScreen(new Point(0, 0));
        var a2 = _anchor.PointToScreen(new Point(_anchor.ActualWidth, _anchor.ActualHeight));
        var width = (int)Math.Ceiling(Width * scale);
        var height = (int)Math.Ceiling(Height * scale);
        var x = (int)((a1.X + a2.X) / 2) - width / 2;
        if (work.Width > 0) x = Math.Clamp(x, work.Left + 4, Math.Max(work.Left + 4, work.Right - 4 - width));
        var side = Popups.SideOf(bar, work);
        if (side is Popups.BarSide.Left or Popups.BarSide.Right)
        {
            // A bar at a side: the previews beside it, level with the button.
            var (sx, sy) = Popups.BesideSideBar(bar, work, side, width, height, (int)((a1.Y + a2.Y) / 2), centred: true, (int)(Gap * scale));
            Popups.Place(_handle, sx, sy, width, height);
            if (!IsVisible) Show();
            Dispatcher.BeginInvoke(PlaceThumbnails, DispatcherPriority.Loaded);
            return;
        }
        // A bar at the top of the screen shows the previews below it; otherwise above.
        var barAtTop = bar.Height > 0 && work.Height > 0 && (bar.Top + bar.Bottom) / 2 < (work.Top + work.Bottom) / 2;
        if (barAtTop)
            Popups.Place(_handle, x, Math.Max(bar.Bottom, work.Top) + (int)(Gap * scale), width, height);
        else
        {
            var bottom = (bar.Height > 0 ? Math.Min(bar.Top, work.Bottom) : work.Bottom) - (int)(Gap * scale);
            Popups.Place(_handle, x, bottom - height, width, height);
        }
        if (!IsVisible) Show();
        // Windows draws each preview into its box once WPF has laid the boxes out.
        Dispatcher.BeginInvoke(PlaceThumbnails, DispatcherPriority.Loaded);
    }

    private FrameworkElement Card(ApplicationWindow window, double scale)
    {
        // Each preview keeps its window's shape, fitted into the largest box Windows 11 uses.
        // Minimized windows too: Windows keeps their last picture, and its own taskbar shows it the same way
        // ("show desktop" minimizes everything, so skipping them left only icons).
        var thumbnail = Thumbnails.Register(_handle, window.Handle);
        var (pw, ph) = Thumbnails.SourceSize(thumbnail);
        if (thumbnail != 0 && (pw < 32 || ph < 32))
        {
            // Nothing worth showing (an empty or tiny window): the icon stands in.
            Thumbnails.Unregister(thumbnail);
            thumbnail = 0;
            (pw, ph) = (0, 0);
        }
        double w = MaxThumbWidth, h = MaxThumbHeight * 0.75;
        if (pw > 0 && ph > 0)
        {
            var fit = Math.Min(Math.Min(MaxThumbWidth / (pw / scale), MaxThumbHeight / (ph / scale)), 1.0);
            w = Math.Max(60, pw / scale * fit);
            h = Math.Max(40, ph / scale * fit);
        }

        // Under the preview, the program's icon: it shows when Windows has no picture of the window.
        var area = new Border
        {
            Width = w,
            Height = h,
            Margin = new Thickness(0, 6, 0, 0),
            CornerRadius = new CornerRadius(4),
            Background = _hover,
            Child = new Image
            {
                Source = window.Icon, Width = 32, Height = 32,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        if (thumbnail != 0) _thumbnails.Add((thumbnail, area));

        var close = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(4), Background = Brushes.Transparent,
            ToolTip = Strings.WindowClose,
            Child = new TextBlock
            {
                Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = _text,
            },
        };
        close.MouseEnter += (_, _) => close.Background = Theme.Current.Flashing;
        close.MouseLeave += (_, _) => close.Background = Brushes.Transparent;
        close.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseWindow(window); };
        DockPanel.SetDock(close, Dock.Right);

        var header = new DockPanel { LastChildFill = true, Height = 24 };
        header.Children.Add(close);
        var icon = new Image { Source = window.Icon, Width = 16, Height = 16, Margin = new Thickness(2, 0, 8, 0) };
        DockPanel.SetDock(icon, Dock.Left);
        header.Children.Add(icon);
        header.Children.Add(new TextBlock
        {
            Text = window.Title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12, Foreground = _text,
        });

        var content = new StackPanel { Width = Math.Max(w, 150) };
        content.Children.Add(header);
        content.Children.Add(area);
        area.HorizontalAlignment = HorizontalAlignment.Center;

        var isFront = window.Handle == _foreground;
        var card = new Border
        {
            Padding = new Thickness(8), Margin = new Thickness(2), CornerRadius = new CornerRadius(6),
            Background = isFront ? _active : Brushes.Transparent, Child = content, ToolTip = window.Title,
        };
        card.MouseEnter += (_, _) => card.Background = _hover;
        card.MouseLeave += (_, _) => card.Background = isFront ? _active : Brushes.Transparent;
        card.MouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                HidePreview();
                window.BringToFront();
            }
            else if (e.ChangedButton == MouseButton.Middle)
            {
                // Middle click closes the window, as on Windows.
                CloseWindow(window);
            }
            e.Handled = true;
        };
        return card;
    }

    /// <summary>A snap group: each window's preview where it sits on the screen, scaled down together.</summary>
    private FrameworkElement GroupCard(IReadOnlyList<SnapGroups.Member> members, Popups.PixelRect screen, nint hovered, double scale)
    {
        double sw = Math.Max(1, screen.Right - screen.Left), sh = Math.Max(1, screen.Bottom - screen.Top);
        var fit = Math.Min(MaxThumbWidth * 1.3 / (sw / scale), MaxThumbHeight / (sh / scale));
        var canvas = new Canvas { Width = sw / scale * fit, Height = sh / scale * fit, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var member in members)
        {
            var b = member.Bounds;
            var slot = new Border
            {
                Width = Math.Max(8, (b.Right - b.Left) / scale * fit - 2),
                Height = Math.Max(8, (b.Bottom - b.Top) / scale * fit - 2),
                CornerRadius = new CornerRadius(3),
                Background = _hover,
            };
            Canvas.SetLeft(slot, (b.Left - screen.Left) / scale * fit + 1);
            Canvas.SetTop(slot, (b.Top - screen.Top) / scale * fit + 1);
            canvas.Children.Add(slot);
            var thumbnail = Thumbnails.Register(_handle, member.Handle);
            if (thumbnail != 0) _thumbnails.Add((thumbnail, slot));
        }

        var content = new StackPanel { MinWidth = Math.Max(canvas.Width, 150) };
        content.Children.Add(new TextBlock
        {
            Text = Strings.SnapGroup, Height = 24, Padding = new Thickness(2, 4, 0, 0), FontSize = 12, Foreground = _text,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        content.Children.Add(canvas);
        canvas.HorizontalAlignment = HorizontalAlignment.Center;
        // The preview keeps the screen's own left and right, whatever the language.
        canvas.FlowDirection = FlowDirection.LeftToRight;

        var card = new Border
        {
            Padding = new Thickness(8), Margin = new Thickness(2), CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent, Child = content, ToolTip = Strings.SnapGroupHint,
        };
        card.MouseEnter += (_, _) => card.Background = _hover;
        card.MouseLeave += (_, _) => card.Background = Brushes.Transparent;
        card.MouseUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            e.Handled = true;
            HidePreview();
            // The others first, the window whose button was hovered last, so it ends up active.
            foreach (var member in members.Where(m => m.Handle != hovered)) Popups.BringToFront(member.Handle);
            Popups.BringToFront(hovered);
        };
        return card;
    }

    /// <summary>Tells Windows where to draw each preview, in the pop-up's own pixels.</summary>
    private void PlaceThumbnails()
    {
        if (!IsVisible) return;
        var origin = Popups.WindowRect(_handle);
        foreach (var (thumbnail, area) in _thumbnails)
        {
            if (!area.IsVisible) continue;
            // Corners on screen (pixels); right-to-left layouts mirror them, so take the smaller and larger.
            var p1 = area.PointToScreen(new Point(0, 0));
            var p2 = area.PointToScreen(new Point(area.ActualWidth, area.ActualHeight));
            Thumbnails.Place(thumbnail,
                (int)Math.Round(Math.Min(p1.X, p2.X)) - origin.Left, (int)Math.Round(Math.Min(p1.Y, p2.Y)) - origin.Top,
                (int)Math.Round(Math.Max(p1.X, p2.X)) - origin.Left, (int)Math.Round(Math.Max(p1.Y, p2.Y)) - origin.Top);
        }
    }
}
