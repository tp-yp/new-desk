using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Pictures the user chose for programs (from a right-click on the taskbar or in Start) and for the Start
/// button. The picture is copied into NewDesk's own folder, so it stays when the original moves and goes
/// along with a settings backup. A program is known by several keys (its app ID, its program file, the
/// path it is opened by), so the same picture shows on the taskbar and in Start.
/// </summary>
internal static class CustomIcons
{
    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "icons");

    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised on the UI thread when a picture was chosen or taken away.</summary>
    public static event Action? Changed;

    public static string?[] KeysOf(PinnedApp pin) => [pin.AppUserModelId, pin.TargetPath, pin.LaunchPath];

    public static string?[] KeysOf(StartApp app) => [app.AppUserModelId, app.TargetPath, app.LaunchPath, app.Id];

    /// <summary>The user's picture for the first key that has one, or null.</summary>
    public static ImageSource? Find(params string?[] keys)
    {
        var icons = UiSettings.Current.AppIcons;
        if (icons.Count == 0) return null;
        foreach (var key in keys)
            if (!string.IsNullOrEmpty(key) && icons.TryGetValue(key, out var file))
                return Load(file);
        return null;
    }

    public static bool Has(params string?[] keys) =>
        keys.Any(k => !string.IsNullOrEmpty(k) && UiSettings.Current.AppIcons.ContainsKey(k));

    /// <summary>The Start button's own picture, or null for the look's drawing.</summary>
    public static ImageSource? StartPicture() =>
        UiSettings.Current.StartIcon is { Length: > 0 } file ? Load(file) : null;

    /// <summary>Asks for a picture and keeps it for these keys. Returns true when one was chosen.</summary>
    public static bool Choose(params string?[] keys)
    {
        if (Pick() is not { } file) return false;
        foreach (var key in keys.Where(k => !string.IsNullOrEmpty(k)))
            UiSettings.Current.AppIcons[key!] = file;
        Saved();
        return true;
    }

    public static void Reset(params string?[] keys)
    {
        foreach (var key in keys.Where(k => !string.IsNullOrEmpty(k)))
            UiSettings.Current.AppIcons.Remove(key!);
        Saved();
    }

    public static bool ChooseStart()
    {
        if (Pick() is not { } file) return false;
        UiSettings.Current.StartIcon = file;
        Saved();
        return true;
    }

    public static void ResetStart()
    {
        UiSettings.Current.StartIcon = null;
        Saved();
    }

    private static void Saved()
    {
        Cache.Clear();
        UiSettings.Save();
        Changed?.Invoke();
    }

    /// <summary>The file dialog; the picture is copied into NewDesk's folder. Null when cancelled or unreadable.</summary>
    private static string? Pick()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Strings.IconChoose,
            Filter = Strings.IconFilter + "|*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (dialog.ShowDialog() != true) return null;
        if (Read(dialog.FileName) is null)
        {
            MessageBox.Show(Strings.IconUnreadable, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        try
        {
            Directory.CreateDirectory(Folder);
            var copy = Path.Combine(Folder, Guid.NewGuid().ToString("N")[..12] + Path.GetExtension(dialog.FileName).ToLowerInvariant());
            File.Copy(dialog.FileName, copy);
            Log.Write($"Icons: {dialog.FileName} kept as {copy}.");
            return copy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Icons: could not keep {dialog.FileName}: {ex.Message}");
            return dialog.FileName;
        }
    }

    private static ImageSource? Load(string file)
    {
        if (Cache.TryGetValue(file, out var known)) return known;
        // Brought back from a backup made on another computer or user: the copy in NewDesk's own folder.
        var path = File.Exists(file) ? file : Path.Combine(Folder, Path.GetFileName(file));
        return Cache[file] = Read(path);
    }

    private static ImageSource? Read(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            // An .ico holds several sizes: the biggest.
            var frame = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
            BitmapSource image = frame;
            if (frame.PixelWidth > 256)
            {
                var scale = 256.0 / frame.PixelWidth;
                image = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
            }
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException
                                       or InvalidOperationException or FileFormatException or System.Runtime.InteropServices.COMException)
        {
            Log.Write($"Icons: could not read {file}: {ex.Message}");
            return null;
        }
    }
}
