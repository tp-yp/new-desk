using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NewDesk.Shell;

internal enum MarkTool { Arrow, Frame, Marker, Text, Blur }

/// <summary>
/// What the user draws over a taken part of the screen: arrows, frames, a marker, text, and hiding details.
/// The same drawing is used on the screen and in the picture that is copied, so both look alike.
/// </summary>
internal sealed class SnipMarks : FrameworkElement
{
    /// <summary>One thing drawn. Points are in the screen's units, from the part's corner.</summary>
    private sealed record Mark(MarkTool Tool, List<Point> Points, Color Color, string Text = "", ImageSource? Hidden = null);

    private const double Thickness = 3.5, MarkerThickness = 18, TextSize = 20, BlurBlock = 12;
    private static readonly Typeface Letters = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private readonly BitmapSource _picture;
    private readonly double _scale;
    private readonly Canvas _canvas;
    private readonly List<Mark> _marks = [];
    private Mark? _drawing;
    private TextBox? _typing;
    private Point _typingAt;
    private readonly Dictionary<MarkTool, Color> _colors = new() { [MarkTool.Marker] = Colors.Yellow };
    private byte[]? _pixels;

    /// <param name="picture">The part that was taken, in the screen's pixels.</param>
    /// <param name="scale">Pixels for one unit of the screen.</param>
    /// <param name="canvas">Where the box for typing text is shown.</param>
    public SnipMarks(BitmapSource picture, double scale, Rect place, Canvas canvas)
    {
        (_picture, _scale, _canvas) = (picture, scale, canvas);
        Width = place.Width;
        Height = place.Height;
        Canvas.SetLeft(this, place.X);
        Canvas.SetTop(this, place.Y);
        ClipToBounds = true;
        Cursor = Cursors.Cross;
    }

    /// <summary>Something was drawn or taken back.</summary>
    public event Action? Changed;

    public MarkTool Tool { get; private set; } = MarkTool.Arrow;
    public bool Any => _marks.Count > 0;
    public bool HidesDetails => _marks.Any(m => m.Tool == MarkTool.Blur);
    public bool IsTyping => _typing is not null;

    /// <summary>The tool's colour; the marker keeps one of its own (yellow at first).</summary>
    public Color Color => _colors.GetValueOrDefault(Tool == MarkTool.Marker ? MarkTool.Marker : MarkTool.Arrow, Color.FromRgb(0xE5, 0x39, 0x35));

    public void Use(MarkTool tool)
    {
        EndTyping(keep: true);
        Tool = tool;
        Cursor = tool == MarkTool.Text ? Cursors.IBeam : Cursors.Cross;
    }

    public void Use(Color color)
    {
        _colors[Tool == MarkTool.Marker ? MarkTool.Marker : MarkTool.Arrow] = color;
        if (_typing is not null) _typing.Foreground = _typing.CaretBrush = new SolidColorBrush(color);
    }

    public void Undo()
    {
        if (_typing is not null)
        {
            EndTyping(keep: false);
            return;
        }
        if (_marks.Count == 0) return;
        _marks.RemoveAt(_marks.Count - 1);
        InvalidateVisual();
        Changed?.Invoke();
    }

