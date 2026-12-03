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
    /// <summary>
    /// The Snipping Tool's screen snip (Win+Shift+S, and PrintScreen when Windows is set so), while NewDesk
    /// is the shell. Opening "ms-screenclip:" through the shell needs Explorer, so it is asked from Windows'
    /// app launcher first; the plain way and then the Snipping Tool itself come after.
    /// </summary>
    public static void Snip()
    {
        var uri = new Uri("ms-screenclip:");
        _ = TrySnip(uri);
    }

    private static async Task TrySnip(Uri uri)
    {
        try
        {
            if (await global::Windows.System.Launcher.LaunchUriAsync(uri)) return;
            Log.Write("Snip: Windows' app launcher declined ms-screenclip.");
        }
        catch (Exception ex)
        {
            Log.Write($"Snip: Windows' app launcher failed: {ex.Message}");
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.OriginalString) { UseShellExecute = true })?.Dispose();
            return;
        }
        catch (Exception ex)
        {
            Log.Write($"Snip: opening ms-screenclip failed: {ex.Message}");
        }
        // Last: the Snipping Tool's window, where "New" starts a snip.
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
        var left = (int)SystemParameters.VirtualScreenLeft;
        var top = (int)SystemParameters.VirtualScreenTop;
        // SystemParameters are in device-independent units; the capture needs pixels.
        var source = PresentationSource.FromVisual(Application.Current.MainWindow ?? Application.Current.Windows.OfType<Window>().FirstOrDefault()!);
        var scale = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        var x = (int)Math.Round(left * scale);
        var y = (int)Math.Round(top * scale);
        var width = (int)Math.Round(SystemParameters.VirtualScreenWidth * scale);
        var height = (int)Math.Round(SystemParameters.VirtualScreenHeight * scale);
        var handle = ScreenCapture.Capture(x, y, width, height);
        if (handle == 0)
        {
            Log.Write("Screenshot: the screen could not be captured.");
            return;
        }
        try
        {
            var image = Imaging.CreateBitmapSourceFromHBitmap(handle, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
            Directory.CreateDirectory(folder);
            var number = 1;
            string path;
            do path = Path.Combine(folder, string.Format(CultureInfo.InvariantCulture, "Screenshot ({0}).png", number++));
            while (File.Exists(path));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var stream = File.Create(path)) encoder.Save(stream);
            try { Clipboard.SetImage(image); }
            catch (System.Runtime.InteropServices.COMException) { }
            Log.Write($"Screenshot saved: {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
        {
            Log.Write($"Screenshot failed: {ex.Message}");
        }
        finally { ScreenCapture.Free(handle); }
    }
}
