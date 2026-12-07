using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Win+PrintScreen while NewDesk is the shell (Explorer answers it otherwise): a picture of all the screens,
/// saved to Pictures\Screenshots as "Screenshot (N).png" and put on the clipboard, as Windows does.
/// </summary>
internal static class ShellScreenshot
{
    /// <summary>Windows' own screen snip (the Snipping Tool), through Windows' app launcher (works without Explorer).</summary>
    public static async void WindowsSnip()
    {
        try
        {
            if (await global::Windows.System.Launcher.LaunchUriAsync(new Uri("ms-screenclip:"))) return;
            Log.Write("Snip: Windows declined ms-screenclip.");
        }
        catch (Exception ex)
        {
            Log.Write($"Snip: Windows' snip could not open: {ex.Message}");
        }
        AppActivation.Start("Microsoft.ScreenSketch_8wekyb3d8bbwe!App");
    }

    /// <summary>Whether Windows is set to open the screen snip on PrintScreen (on unless turned off).</summary>
    public static bool PrintScreenOpensSnip()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Keyboard");
            return key?.GetValue("PrintScreenKeyForSnippingEnabled") is not int value || value != 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }

    public static void FullScreen()
    {
        if (CaptureScreens(out _) is not { } image) return;
        if (Save(image) is { } path)
        {
            try { Clipboard.SetImage(image); }
            catch (System.Runtime.InteropServices.COMException) { }
            Log.Write($"Screenshot saved: {path}");
        }
    }

    /// <summary>The DPI scale of the main screen (device pixels per WPF unit).</summary>
    public static double Scale()
    {
        var window = Application.Current.MainWindow ?? Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsLoaded);
        var source = window is null ? null : PresentationSource.FromVisual(window);
        return source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
    }

    /// <summary>A picture of all the screens, and where they are in WPF units. Null when it could not be taken.</summary>
    public static BitmapSource? CaptureScreens(out Rect area)
    {
        area = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        // SystemParameters are in device-independent units; the capture needs pixels.
        var scale = Scale();
        var handle = ScreenCapture.Capture((int)Math.Round(area.Left * scale), (int)Math.Round(area.Top * scale),
            (int)Math.Round(area.Width * scale), (int)Math.Round(area.Height * scale));
        if (handle == 0)
        {
            Log.Write("Screenshot: the screen could not be captured.");
            return null;
        }
        try
        {
            var image = Imaging.CreateBitmapSourceFromHBitmap(handle, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ArgumentException)
        {
            Log.Write($"Screenshot failed: {ex.Message}");
            return null;
        }
        finally { ScreenCapture.Free(handle); }
    }

    /// <summary>Saves a picture to Pictures\Screenshots as "Screenshot (N).png", as Windows does. The path, or null.</summary>
    public static string? Save(BitmapSource image)
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
            Directory.CreateDirectory(folder);
            var number = 1;
            string path;
            do path = Path.Combine(folder, string.Format(CultureInfo.InvariantCulture, "Screenshot ({0}).png", number++));
            while (File.Exists(path));
            SavePng(image, path);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
        {
            Log.Write($"Screenshot could not be saved: {ex.Message}");
            return null;
        }
    }

    public static void SavePng(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
