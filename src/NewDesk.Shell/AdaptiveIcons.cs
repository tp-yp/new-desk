using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Android-style round icons ("adaptive icons") made from any program icon, for the Material look.
/// The icon is never cut: it sits whole in the middle of a circle, and the circle is filled with a
/// colour taken from the icon. An icon drawn on its own square plate (a coloured background up to its
/// edges) gets the plate's colour, so the plate seems to continue to the circle's edge; any other icon
/// gets a pale tint of its main colour, like the phone does for older apps.
/// </summary>
internal static class AdaptiveIcons
{
    /// <summary>Pixel size of the made pictures: sharp up to about 80 points at 150% scaling.</summary>
    private const int Size = 160;

    /// <summary>The size to ask Windows for the source icon in, so it is never stretched up onto the circle.</summary>
    public const int SourceSize = 160;

    private static readonly ConditionalWeakTable<ImageSource, ImageSource> Cache = [];
    private static readonly ConditionalWeakTable<ImageSource, ImageSource> SquareLight = [];
    private static readonly ConditionalWeakTable<ImageSource, ImageSource> SquareDark = [];

    /// <summary>The round picture for this icon (made once per icon).</summary>
    public static ImageSource Make(ImageSource icon) => Make(icon, square: false);

    /// <summary>
    /// The round picture (Android), or with <paramref name="square"/> the Mac look's: the icon on a
    /// rounded square with soft corners, lit a little from the top like glass.
    /// </summary>
    public static ImageSource Make(ImageSource icon, bool square)
    {
        var cache = !square ? Cache : Theme.Current.IsLight ? SquareLight : SquareDark;
        if (cache.TryGetValue(icon, out var made)) return made;
        ImageSource result;
        try
        {
            result = Build(icon, square);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.COMException)
        {
            Log.Write($"Adaptive icon failed: {ex.Message}");
            result = icon;
        }
        cache.AddOrUpdate(icon, result);
        return result;
    }

