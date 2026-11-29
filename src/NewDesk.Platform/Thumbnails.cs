using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>
/// Live window previews drawn by Windows' compositor (DWM) into a NewDesk window, the same way
/// Windows' taskbar shows them. Nothing is copied or saved: Windows draws the window directly.
/// </summary>
public static partial class Thumbnails
{
    private const uint DWM_TNP_RECTDESTINATION = 0x1, DWM_TNP_OPACITY = 0x4, DWM_TNP_VISIBLE = 0x8, DWM_TNP_SOURCECLIENTAREAONLY = 0x10;

    /// <summary>Starts drawing <paramref name="source"/> inside <paramref name="destination"/>; 0 if Windows refused.</summary>
    public static nint Register(nint destination, nint source)
    {
        var hr = DwmRegisterThumbnail(destination, source, out var thumbnail);
        if (hr != 0) Log.Write($"Thumbnail: Windows refused a preview of window {source} (0x{hr:X8}).");
        return hr == 0 ? thumbnail : 0;
    }

    /// <summary>The window's size in pixels as the preview sees it, or (0, 0).</summary>
    public static (int Width, int Height) SourceSize(nint thumbnail) =>
        thumbnail != 0 && DwmQueryThumbnailSourceSize(thumbnail, out var size) == 0 ? (size.X, size.Y) : (0, 0);

    /// <summary>Where in the destination window (client pixels) the preview is drawn.</summary>
    public static void Place(nint thumbnail, int left, int top, int right, int bottom)
    {
        if (thumbnail == 0) return;
        var props = new ThumbnailProperties
        {
            Flags = DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE | DWM_TNP_OPACITY | DWM_TNP_SOURCECLIENTAREAONLY,
            Destination = new Native.RECT { Left = left, Top = top, Right = right, Bottom = bottom },
            Opacity = 255,
            Visible = 1,
            SourceClientAreaOnly = 0,
        };
        DwmUpdateThumbnailProperties(thumbnail, ref props);
    }

    public static void Unregister(nint thumbnail)
    {
        if (thumbnail != 0) DwmUnregisterThumbnail(thumbnail);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThumbnailProperties
    {
        public uint Flags;
        public Native.RECT Destination;
        public Native.RECT Source;
        public byte Opacity;
        public int Visible;
        public int SourceClientAreaOnly;
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmUnregisterThumbnail(nint thumbnail);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmUpdateThumbnailProperties(nint thumbnail, ref ThumbnailProperties properties);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmQueryThumbnailSourceSize(nint thumbnail, out Native.POINT size);
}
