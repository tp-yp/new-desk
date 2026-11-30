using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>A picture of part of the screen (what is behind a pop-up before it shows), as a GDI bitmap.</summary>
public static partial class ScreenCapture
{
    /// <summary>The bitmap's handle (the caller frees it with <see cref="Free"/>), or 0.</summary>
    public static nint Capture(int x, int y, int width, int height)
    {
        if (width <= 0 || height <= 0) return 0;
        var screen = GetDC(0);
        if (screen == 0) return 0;
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        try
        {
            var old = SelectObject(memory, bitmap);
            const uint SRCCOPY = 0x00CC0020;
            var ok = BitBlt(memory, 0, 0, width, height, screen, x, y, SRCCOPY);
            SelectObject(memory, old);
            if (ok) return bitmap;
            DeleteObject(bitmap);
            return 0;
        }
        finally
        {
            DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    public static void Free(nint bitmap)
    {
        if (bitmap != 0) DeleteObject(bitmap);
    }

    [LibraryImport("user32.dll")] private static partial nint GetDC(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint hwnd, nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleBitmap(nint dc, int width, int height);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool BitBlt(nint dest, int x, int y, int w, int h, nint src, int sx, int sy, uint rop);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
}