    /// <summary>For pictures the shell gave as raw pixels (see <see cref="ShellImages"/>).</summary>
    public static BitmapSource ToBitmap(IconPixels pixels)
    {
        var bitmap = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, PixelFormats.Pbgra32, null, pixels.Pbgra, pixels.Width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static ImageSource Build(ImageSource icon, bool square)
    {
        var bitmap = Pixels(icon, out var width, out var height, out var pixels);
        var look = Analyse(pixels, width, height);
        // The Mac look: plain icons sit on white (light grey in the dark), like the Mac's own.
        if (square && !look.Plate) look = look with { Fill = Theme.Current.IsLight ? Color.FromRgb(0xFB, 0xFB, 0xFD) : Color.FromRgb(0x3A, 0x3A, 0x3E) };

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var centre = new Point(Size / 2.0, Size / 2.0);
            var fill = new SolidColorBrush(look.Fill);
            fill.Freeze();
            Geometry shape = square
                ? new RectangleGeometry(new Rect(Size * 0.04, Size * 0.04, Size * 0.92, Size * 0.92), Size * 0.21, Size * 0.21)
                : new EllipseGeometry(centre, Size / 2.0 - 0.5, Size / 2.0 - 0.5);
            if (square) dc.DrawGeometry(fill, null, shape);
            else dc.DrawEllipse(fill, null, centre, Size / 2.0, Size / 2.0);
            dc.PushClip(shape);
            // The icon's visible part (its transparent margin left out), scaled to fit the safe middle.
            var content = look.Bounds;
            // Android: the picture fills more of its circle (a small picture in a big circle looked
            // lost and blurred); a plain picture still stays whole inside the circle.
            var scale = square || look.Plate
                ? Size * (square ? look.Share : 0.88) / Math.Max(content.Width, content.Height)
                // A plain picture as big as the circle allows: its farthest visible pixel just inside the
                // edge (a round picture fills the circle, a square one fits with its corners inside).
                : Math.Min(Size * 0.45 / Math.Max(1, look.Reach), Size * 0.84 / Math.Max(content.Width, content.Height));
            var w = width * scale;
            var h = height * scale;
            var x = centre.X - (content.X + content.Width / 2) * scale;
            var y = centre.Y - (content.Y + content.Height / 2) * scale;
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            dc.DrawImage(bitmap, new Rect(x, y, w, h));
            dc.Pop();
            if (square)
            {
                // Glass: a soft light from the top and a thin bright rim.
                var shine = new LinearGradientBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), new Point(0.5, 0), new Point(0.5, 0.55));
                shine.Freeze();
                dc.DrawGeometry(shine, null, shape);
                var rim = new Pen(new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)), Size * 0.012);
                rim.Freeze();
                var edge = new Pen(new SolidColorBrush(Color.FromArgb(0x26, 0, 0, 0)), Size * 0.008);
                edge.Freeze();
                dc.DrawGeometry(null, edge, shape);
                dc.DrawGeometry(null, rim, new RectangleGeometry(new Rect(Size * 0.05, Size * 0.05, Size * 0.90, Size * 0.90), Size * 0.20, Size * 0.20));
            }
        }
        var target = new RenderTargetBitmap(Size, Size, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }

    /// <summary>The icon as BGRA pixels (premultiplied), rendering it first when it isn't a bitmap.</summary>
    private static BitmapSource Pixels(ImageSource icon, out int width, out int height, out byte[] pixels)
    {
        BitmapSource bitmap;
        if (icon is BitmapSource b) bitmap = b;
        else
        {
            var w = Math.Max(1, (int)Math.Ceiling(icon.Width));
            var h = Math.Max(1, (int)Math.Ceiling(icon.Height));
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) dc.DrawImage(icon, new Rect(0, 0, w, h));
            var rendered = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rendered.Render(visual);
            bitmap = rendered;
        }
        var converted = bitmap.Format == PixelFormats.Pbgra32 ? bitmap : new FormatConvertedBitmap(bitmap, PixelFormats.Pbgra32, null, 0);
        width = converted.PixelWidth;
        height = converted.PixelHeight;
        pixels = new byte[width * height * 4];
        converted.CopyPixels(pixels, width * 4, 0);
        return bitmap;
    }

    /// <param name="Reach">The farthest visible pixel's distance from the middle of the visible part.</param>
    private readonly record struct Look(Color Fill, Rect Bounds, double Share, bool Plate = false, double Reach = 0);

    /// <summary>Finds the icon's visible part, whether it stands on a plate, and the colour around it.</summary>
    private static Look Analyse(byte[] p, int width, int height)
    {
        // The visible part: everything not (almost) transparent.
        int left = width, top = height, right = -1, bottom = -1;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                if (p[(y * width + x) * 4 + 3] > 24)
                {
                    left = Math.Min(left, x); right = Math.Max(right, x);
                    top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                }
        if (right < 0) return new Look(Color.FromRgb(0xE6, 0xE6, 0xE6), new Rect(0, 0, width, height), 0.62);
        var bounds = new Rect(left, top, right - left + 1, bottom - top + 1);

        // A plate: the visible part's outline is opaque and of one colour.
        double r = 0, g = 0, b = 0;
        int count = 0, opaque = 0;
        var edge = new List<(byte R, byte G, byte B)>();
        void Sample(int x, int y)
        {
            var i = (y * width + x) * 4;
            count++;
            if (p[i + 3] < 230) return;
            opaque++;
            edge.Add((p[i + 2], p[i + 1], p[i]));
            r += p[i + 2]; g += p[i + 1]; b += p[i];
        }
        // Inset a little: plates usually have rounded corners, which are not part of the outline's colour.
        var inset = (int)Math.Round(Math.Min(bounds.Width, bounds.Height) * 0.18);
        for (var x = left + inset; x <= right - inset; x++) { Sample(x, top + 1 <= bottom ? top + 1 : top); Sample(x, bottom - 1 >= top ? bottom - 1 : bottom); }
        for (var y = top + inset; y <= bottom - inset; y++) { Sample(left + 1 <= right ? left + 1 : left, y); Sample(right - 1 >= left ? right - 1 : right, y); }
        if (count > 0 && opaque >= count * 0.9 && opaque > 0)
        {
            var mean = Color.FromRgb((byte)(r / opaque), (byte)(g / opaque), (byte)(b / opaque));
            var spread = edge.Average(c => Math.Abs(c.R - mean.R) + Math.Abs(c.G - mean.G) + Math.Abs(c.B - mean.B));
            var squareish = Math.Abs(bounds.Width - bounds.Height) <= Math.Max(bounds.Width, bounds.Height) * 0.12;
            if (spread < 36 && squareish)
                return new Look(mean, bounds, 0.80, Plate: true);
        }

        // No plate: a pale tint of the icon's main colour, weighted towards its most colourful pixels.
        double hx = 0, hy = 0, weight = 0;
        for (var i = 0; i < p.Length; i += 4)
        {
            var a = p[i + 3];
            if (a < 128) continue;
            var c = Color.FromRgb(Unpremultiply(p[i + 2], a), Unpremultiply(p[i + 1], a), Unpremultiply(p[i], a));
            var (h, s, l) = ToHsl(c);
            var w = s * (1 - Math.Abs(l - 0.5) * 1.6);
            if (w <= 0.05) continue;
            hx += Math.Cos(h * 2 * Math.PI) * w;
            hy += Math.Sin(h * 2 * Math.PI) * w;
            weight += w;
        }
        Color fill;
        if (weight < 1e-3 || Math.Sqrt(hx * hx + hy * hy) / weight < 0.25)
            fill = Color.FromRgb(0xEC, 0xEC, 0xEE); // a grey or many-coloured icon: neutral, like Android's white
        else
        {
            var hue = Math.Atan2(hy, hx) / (2 * Math.PI);
            if (hue < 0) hue += 1;
            fill = FromHsl(hue, 0.55, 0.90);
        }
        // How far the visible part reaches from its middle, measured on its solid pixels.
        double cx = bounds.X + bounds.Width / 2, cy = bounds.Y + bounds.Height / 2, reach = 0;
        for (var y = top; y <= bottom; y++)
            for (var x = left; x <= right; x++)
                if (p[(y * width + x) * 4 + 3] > 96)
                {
                    var dx = x + 0.5 - cx;
                    var dy = y + 0.5 - cy;
                    reach = Math.Max(reach, dx * dx + dy * dy);
                }
        return new Look(fill, bounds, 0.60, Reach: Math.Sqrt(reach));
    }

    private static byte Unpremultiply(byte value, byte alpha) => alpha == 0 ? (byte)0 : (byte)Math.Min(255, value * 255 / alpha);

    private static (double H, double S, double L) ToHsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2, h = 0, s = 0;
        if (max - min > 1e-6)
        {
            var d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            h /= 6;
        }
        return (h, s, l);
    }

    private static Color FromHsl(double h, double s, double l)
    {
        static double Channel(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }
        var q2 = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var p2 = 2 * l - q2;
        return Color.FromRgb(
            (byte)Math.Round(Channel(p2, q2, h + 1.0 / 3) * 255),
            (byte)Math.Round(Channel(p2, q2, h) * 255),
            (byte)Math.Round(Channel(p2, q2, h - 1.0 / 3) * 255));
    }
}

/// <summary>
/// In XAML: an app icon becomes a round adaptive icon in the Material look, and stays as it is in the
/// Windows 11 look.
/// </summary>
public sealed class AdaptiveIconConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ImageSource icon && Theme.Current.UsesDrawer ? AdaptiveIcons.Make(icon, square: Theme.Current.IsMac) : value;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
