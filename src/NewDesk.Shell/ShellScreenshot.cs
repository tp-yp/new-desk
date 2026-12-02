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
