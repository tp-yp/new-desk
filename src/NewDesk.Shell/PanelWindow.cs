using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using NewDesk.Platform;

namespace NewDesk.Shell;

public enum PanelKind
{
    None,
    TrayOverflow,
    QuickSettings,
    Calendar,
    Widgets,
}

/// <summary>
/// Base for NewDesk's pop-up panels above the bar (hidden tray icons, quick settings, clock and
/// calendar). Like Windows' own pop-ups they take focus when they open and close as soon as anything
/// else gets it: a click on the desktop, on a window, or Escape. Clicks on the NewDesk bar don't move
/// focus (the bar never takes it), so the bar closes open panels itself.
/// </summary>
public class PanelWindow : Window
{
    /// <summary>See <see cref="QuietWindowAutomationPeer"/>: the widgets board changes all the time.</summary>
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new QuietWindowAutomationPeer(this);

    private const double Gap = 12;
    private nint _handle;
    private DateTime _hiddenAt;
    private int _bottomPx, _topPx, _anchorXPx;
    private bool _alignRight, _centered, _below;
    private Popups.BarSide _side;
    private Popups.PixelRect _bar;
    private int _anchorYPx, _gapPx;

    public Brush TextBrush { get; }
    public Brush SubtleBrush { get; }
    public Brush HoverBrush { get; }
    public Brush BorderLineBrush { get; }
    public Brush FooterBrush { get; }
    public Brush CardBrush { get; }
    public Brush PanelBrush { get; }
    public Brush AccentBrush { get; }
    public Brush OnAccentBrush { get; }
    public Brush TileOffBrush { get; }
    public Brush ChipBrush { get; }
    public bool IsRightToLeft { get; }

    /// <summary>The style the panel was built with (bound to in XAML for corner sizes).</summary>
    public ShellTheme Look { get; }

    private bool _wrapping;

