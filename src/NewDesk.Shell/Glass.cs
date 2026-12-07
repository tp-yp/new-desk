using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// The Mac look's frosted glass, made by NewDesk itself: the part of the desktop picture behind a bar,
/// blurred, with a tint on top. It does not depend on Windows' blur (which stays a flat grey when
/// Windows' own transparency effects are off, or on some builds). The dock and the top bar sit at the
/// edges of the work area, where only the desktop is behind them, so the picture is what shows there.
/// </summary>
internal static class Glass
{
    /// <summary>How much smaller than the screen the picture is blurred at (it is blurred anyway).</summary>
    private const double Reduce = 4;
    private const double BlurRadius = 36;

    private static string? _path;
    private static WallpaperFit _fit = WallpaperFit.Fill;
    private static Brush? _override;
    private static ImageSource? _image;
    private static string? _imageKey;
    private static DateTime _stamp;
    private static readonly Dictionary<string, ImageSource> Strips = [];

    /// <summary>Raised when the picture behind the bars changed (the bars then take a new strip).</summary>
    public static event Action? Changed;

    /// <summary>NewDesk's desktop shows this picture (a page's own, or Windows'). Null: a plain colour.</summary>
    public static void UsePicture(string? path, WallpaperFit fit)
    {
        var stamp = Stamp(path);
        if (_override is null && string.Equals(path, _path, StringComparison.OrdinalIgnoreCase) && fit == _fit && stamp == _stamp) return;
        _stamp = stamp;
        _path = path;
        _fit = fit;
        _override = null;
        Forget();
    }

    /// <summary>Windows' own background changed, or NewDesk's desktop was turned off: follow Windows.</summary>
    public static void UseWindowsPicture() =>
        UsePicture(WindowsWallpaper.PicturePath(), WallpaperCache.ParseFit(WindowsWallpaper.Fit()));

    /// <summary>For the screenshots in CI: a known picture instead of the machine's.</summary>
    public static void UseBrush(Brush brush)
    {
        _override = brush;
        Forget();
    }

    private static void Forget()
    {
        _image = null;
        _imageKey = null;
        Strips.Clear();
        Changed?.Invoke();
    }

