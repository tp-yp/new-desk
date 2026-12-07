using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// A desktop item's picture, with a repair for the bad pictures Windows' icon lists give some items
/// (often folders and shortcuts to folders whose icon has no large version): a small icon in the corner
/// of a big black or empty square. Those are asked again from Windows' image factory, which scales the
/// icon to the full size; if that fails too, the square is cut down to the icon itself.
/// Values: the picture (JumboIcon or ExtraLargeIcon), then the item's path.
/// </summary>
public sealed class DesktopIconConverter : IMultiValueConverter
{
    private static readonly ConditionalWeakTable<BitmapSource, ImageSource> Fixed = [];

    public object? Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Length == 0 || values[0] is not BitmapSource picture) return values.Length > 0 ? values[0] : null;
        var path = values.Length > 1 ? values[1] as string : null;
        if (Fixed.TryGetValue(picture, out var known)) return known;
        ImageSource result = picture;
        try
        {
            if (IsBroken(picture, out var content, out var blackSquare))
            {
                result = (path is { Length: > 0 } && ShellImages.Icon(path, Math.Max(48, picture.PixelWidth)) is { } pixels
                        && AdaptiveIcons.ToBitmap(pixels) is var fresh && !IsBroken(fresh, out _, out _)
                        ? fresh
                        : Crop(picture, content, blackSquare));
                Log.Write($"Desktop: repaired the picture of {path} ({picture.PixelWidth} px, content {content.Width}x{content.Height}).");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.COMException)
        {
            Log.Write($"Desktop: could not check the picture of {path}: {ex.Message}");
        }
        Fixed.AddOrUpdate(picture, result);
        return result;
    }

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) => [];

    /// <summary>
    /// A picture is broken when its visible part is a small piece in the top-left corner, or when it has
    /// no transparency at all and its corners are black (an icon pasted on a black square).
    /// </summary>
    private static bool IsBroken(BitmapSource picture, out Int32Rect content, out bool blackSquare)
    {
        blackSquare = false;
        var source = picture.Format == PixelFormats.Bgra32 || picture.Format == PixelFormats.Pbgra32
            ? picture : new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
        int w = source.PixelWidth, h = source.PixelHeight;
        content = new Int32Rect(0, 0, w, h);
        if (w < 32 || h < 32) return false;
        var p = new byte[w * h * 4];
        source.CopyPixels(p, w * 4, 0);

        static bool Dark(byte[] p, int i) => p[i + 3] > 200 && p[i] < 24 && p[i + 1] < 24 && p[i + 2] < 24;
        int left = w, top = h, right = -1, bottom = -1;
        var transparent = 0;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                if (p[i + 3] < 16) { transparent++; continue; }
                if (Dark(p, i)) continue;
                left = Math.Min(left, x); right = Math.Max(right, x);
                top = Math.Min(top, y); bottom = Math.Max(bottom, y);
            }
        if (right < 0) return false;
        content = new Int32Rect(left, top, right - left + 1, bottom - top + 1);

        var corner = (h - 1) * w * 4 + (w - 1) * 4;
        blackSquare = transparent == 0 && Dark(p, 0) && Dark(p, corner);
        // A small icon in the corner: everything visible lies in the top-left third.
        var inCorner = w >= 96 && right < w * 0.4 && bottom < h * 0.4;
        return blackSquare || inCorner;
    }

    /// <summary>The visible part only, on a transparent background (black around it is removed).</summary>
    private static BitmapSource Crop(BitmapSource picture, Int32Rect content, bool clearBlack)
    {
        var side = Math.Max(content.Width, content.Height);
        var x = Math.Max(0, content.X - (side - content.Width) / 2);
        var y = Math.Max(0, content.Y - (side - content.Height) / 2);
        side = Math.Min(side, Math.Min(picture.PixelWidth - x, picture.PixelHeight - y));
        var source = new FormatConvertedBitmap(new CroppedBitmap(picture, new Int32Rect(x, y, side, side)), PixelFormats.Bgra32, null, 0);
        var p = new byte[side * side * 4];
        source.CopyPixels(p, side * 4, 0);
        if (clearBlack)
            for (var i = 0; i < p.Length; i += 4)
                if (p[i] < 24 && p[i + 1] < 24 && p[i + 2] < 24) p[i + 3] = 0;
        var result = BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, p, side * 4);
        result.Freeze();
        return result;
    }
}
