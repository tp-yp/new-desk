using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Snap layouts, as in Windows 11: resting the mouse on a window's maximize button opens a small menu of
/// layouts (halves, thirds, quarters and mixes); clicking a part of one puts the window there. Only while
/// NewDesk is the only shell (Explorer shows Windows' own otherwise).
/// </summary>
internal sealed class SnapLayouts : IDisposable
{
    /// <summary>The layouts: each a list of parts, as shares of the screen (left, top, right, bottom).</summary>
    private static readonly (double L, double T, double R, double B)[][] Layouts =
    [
        [(0, 0, 0.5, 1), (0.5, 0, 1, 1)],
        [(0, 0, 2 / 3.0, 1), (2 / 3.0, 0, 1, 1)],
        [(0, 0, 1 / 3.0, 1), (1 / 3.0, 0, 2 / 3.0, 1), (2 / 3.0, 0, 1, 1)],
        [(0, 0, 0.5, 1), (0.5, 0, 1, 0.5), (0.5, 0.5, 1, 1)],
        [(0, 0, 0.5, 0.5), (0.5, 0, 1, 0.5), (0, 0.5, 0.5, 1), (0.5, 0.5, 1, 1)],
        [(0, 0, 0.25, 1), (0.25, 0, 0.75, 1), (0.75, 0, 1, 1)],
    ];

    private readonly DispatcherTimer _timer;
    private nint _hovered;
    private DateTime _hoverSince;
    private DateTime _outsideSince;
    private MenuWindow? _menu;

    public SnapLayouts(Dispatcher dispatcher)
    {
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background, (_, _) => Tick(), dispatcher);
        _timer.Start();
        Log.Write("Snap layouts: on (rest the mouse on a maximize button).");
    }

    private void Tick()
    {
        // Mouse buttons held: a drag or a click, not a rest.
        if (Mouse.LeftButton == MouseButtonState.Pressed && _menu?.IsMouseOver != true)
        {
            _hovered = 0;
            return;
        }
        nint button;
        try { button = WindowSnap.MaximizeButtonUnderMouse(); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException) { button = 0; }

        if (_menu is { IsVisible: true })
        {
            if (_menu.IsMouseOver || button == _menu.Target) _outsideSince = DateTime.Now;
            else if (DateTime.Now - _outsideSince > TimeSpan.FromMilliseconds(450)) HideMenu();
            return;
        }

        if (button == 0)
        {
            _hovered = 0;
            return;
        }
        if (button != _hovered)
        {
            _hovered = button;
            _hoverSince = DateTime.Now;
            return;
        }
        if (DateTime.Now - _hoverSince < TimeSpan.FromMilliseconds(500)) return;
        ShowMenu(button);
    }

    private void ShowMenu(nint target)
    {
        // Made anew each time, so it follows the current look.
        _menu?.Close();
        _menu = new MenuWindow(this);
        _menu.Target = target;
        _outsideSince = DateTime.Now;
        var (x, y) = PasteKeys.CursorPosition();
        _menu.ShowNear(x, y);
    }

    private void HideMenu()
    {
        _menu?.Hide();
        _hovered = 0;
    }

    private void Choose(nint target, (double L, double T, double R, double B) part)
    {
        HideMenu();
        Log.Write($"Snap layouts: window 0x{target:X} to {part.L:0.##},{part.T:0.##}-{part.R:0.##},{part.B:0.##}.");
        WindowSnap.SnapTo(target, part.L, part.T, part.R, part.B);
    }

    public void Dispose()
    {
        _timer.Stop();
        _menu?.Close();
        _menu = null;
    }

    /// <summary>The menu: one small picture of the screen per layout; each part lights up under the mouse.</summary>
    private sealed class MenuWindow : Window
    {
        private const double Cell = 64, Gap = 3;
        private readonly SnapLayouts _owner;

        public nint Target { get; set; }

        public MenuWindow(SnapLayouts owner)
        {
            _owner = owner;
            var theme = Theme.Current;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            FlowDirection = FlowDirection.LeftToRight; // pictures of the screen: left is left
            SourceInitialized += (_, _) => NoActivate.Apply(new WindowInteropHelper(this).Handle);

            var grid = new WrapPanel { Width = 3 * (Cell + 14) };
            foreach (var layout in Layouts) grid.Children.Add(Picture(layout, theme));
            Content = new Border
            {
                Background = theme.SolidMenu,
                BorderBrush = theme.MenuBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(theme.IsMaterial ? 18 : 8),
                Padding = new Thickness(6),
                Margin = new Thickness(10),
                Child = grid,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.3 },
            };
        }

        private UIElement Picture((double L, double T, double R, double B)[] layout, ShellTheme theme)
        {
            var height = Cell * 0.62;
            var canvas = new Canvas { Width = Cell, Height = height, Margin = new Thickness(7) };
            var idle = theme.Hover;
            var lit = theme.Accent;
            foreach (var part in layout)
            {
                var box = new Rectangle
                {
                    Width = Math.Max(1, (part.R - part.L) * Cell - Gap),
                    Height = Math.Max(1, (part.B - part.T) * height - Gap),
                    RadiusX = 3, RadiusY = 3,
                    Fill = idle,
                    Stroke = theme.MenuBorder,
                    StrokeThickness = 1,
                    Cursor = Cursors.Hand,
                };
                Canvas.SetLeft(box, part.L * Cell + Gap / 2);
                Canvas.SetTop(box, part.T * height + Gap / 2);
                box.MouseEnter += (_, _) => box.Fill = lit;
                box.MouseLeave += (_, _) => box.Fill = idle;
                var chosen = part;
                box.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    _owner.Choose(Target, chosen);
                };
                canvas.Children.Add(box);
            }
            return canvas;
        }

        /// <summary>Under the mouse (screen pixels), kept on the screen.</summary>
        public void ShowNear(int x, int y)
        {
            if (!IsVisible) Show();
            UpdateLayout();
            var handle = new WindowInteropHelper(this).Handle;
            var scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            var width = (int)Math.Round(ActualWidth * scale);
            var height = (int)Math.Round(ActualHeight * scale);
            var area = SystemParameters.WorkArea;
            var right = (int)Math.Round((area.Right) * scale);
            var left = Math.Clamp(x - width / 2, (int)Math.Round(area.Left * scale), Math.Max(0, right - width));
            Popups.Place(handle, left, y + 4, width, height);
        }
    }
}
