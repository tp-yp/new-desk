namespace NewDesk.Core;

/// <summary>A rectangle in screen pixels.</summary>
public readonly record struct PixelBox(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public int CenterX => Left + Width / 2;
    public int CenterY => Top + Height / 2;
    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

/// <summary>
/// Windows does not resize windows that are already maximized when the work area changes (only new ones
/// fill the new area). NewDesk moves them itself: a maximized window sticks out of the work area by its
/// invisible frame on each side, and keeps sticking out by the same amount around the new area.
/// </summary>
public static class MaximizedFit
{
    /// <summary>Where a window maximized in <paramref name="oldArea"/> belongs in <paramref name="newArea"/>, or null if it was not filling the old area.</summary>
    public static PixelBox? Refit(PixelBox window, PixelBox oldArea, PixelBox newArea)
    {
        int left = oldArea.Left - window.Left, top = oldArea.Top - window.Top;
        int right = window.Right - oldArea.Right, bottom = window.Bottom - oldArea.Bottom;
        // A maximized window's frame overhang is small (0 to about 16 pixels) and the same on each side.
        static bool Frame(int overhang) => overhang is >= 0 and <= 24;
        if (!Frame(left) || !Frame(top) || !Frame(right) || !Frame(bottom)) return null;
        var fitted = new PixelBox(newArea.Left - left, newArea.Top - top, newArea.Right + right, newArea.Bottom + bottom);
        return fitted == window ? null : fitted;
    }
}
