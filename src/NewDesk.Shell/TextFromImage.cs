using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Reads the text in a picture with Windows' own text recognition (Windows.Media.Ocr: on the computer, no
/// internet). Which languages it reads depends on the language packs installed in Windows.
/// </summary>
internal static class TextFromImage
{
    /// <summary>The languages Windows can read on this computer, as names for the user.</summary>
    public static IReadOnlyList<string> Languages()
    {
        try { return [.. OcrEngine.AvailableRecognizerLanguages.Select(l => l.NativeName)]; }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException) { return []; }
    }

    /// <summary>
    /// The text, line by line. Null when Windows has no text recognition for any installed language.
    /// Hebrew is preferred when Windows can read it (it reads English letters too).
    /// </summary>
    public static async Task<string?> ReadAsync(BitmapSource picture)
    {
        var engine = Engine();
        if (engine is null) return null;

        // Small pictures are read better a little bigger.
        var source = picture;
        var shortest = Math.Min(picture.PixelWidth, picture.PixelHeight);
        if (shortest < 300)
        {
            var factor = Math.Min(3.0, 300.0 / Math.Max(1, shortest));
            source = new TransformedBitmap(picture, new ScaleTransform(factor, factor));
        }
        var max = (int)OcrEngine.MaxImageDimension;
        if (source.PixelWidth > max || source.PixelHeight > max)
        {
            var factor = Math.Min((double)max / source.PixelWidth, (double)max / source.PixelHeight);
            source = new TransformedBitmap(source, new ScaleTransform(factor, factor));
        }
        var bgra = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int width = bgra.PixelWidth, height = bgra.PixelHeight;
        var pixels = new byte[width * height * 4];
        bgra.CopyPixels(pixels, width * 4, 0);

        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied);
        var result = await engine.RecognizeAsync(bitmap);
        return string.Join(Environment.NewLine, result.Lines.Select(l => l.Text)).Trim();
    }

    private static OcrEngine? Engine()
    {
        try
        {
            var hebrew = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(l => l.LanguageTag.StartsWith("he", StringComparison.OrdinalIgnoreCase));
            if (hebrew is not null && OcrEngine.TryCreateFromLanguage(hebrew) is { } engine) return engine;
            return OcrEngine.TryCreateFromUserProfileLanguages()
                ?? (OcrEngine.AvailableRecognizerLanguages.FirstOrDefault() is Language any ? OcrEngine.TryCreateFromLanguage(any) : null);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Log.Write($"Text recognition is not available: {ex.Message}");
            return null;
        }
    }
}