    /// <summary>
    /// The blurred desktop picture for one part of a screen (all in device-independent pixels), or null
    /// when there is nothing to draw it from. Strips are kept, so bars on the same screen share them.
    /// </summary>
    public static ImageSource? Strip(Size screen, Rect part)
    {
        if (screen.Width < 1 || screen.Height < 1 || part.Width < 1 || part.Height < 1) return null;
        var key = FormattableString.Invariant($"{screen.Width:0}x{screen.Height:0}:{part.X:0},{part.Y:0},{part.Width:0},{part.Height:0}");
        if (Strips.TryGetValue(key, out var made)) return made;
        if (Wallpaper(screen) is not { } fill) return null;
        try
        {
            // The whole screen's picture, a little larger than the screen so the blur has no faded edge,
            // moved so that only the part behind the bar is inside the canvas.
            var margin = BlurRadius * 2;
            var picture = new Rectangle
            {
                Width = screen.Width,
                Height = screen.Height,
                Fill = fill,
            };
            var bleed = new Border
            {
                Padding = new Thickness(margin),
                Background = EdgeColour(),
                Child = picture,
                Effect = new BlurEffect { Radius = BlurRadius, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance },
            };
            var canvas = new Canvas { Width = part.Width, Height = part.Height, ClipToBounds = true };
            Canvas.SetLeft(bleed, -margin - part.X);
            Canvas.SetTop(bleed, -margin - part.Y);
            canvas.Children.Add(bleed);
            canvas.Measure(part.Size);
            canvas.Arrange(new Rect(part.Size));
            canvas.UpdateLayout();
            var bitmap = new RenderTargetBitmap(
                Math.Max(1, (int)Math.Ceiling(part.Width / Reduce)), Math.Max(1, (int)Math.Ceiling(part.Height / Reduce)),
                96 / Reduce, 96 / Reduce, PixelFormats.Pbgra32);
            bitmap.Render(canvas);
            bitmap.Freeze();
            if (Strips.Count > 16) Strips.Clear();
            Strips[key] = bitmap;
            return bitmap;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OutOfMemoryException or System.Runtime.InteropServices.COMException)
        {
            Log.Write($"Glass: could not make the blurred background: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// The blurred desktop picture exactly behind <paramref name="element"/>, as a brush to fill it with.
    /// <paramref name="screen"/> is the element's screen in pixels; <paramref name="scale"/> its scaling.
    /// </summary>
    public static Brush? BehindElement(FrameworkElement element, Rect screen, double scale)
    {
        if (element.ActualWidth < 1 || element.ActualHeight < 1 || PresentationSource.FromVisual(element) is null) return null;
        // Both corners, so the place is right whichever way the window's text runs.
        var a = element.PointToScreen(new Point(0, 0));
        var b = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
        var part = new Rect((Math.Min(a.X, b.X) - screen.Left) / scale, (Math.Min(a.Y, b.Y) - screen.Top) / scale,
            Math.Round(element.ActualWidth), Math.Round(element.ActualHeight));
        if (Strip(new Size(screen.Width / scale, screen.Height / scale), part) is not { } strip) return null;
        var brush = new ImageBrush(strip) { Stretch = Stretch.Fill };
        if (element.FlowDirection == FlowDirection.RightToLeft) brush.RelativeTransform = new ScaleTransform(-1, 1, 0.5, 0.5);
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// Frosted glass for a pop-up (Start, a panel): a picture of what is on the screen behind it, taken
    /// just before it shows, blurred, with the look's tint over it. <paramref name="pixels"/> is where the
    /// pop-up will be; <paramref name="size"/> its size in device-independent pixels. Null if it failed.
    /// </summary>
    public static Brush? Frosted(Platform.Popups.PixelRect pixels, Size size, Brush tint, bool mirrored = false)
    {
        if (pixels.Width <= 0 || pixels.Height <= 0 || size.Width < 1 || size.Height < 1) return null;
        var handle = Platform.ScreenCapture.Capture(pixels.Left, pixels.Top, pixels.Width, pixels.Height);
        if (handle == 0) return null;
        try
        {
            var shot = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(handle, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            shot.Freeze();
            // A little larger than the pop-up, so the blur has no faded edge.
            var margin = BlurRadius;
            var picture = new Rectangle
            {
                Width = size.Width + 2 * margin,
                Height = size.Height + 2 * margin,
                Fill = new ImageBrush(shot) { Stretch = Stretch.Fill },
                Effect = new BlurEffect { Radius = BlurRadius, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance },
            };
            var canvas = new Canvas { Width = size.Width, Height = size.Height, ClipToBounds = true };
            Canvas.SetLeft(picture, -margin);
            Canvas.SetTop(picture, -margin);
            canvas.Children.Add(picture);
            canvas.Measure(size);
            canvas.Arrange(new Rect(size));
            canvas.UpdateLayout();
            var bitmap = new RenderTargetBitmap(
                Math.Max(1, (int)Math.Ceiling(size.Width / Reduce)), Math.Max(1, (int)Math.Ceiling(size.Height / Reduce)),
                96 / Reduce, 96 / Reduce, PixelFormats.Pbgra32);
            bitmap.Render(canvas);
            bitmap.Freeze();
            var layers = new DrawingGroup();
            layers.Children.Add(new ImageDrawing(bitmap, new Rect(size)));
            layers.Children.Add(new GeometryDrawing(tint, null, new RectangleGeometry(new Rect(size))));
            layers.Freeze();
            var brush = new DrawingBrush(layers) { Stretch = Stretch.Fill };
            // A right-to-left window draws its background mirrored: mirror the picture back, so it matches what is behind.
            if (mirrored) brush.RelativeTransform = new ScaleTransform(-1, 1, 0.5, 0.5);
            brush.Freeze();
            return brush;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OutOfMemoryException or System.Runtime.InteropServices.COMException)
        {
            Log.Write($"Glass: could not make the pop-up's glass: {ex.Message}");
            return null;
        }
        finally { Platform.ScreenCapture.Free(handle); }
    }

    /// <summary>The colour around a picture that does not fill the screen (Windows' background colour).</summary>
    private static Brush EdgeColour()
    {
        var rgb = WindowsWallpaper.Color();
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    private static Brush? Wallpaper(Size screen)
    {
        if (_override is not null) return _override;
        if (_imageKey is null && _path is null && _image is null) UseWindowsPictureQuietly();
        if (_path is null || !File.Exists(_path)) return EdgeColour();
        if (_image is null || _imageKey != _path)
        {
            // Centred and tiled pictures keep their own size; the others are scaled anyway.
            _image = Decode(_path, _fit is WallpaperFit.Center or WallpaperFit.Tile ? 0 : (int)(screen.Width / 2));
            _imageKey = _path;
        }
        return _image is null ? EdgeColour() : WallpaperCache.MakeBrush(_image, _fit);
    }

    /// <summary>When the picture file last changed (Windows keeps changing pictures under one name).</summary>
    private static DateTime Stamp(string? path)
    {
        try { return path is null ? default : File.GetLastWriteTimeUtc(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return default; }
    }

    private static void UseWindowsPictureQuietly()
    {
        _path = WindowsWallpaper.PicturePath();
        _stamp = Stamp(_path);
        _fit = WallpaperCache.ParseFit(WindowsWallpaper.Fit());
    }

    /// <summary>The picture, decoded small: it is blurred, so a quarter of the screen's size is plenty.</summary>
    private static BitmapImage? Decode(string path, int width)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            if (width > 0) image.DecodePixelWidth = width;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Log.Write($"Glass: could not read the desktop picture {path}: {ex.Message}");
            return null;
        }
    }
}