    // ---- Drawing with the mouse ----

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        var at = Inside(e.GetPosition(this));
        if (Tool == MarkTool.Text)
        {
            // A click beside the text being typed only ends it.
            if (_typing is not null) EndTyping(keep: true);
            else StartTyping(at);
            return;
        }
        _drawing = new Mark(Tool, [at, at], Color);
        CaptureMouse();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_drawing is null) return;
        var at = Inside(e.GetPosition(this));
        if (_drawing.Tool == MarkTool.Marker && Keyboard.Modifiers != ModifierKeys.Shift)
        {
            if ((_drawing.Points[^1] - at).Length >= 2) _drawing.Points.Add(at);
        }
        else
        {
            _drawing.Points.RemoveRange(1, _drawing.Points.Count - 1);
            _drawing.Points.Add(at);
        }
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        e.Handled = true;
        ReleaseMouseCapture();
        Finish();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => Finish();

    private void Finish()
    {
        if (_drawing is not { } mark) return;
        _drawing = null;
        // A click without a drag draws nothing.
        if (mark.Points.Max(p => (p - mark.Points[0]).Length) >= 4) Add(mark);
        else InvalidateVisual();
    }

    private void Add(Mark mark)
    {
        if (mark.Tool == MarkTool.Blur) mark = mark with { Hidden = Mosaic(new Rect(mark.Points[0], mark.Points[^1])) };
        _marks.Add(mark);
        InvalidateVisual();
        Changed?.Invoke();
    }

    private Point Inside(Point p) => new(Math.Clamp(p.X, 0, Width), Math.Clamp(p.Y, 0, Height));

    // ---- Text ----

    private void StartTyping(Point at)
    {
        _typingAt = at;
        _typing = new TextBox
        {
            Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            Foreground = new SolidColorBrush(Color),
            CaretBrush = new SolidColorBrush(Color),
            BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Padding = new Thickness(0),
            FontFamily = Letters.FontFamily, FontWeight = Letters.Weight, FontSize = TextSize,
            MinWidth = 40, AcceptsReturn = false, TextWrapping = TextWrapping.Wrap,
        };
        var box = _typing;
        box.TextChanged += (_, _) => PlaceTyping();
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            EndTyping(keep: e.Key == Key.Enter);
        };
        box.LostKeyboardFocus += (_, _) => { if (ReferenceEquals(_typing, box)) EndTyping(keep: true); };
        PlaceTyping();
        _canvas.Children.Add(box);
        Dispatcher.BeginInvoke(() => { box.Focus(); Keyboard.Focus(box); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Hebrew grows to the left from where the user clicked, English to the right.</summary>
    private void PlaceTyping()
    {
        if (_typing is null) return;
        var hebrew = IsRightToLeft(_typing.Text);
        _typing.FlowDirection = hebrew ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        _typing.MaxWidth = Math.Max(60, hebrew ? _typingAt.X : Width - _typingAt.X) + 6;
        double x = Canvas.GetLeft(this) + _typingAt.X, y = Canvas.GetTop(this) + _typingAt.Y;
        Canvas.SetTop(_typing, y - 1);
        Canvas.SetLeft(_typing, hebrew ? double.NaN : x - 3);
        Canvas.SetRight(_typing, hebrew ? _canvas.ActualWidth - x - 3 : double.NaN);
    }

    public void EndTyping(bool keep)
    {
        if (_typing is not { } box) return;
        _typing = null;
        _canvas.Children.Remove(box);
        if (keep && !string.IsNullOrWhiteSpace(box.Text)) Add(new Mark(MarkTool.Text, [_typingAt], Color, box.Text.Trim()));
        Window.GetWindow(_canvas)?.Focus();
    }

    /// <summary>By the first letter; before any letter, right to left (the user writes Hebrew).</summary>
    private static bool IsRightToLeft(string text)
    {
        foreach (var c in text)
        {
            if (c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF') return true;
            if (char.IsLetter(c)) return false;
        }
        return true;
    }

    // ---- Drawing ----

    protected override void OnRender(DrawingContext dc)
    {
        // A clear background, so the whole part answers the mouse.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, Width, Height));
        foreach (var mark in _marks) Draw(dc, mark);
        if (_drawing is not null) Draw(dc, _drawing);
    }

    private void Draw(DrawingContext dc, Mark mark)
    {
        var brush = new SolidColorBrush(mark.Color);
        Point from = mark.Points[0], to = mark.Points[^1];
        switch (mark.Tool)
        {
            case MarkTool.Arrow:
            {
                var along = to - from;
                if (along.Length < 1) return;
                var head = Math.Min(18, along.Length * 0.6);
                along.Normalize();
                var side = new Vector(-along.Y, along.X);
                var neck = to - along * head;
                var shape = new StreamGeometry();
                using (var g = shape.Open())
                {
                    g.BeginFigure(to, isFilled: true, isClosed: true);
                    g.LineTo(neck + side * head * 0.55, true, true);
                    g.LineTo(neck - side * head * 0.55, true, true);
                }
                dc.DrawLine(new Pen(brush, Thickness) { StartLineCap = PenLineCap.Round }, from, neck + along);
                dc.DrawGeometry(brush, null, shape);
                break;
            }
            case MarkTool.Frame:
                dc.DrawRoundedRectangle(null, new Pen(brush, Thickness), new Rect(from, to), 3, 3);
                break;
            case MarkTool.Marker:
            {
                var line = new StreamGeometry();
                using (var g = line.Open())
                {
                    g.BeginFigure(from, isFilled: false, isClosed: false);
                    g.PolyLineTo(mark.Points.Skip(1).ToList(), true, true);
                }
                // One see-through line, so crossing itself does not get darker.
                dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(0x70, mark.Color.R, mark.Color.G, mark.Color.B)), MarkerThickness)
                    { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat, LineJoin = PenLineJoin.Round }, line);
                break;
            }
            case MarkTool.Text:
            {
                var hebrew = IsRightToLeft(mark.Text);
                var text = new FormattedText(mark.Text, CultureInfo.CurrentUICulture, hebrew ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, Letters, TextSize, brush, 1)
                {
                    MaxTextWidth = Math.Max(60, hebrew ? from.X : Width - from.X),
                };
                // Right to left, the text's origin is its right edge. A thin edge around the letters keeps them readable on any picture.
                var letters = text.BuildGeometry(from);
                var light = 0.299 * mark.Color.R + 0.587 * mark.Color.G + 0.114 * mark.Color.B > 150;
                dc.DrawGeometry(null, new Pen(light ? Brushes.Black : Brushes.White, 3) { LineJoin = PenLineJoin.Round }, letters);
                dc.DrawGeometry(brush, null, letters);
                break;
            }
            case MarkTool.Blur:
            {
                var area = new Rect(from, to);
                if (mark.Hidden is null) dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xB0, 0x80, 0x80, 0x80)), new Pen(Brushes.White, 1), area);
                else dc.DrawImage(mark.Hidden, area);
                break;
            }
        }
    }

    /// <summary>
    /// Covers a place with large squares of colour, each the average of a wide area around it, so what was written
    /// there cannot be worked out from them. Nothing of the original stays underneath in the copied picture.
    /// </summary>
    private BitmapSource Mosaic(Rect area)
    {
        int width = _picture.PixelWidth, height = _picture.PixelHeight, stride = width * 4;
        if (_pixels is null)
        {
            _pixels = new byte[stride * height];
            new FormatConvertedBitmap(_picture, PixelFormats.Bgra32, null, 0).CopyPixels(_pixels, stride, 0);
        }
        var columns = Math.Max(1, (int)Math.Ceiling(area.Width / BlurBlock));
        var rows = Math.Max(1, (int)Math.Ceiling(area.Height / BlurBlock));
        double blockWidth = area.Width * _scale / columns, blockHeight = area.Height * _scale / rows;
        var result = new byte[columns * rows * 4];
        for (var row = 0; row < rows; row++)
            for (var column = 0; column < columns; column++)
            {
                // Three squares wide and high, around this one.
                int x0 = Math.Clamp((int)(area.X * _scale + (column - 1) * blockWidth), 0, width - 1), x1 = Math.Clamp((int)(area.X * _scale + (column + 2) * blockWidth), x0 + 1, width);
                int y0 = Math.Clamp((int)(area.Y * _scale + (row - 1) * blockHeight), 0, height - 1), y1 = Math.Clamp((int)(area.Y * _scale + (row + 2) * blockHeight), y0 + 1, height);
                long b = 0, g = 0, r = 0, count = 0;
                for (var y = y0; y < y1; y++)
                    for (var x = x0; x < x1; x++, count++)
                    {
                        var i = y * stride + x * 4;
                        b += _pixels[i];
                        g += _pixels[i + 1];
                        r += _pixels[i + 2];
                    }
                var at = (row * columns + column) * 4;
                (result[at], result[at + 1], result[at + 2], result[at + 3]) = ((byte)(b / count), (byte)(g / count), (byte)(r / count), 255);
            }
        // Enlarged without smoothing, with sharp squares, at the picture's own pixels.
        int fullWidth = Math.Max(1, (int)Math.Ceiling(area.Width * _scale)), fullHeight = Math.Max(1, (int)Math.Ceiling(area.Height * _scale));
        var full = new byte[fullWidth * fullHeight * 4];
        for (var y = 0; y < fullHeight; y++)
            for (var x = 0; x < fullWidth; x++)
            {
                var at = (Math.Min(rows - 1, y * rows / fullHeight) * columns + Math.Min(columns - 1, x * columns / fullWidth)) * 4;
                Array.Copy(result, at, full, (y * fullWidth + x) * 4, 4);
            }
        var image = BitmapSource.Create(fullWidth, fullHeight, 96, 96, PixelFormats.Bgra32, null, full, fullWidth * 4);
        image.Freeze();
        return image;
    }

    /// <summary>The part with everything drawn on it, at the part's own size in pixels.</summary>
    public BitmapSource Flatten()
    {
        EndTyping(keep: true);
        if (!Any) return _picture;
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(_picture, new Rect(0, 0, _picture.PixelWidth / _scale, _picture.PixelHeight / _scale));
            foreach (var mark in _marks) Draw(dc, mark);
        }
        var drawn = new RenderTargetBitmap(_picture.PixelWidth, _picture.PixelHeight, 96 * _scale, 96 * _scale, PixelFormats.Pbgra32);
        drawn.Render(visual);
        var picture = new FormatConvertedBitmap(drawn, PixelFormats.Bgr32, null, 0);
        picture.Freeze();
        return picture;
    }

    /// <summary>For the screenshots: one of each kind.</summary>
    internal void DrawSamples(string text)
    {
        Add(new Mark(MarkTool.Marker, [new(Width * 0.1, Height * 0.2), new(Width * 0.45, Height * 0.2)], Colors.Yellow));
        Add(new Mark(MarkTool.Frame, [new(Width * 0.55, Height * 0.1), new(Width * 0.9, Height * 0.35)], Color.FromRgb(0xE5, 0x39, 0x35)));
        Add(new Mark(MarkTool.Arrow, [new(Width * 0.35, Height * 0.75), new(Width * 0.56, Height * 0.4)], Color.FromRgb(0xE5, 0x39, 0x35)));
        Add(new Mark(MarkTool.Blur, [new(Width * 0.6, Height * 0.6), new(Width * 0.92, Height * 0.85)], Colors.Black));
        Add(new Mark(MarkTool.Text, [new(Width * 0.4, Height * 0.76)], Color.FromRgb(0x1E, 0x88, 0xE5), text));
    }
}
