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
        // Hebrew: Windows' own recognition has none, so NewDesk's own (Tesseract, shipped with NewDesk) reads it.
        if (await Task.Run(() => ReadWithTesseract(picture)) is { } own) return own;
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

    private static readonly string DataFolder = System.IO.Path.Combine(AppContext.BaseDirectory, "tessdata");
    private static bool _tesseractFailed;

    /// <summary>Hebrew and English with Tesseract; null when its data or its native parts are missing.</summary>
    private static string? ReadWithTesseract(BitmapSource picture)
    {
        if (_tesseractFailed || !System.IO.File.Exists(System.IO.Path.Combine(DataFolder, "heb.traineddata"))) return null;
        try
        {
            // Small pictures a little bigger; Tesseract reads best around 30-pixel letters.
            var source = picture;
            var shortest = Math.Min(picture.PixelWidth, picture.PixelHeight);
            if (shortest < 400)
            {
                var factor = Math.Min(3.0, 400.0 / Math.Max(1, shortest));
                source = new TransformedBitmap(picture, new ScaleTransform(factor, factor));
            }
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
            using var memory = new System.IO.MemoryStream();
            encoder.Save(memory);
            var languages = System.IO.File.Exists(System.IO.Path.Combine(DataFolder, "eng.traineddata")) ? "heb+eng" : "heb";
            using var engine = new Tesseract.TesseractEngine(DataFolder, languages, Tesseract.EngineMode.LstmOnly);
            using var image = Tesseract.Pix.LoadFromMemory(memory.ToArray());
            using var page = engine.Process(image, Tesseract.PageSegMode.Auto);
            var text = page.GetText() ?? "";
            // Tesseract ends paragraphs with blank lines; keep the lines, drop the extra space.
            var lines = text.Replace("\r", "").Split('\n').Select(l => l.TrimEnd()).ToList();
            while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
            return string.Join(Environment.NewLine, lines).Trim();
        }
        catch (Exception ex)
        {
            // Missing native parts (an ARM computer, no Visual C++ runtime): Windows' own recognition from now on.
            _tesseractFailed = true;
            Log.Write($"Text recognition (Hebrew) failed: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>A paragraph of text found in a picture: where it is (in the picture's pixels) and what it says.</summary>
    public sealed record Area(System.Windows.Int32Rect Box, string Text, int Lines);

    /// <summary>
    /// The paragraphs in a picture with where each one is, for showing a translation in place of the original.
    /// Null when NewDesk's own text recognition (Tesseract) is not available here.
    /// </summary>
    public static Task<List<Area>?> ReadAreasAsync(BitmapSource picture) => Task.Run(() => ReadAreasWithTesseract(picture));

    private static List<Area>? ReadAreasWithTesseract(BitmapSource picture)
    {
        if (_tesseractFailed || !System.IO.File.Exists(System.IO.Path.Combine(DataFolder, "heb.traineddata"))) return null;
        try
        {
            var factor = 1.0;
            var source = picture;
            var shortest = Math.Min(picture.PixelWidth, picture.PixelHeight);
            if (shortest < 400)
            {
                factor = Math.Min(3.0, 400.0 / Math.Max(1, shortest));
                source = new TransformedBitmap(picture, new ScaleTransform(factor, factor));
            }
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
            using var memory = new System.IO.MemoryStream();
            encoder.Save(memory);
            var languages = System.IO.File.Exists(System.IO.Path.Combine(DataFolder, "eng.traineddata")) ? "heb+eng" : "heb";
            using var engine = new Tesseract.TesseractEngine(DataFolder, languages, Tesseract.EngineMode.LstmOnly);
            using var image = Tesseract.Pix.LoadFromMemory(memory.ToArray());
            using var page = engine.Process(image, Tesseract.PageSegMode.Auto);
            var areas = new List<Area>();
            using var iterator = page.GetIterator();
            iterator.Begin();
            do
            {
                var text = (iterator.GetText(Tesseract.PageIteratorLevel.Para) ?? "").Replace("\r", "").Trim();
                if (text.Length == 0 || !iterator.TryGetBoundingBox(Tesseract.PageIteratorLevel.Para, out var box)) continue;
                var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
                var x = (int)Math.Floor(box.X1 / factor);
                var y = (int)Math.Floor(box.Y1 / factor);
                var w = Math.Min((int)Math.Ceiling(box.Width / factor), picture.PixelWidth - x);
                var h = Math.Min((int)Math.Ceiling(box.Height / factor), picture.PixelHeight - y);
                if (w > 2 && h > 2) areas.Add(new Area(new System.Windows.Int32Rect(x, y, w, h), text, Math.Max(1, lines)));
            }
            while (iterator.Next(Tesseract.PageIteratorLevel.Para));
            return areas;
        }
        catch (Exception ex)
        {
            _tesseractFailed = true;
            Log.Write($"Text recognition with positions failed: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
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