    /// <summary>Material: the panel's content sits on a rounded sheet.</summary>
    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (_wrapping || !Look.RoundedByWpf || newContent is not UIElement element) return;
        _wrapping = true;
        Content = null; // the content may only have one parent: free it before the sheet takes it
        Content = WindowLook.Sheet(element, PanelBrush, BorderLineBrush);
        _wrapping = false;
    }

    public PanelWindow()
    {
        var theme = Look = Theme.Current;
        TextBrush = theme.Text;
        SubtleBrush = theme.SubtleText;
        HoverBrush = theme.Hover;
        BorderLineBrush = theme.MenuBorder;
        FooterBrush = theme.MenuFooter;
        CardBrush = theme.Card;
        PanelBrush = theme.MenuBackground;
        AccentBrush = theme.Accent;
        OnAccentBrush = theme.OnAccent;
        TileOffBrush = theme.TileOff;
        ChipBrush = theme.Chip;

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SizeToContent = SizeToContent.Height;
        Background = PanelBrush;
        Foreground = TextBrush;
        BorderBrush = BorderLineBrush;
        BorderThickness = new Thickness(1);
        IsRightToLeft = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft;
        FlowDirection = IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        WindowLook.Prepare(this);

        Deactivated += (_, _) => HidePanel(fromDeactivate: true);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !OnEscape())
            {
                e.Handled = true;
                HidePanel(fromDeactivate: false);
            }
        };
        // Re-anchor after WPF has finished resizing the window (the native size can lag behind the event).
        SizeChanged += (_, _) =>
        {
            KeepAnchored();
            Dispatcher.BeginInvoke(KeepAnchored, System.Windows.Threading.DispatcherPriority.Loaded);
        };
    }

    /// <summary>The panel is reused; it only really closes when NewDesk exits.</summary>
    public bool AllowClose { get; set; }

    public PanelKind Kind { get; protected init; }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            HidePanel(fromDeactivate: false);
        }
        base.OnClosing(e);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        WindowLook.Apply(this, _handle, Look.SolidMenu);
    }

    /// <summary>True for a moment after the panel closed because it lost focus (see the Start menu).</summary>
    public bool JustClosed => (DateTime.UtcNow - _hiddenAt).TotalMilliseconds < 300;

    /// <summary>Escape inside the panel: return true when the panel handled it (e.g. went back a page).</summary>
    protected virtual bool OnEscape() => false;

    /// <summary>Called right before the panel shows, to refresh what it displays.</summary>
    protected virtual void OnOpening() { }

    /// <summary>Called after the panel hid.</summary>
    protected virtual void OnHidden() { }

    /// <summary>
    /// Opens the panel above the bar. Centred on the anchor when <paramref name="centered"/>, else
    /// against the screen edge on the anchor's side (where Windows puts quick settings and the calendar).
    /// </summary>
    public void Open(nint barHandle, FrameworkElement anchor, bool centered)
    {
        OnOpening();
        _handle = new WindowInteropHelper(this).EnsureHandle();
        var bar = Popups.WindowRect(barHandle);
        var work = Popups.WorkAreaOf(barHandle);
        if (bar.Width > 0 && work.Width > 0)
        {
            var scale = HwndSource.FromHwnd(barHandle)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            var gap = (int)(Gap * scale);
            var a1 = anchor.PointToScreen(new Point(0, 0));
            var a2 = anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight));
            var anchorCenter = (int)((a1.X + a2.X) / 2);
            _side = Popups.SideOf(bar, work);
            _bar = bar;
            _gapPx = gap;
            _anchorYPx = (int)((a1.Y + a2.Y) / 2);
            // Above a bar at the bottom of the screen; below the Mac look's bar at the top.
            _below = (bar.Top + bar.Bottom) / 2 < (work.Top + work.Bottom) / 2;
            _bottomPx = Math.Min(bar.Top, work.Bottom) - gap;
            _topPx = Math.Max(bar.Bottom, work.Top) + gap;
            _centered = centered;
            _alignRight = anchorCenter > (bar.Left + bar.Right) / 2;
            _anchorXPx = centered ? anchorCenter : _alignRight ? work.Right - gap : work.Left + gap;

            // The room between the bar and the far edge of the work area: the panel never goes past it.
            var room = ((_side is Popups.BarSide.Left or Popups.BarSide.Right ? work.Height - 2 * gap
                : _below ? work.Bottom - 4 - _topPx : _bottomPx - work.Top - 4) / scale) - 2;
            _roomDip = room;
            if (room > 100) FitHeight(room);
            if (Content is FrameworkElement content)
            {
                content.Measure(new Size(Width, double.PositiveInfinity));
                var height = (int)((content.DesiredSize.Height + 2) * scale);
                var width = (int)(Width * scale);
                Place(width, height, work);
            }
        }
        if (Content is System.Windows.Controls.Border sheet) WindowLook.Frost(sheet, _handle, PanelBrush);
        Show();
        Activate();
        if (!Popups.BringToFront(_handle)) Log.Write($"{Kind}: Windows did not let the panel come to the front.");
        OnOpened();
    }

    /// <summary>For the screenshot check in CI: shows the panel as it opens, without a bar to sit on.</summary>
    internal void ShowForScreenshot()
    {
        OnOpening();
        ShowActivated = false;
        Left = 0;
        Top = 0;
        Show();
    }

    /// <summary>
    /// Called before the panel opens with the height it may take (in device-independent units). A panel
    /// with a list that can shrink (the calendar's notifications) makes it shorter here; by default the
    /// whole panel is capped, so at worst its end scrolls out of view instead of out of the screen.
    /// </summary>
    protected virtual void FitHeight(double room) => MaxHeight = room;

    /// <summary>Gives <paramref name="list"/> whatever height the rest of the panel leaves, up to <paramref name="most"/>.</summary>
    protected void FitList(FrameworkElement list, double room, double most)
    {
        if (Content is not FrameworkElement content) return;
        list.MaxHeight = 0;
        content.Measure(new Size(Width, double.PositiveInfinity));
        var rest = content.DesiredSize.Height;
        list.MaxHeight = Math.Clamp(room - rest, 60, Math.Max(60, most));
    }

    /// <summary>Called once the panel is visible and active (to set keyboard focus).</summary>
    protected virtual void OnOpened() { }

    /// <summary>
    /// The panel's side that is free to grow, on the screen: -1 its left (it sits against the right), +1 its
    /// right, 0 both (it is centred on its button and grows both ways).
    /// </summary>
    protected int FreeSide => _side switch
    {
        Popups.BarSide.Left => +1,
        Popups.BarSide.Right => -1,
        _ when _centered => 0,
        _ => _alignRight ? -1 : +1,
    };

    private double _roomDip;
    private bool _refitting;

    private void Place(int width, int height, Popups.PixelRect work)
    {
        int x, top;
        if (_side is Popups.BarSide.Left or Popups.BarSide.Right)
        {
            // A bar at a side of the screen: the panel opens beside it, level with its button.
            (x, top) = Popups.BesideSideBar(_bar, work, _side, width, height, _anchorYPx, centred: true, _gapPx);
        }
        else
        {
            x = _centered ? _anchorXPx - width / 2 : _alignRight ? _anchorXPx - width : _anchorXPx;
            if (work.Width > 0) x = Math.Clamp(x, work.Left + 4, Math.Max(work.Left + 4, work.Right - 4 - width));
            top = _below ? Math.Max(work.Top + 4, Math.Min(_topPx, work.Bottom - 4 - height)) : Math.Max(work.Top + 4, _bottomPx - height);
        }
        var now = Popups.WindowRect(_handle);
        if (now.Left == x && now.Top == top && now.Width == width && now.Height == height) return;
        Popups.Place(_handle, x, top, width, height);
    }

    /// <summary>When the content grows or shrinks (another page), the panel stays sitting on the bar.</summary>
    private void KeepAnchored()
    {
        if (_handle == 0 || _bottomPx == 0 || !IsVisible) return;
        // The size WPF wants, in pixels, rather than the window's current native size.
        var scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        var width = (int)Math.Round(ActualWidth * scale);
        var height = (int)Math.Round(ActualHeight * scale);
        if (width <= 0 || height <= 0) return;
        // Grown past the room it has (more notifications came in while open): fit again, so its end does
        // not go past the bar and the bottom of the screen.
        if (_roomDip > 100 && ActualHeight > _roomDip + 2 && !_refitting)
        {
            _refitting = true;
            try
            {
                FitHeight(_roomDip);
                if (Content is FrameworkElement content)
                {
                    content.Measure(new Size(ActualWidth, double.PositiveInfinity));
                    if (content.DesiredSize.Height > _roomDip + 2) MaxHeight = _roomDip;
                }
            }
            finally { _refitting = false; }
            Dispatcher.BeginInvoke(KeepAnchored, System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }
        Place(width, height, Popups.WorkAreaOf(_handle));
    }

    public void HidePanel(bool fromDeactivate)
    {
        if (!IsVisible) return;
        if (fromDeactivate) _hiddenAt = DateTime.UtcNow;
        Hide();
        OnHidden();
    }

    /// <summary>Opens a settings page or program and closes the panel, as Windows does.</summary>
    protected void OpenAndClose(string target)
    {
        Popups.AllowAnyForeground();
        Shell.Open(target);
        HidePanel(fromDeactivate: false);
    }
}
