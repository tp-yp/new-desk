using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Loads background pictures off the UI thread, sized for the screen, and keeps the last few in
/// memory so flipping between desktop pages is instant.
/// </summary>
internal sealed class WallpaperCache
{
    private const int Keep = 4;
    private readonly LinkedList<(string Key, ImageSource Image)> _recent = new();
    private readonly Dictionary<string, Task<ImageSource?>> _loading = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The picture if it is already loaded.</summary>
    public ImageSource? Cached(string path)
    {
        var key = Key(path);
        for (var node = _recent.First; node is not null; node = node.Next)
        {
            if (!string.Equals(node.Value.Key, key, StringComparison.OrdinalIgnoreCase)) continue;
            _recent.Remove(node);
            _recent.AddFirst(node);
            return node.Value.Image;
        }
        return null;
    }

    /// <summary>Loads the picture (call on the UI thread). Null when the file is missing or not a picture.</summary>
    public Task<ImageSource?> Load(string path, int screenWidth, int screenHeight)
    {
        if (Cached(path) is { } done) return Task.FromResult<ImageSource?>(done);
        var key = Key(path);
        if (_loading.TryGetValue(key, out var pending)) return pending;
        var task = Task.Run(() => Decode(path, screenWidth, screenHeight));
        _loading[key] = task;
        return task.ContinueWith(t =>
        {
            _loading.Remove(key);
            if (t.Result is { } image)
            {
                _recent.AddFirst((key, image));
                while (_recent.Count > Keep) _recent.RemoveLast();
            }
            return t.Result;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Forgets Windows' own picture (it was changed in Windows' settings).</summary>
    public void Clear() => _recent.Clear();

    /// <summary>A brush that lays the picture out like Windows' "Choose a fit" setting.</summary>
    public static Brush MakeBrush(ImageSource image, WallpaperFit fit)
    {
        var brush = new ImageBrush(image)
        {
            AlignmentX = AlignmentX.Center,
            AlignmentY = AlignmentY.Center,
            Stretch = fit switch
            {
                WallpaperFit.Fit => Stretch.Uniform,
                WallpaperFit.Stretch => Stretch.Fill,
                WallpaperFit.Center or WallpaperFit.Tile => Stretch.None,
                _ => Stretch.UniformToFill,
            },
        };
        if (fit == WallpaperFit.Tile)
        {
            brush.TileMode = TileMode.Tile;
            brush.ViewportUnits = BrushMappingMode.Absolute;
            brush.Viewport = new Rect(0, 0, image.Width, image.Height);
        }
        brush.Freeze();
        return brush;
    }

    public static WallpaperFit ParseFit(string fit) => Enum.TryParse<WallpaperFit>(fit, ignoreCase: true, out var value) ? value : WallpaperFit.Fill;

    // The file's time is part of the key, so a picture replaced under the same name is read again.
    private static string Key(string path)
    {
        try { return path + "|" + File.GetLastWriteTimeUtc(path).Ticks; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return path; }
    }

    private static ImageSource? Decode(string path, int screenWidth, int screenHeight)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            // Read the size first, so a huge photo is decoded only as large as the screen needs.
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            var scale = Math.Max((double)screenWidth / Math.Max(1, frame.PixelWidth), (double)screenHeight / Math.Max(1, frame.PixelHeight));
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            if (scale < 1 && screenWidth > 0) image.DecodePixelWidth = (int)Math.Ceiling(frame.PixelWidth * scale);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            Log.Write($"Desktop: could not load the picture {path}: {ex.Message}");
            return null;
        }
    }
}
