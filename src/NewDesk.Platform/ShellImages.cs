using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>A picture as rows of premultiplied BGRA pixels, top row first.</summary>
public sealed record IconPixels(int Width, int Height, byte[] Pbgra);

/// <summary>
/// Large, sharp icons through Windows' own image factory (the one Explorer uses for its big icon views),
/// instead of the 32-pixel icon that SHGetFileInfo gives. Read only; works for files, folders and
/// Apps-folder items ("shell:AppsFolder\…").
/// </summary>
public static class ShellImages
{
    /// <summary>The item's icon at about <paramref name="size"/> pixels, or null when Windows has none.</summary>
    public static IconPixels? Icon(string parsingName, int size)
    {
        object? obj = null;
        nint bitmap = 0;
        try
        {
            if (SHCreateItemFromParsingName(parsingName, 0, IidImageFactory, out obj) != 0 || obj is not IShellItemImageFactory factory) return null;
            if (factory.GetImage(new Size { Width = size, Height = size }, IconOnly, out bitmap) != 0 || bitmap == 0) return null;
            return Read(bitmap);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            return null;
        }
        finally
        {
            if (bitmap != 0) DeleteObject(bitmap);
            if (obj is not null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
        }
    }

    private static IconPixels? Read(nint bitmap)
    {
        var section = default(DibSection);
        if (GetObject(bitmap, Marshal.SizeOf<DibSection>(), ref section) == 0) return null;
        var bm = section.Bitmap;
        if (bm.BitsPixel != 32 || bm.Bits == 0 || bm.Width <= 0 || bm.Height <= 0) return null;
        var width = bm.Width;
        var height = bm.Height;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        // A positive height in the header means the rows are stored bottom row first.
        var bottomUp = section.Header.Height > 0;
        for (var row = 0; row < height; row++)
        {
            var source = bm.Bits + (bottomUp ? height - 1 - row : row) * bm.WidthBytes;
            Marshal.Copy(source, pixels, row * stride, stride);
        }
        // Old icons without an alpha channel come back fully transparent: make them opaque.
        var anyAlpha = false;
        for (var i = 3; i < pixels.Length && !anyAlpha; i += 4) anyAlpha = pixels[i] != 0;
        if (!anyAlpha)
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        return new IconPixels(width, height, pixels);
    }

    private const int IconOnly = 0x4; // SIIGBF_ICONONLY: the icon, never a thumbnail of the file's content
    private static readonly Guid IidImageFactory = new("BCC18B79-BA16-442F-80C4-8A59C30C463B");

    [StructLayout(LayoutKind.Sequential)]
    private struct Size
    {
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public ushort Planes;
        public ushort BitsPixel;
        public nint Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DibSection
    {
        public BitmapInfo Bitmap;
        public BitmapInfoHeader Header;
        public uint BitField0;
        public uint BitField1;
        public uint BitField2;
        public nint Section;
        public uint Offset;
    }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(Size size, int flags, out nint bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, [MarshalAs(UnmanagedType.Interface)] out object item);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(nint handle, int size, ref DibSection section);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint handle);
}
