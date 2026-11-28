using System.Buffers.Binary;

namespace NewDesk.Core.JumpLists;

/// <summary>
/// Measures a serialized shortcut (the .lnk format, [MS-SHLLINK]) without interpreting it, so a
/// file holding several shortcuts back to back can be split. Returns null for anything that does not
/// look like a complete shortcut, so a damaged file is skipped instead of misread.
/// </summary>
public static class ShellLinkSize
{
    public static readonly Guid ShellLinkClsid = new("00021401-0000-0000-C000-000000000046");

    private const int HeaderSize = 0x4C;
    private const uint HasLinkTargetIdList = 0x01;
    private const uint HasLinkInfo = 0x02;
    private const uint IsUnicode = 0x80;
    // Name, relative path, working directory, arguments, icon location: one flag each, in file order.
    private static readonly uint[] StringFlags = [0x04, 0x08, 0x10, 0x20, 0x40];

    public static int? Measure(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(data) != HeaderSize) return null;
        if (new Guid(data.Slice(4, 16)) != ShellLinkClsid) return null;
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(data[0x14..]);
        var pos = HeaderSize;

        if ((flags & HasLinkTargetIdList) != 0)
        {
            if (!Fits(data, pos, 2)) return null;
            pos += 2 + BinaryPrimitives.ReadUInt16LittleEndian(data[pos..]);
        }
        if ((flags & HasLinkInfo) != 0)
        {
            if (!Fits(data, pos, 4)) return null;
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
            if (size < 4 || size > data.Length) return null;
            pos += (int)size;
        }
        var charSize = (flags & IsUnicode) != 0 ? 2 : 1;
        foreach (var flag in StringFlags)
        {
            if ((flags & flag) == 0) continue;
            if (!Fits(data, pos, 2)) return null;
            pos += 2 + BinaryPrimitives.ReadUInt16LittleEndian(data[pos..]) * charSize;
        }
        // Extra data blocks, each starting with its own size, ended by a block smaller than 4 bytes.
        while (true)
        {
            if (!Fits(data, pos, 4)) return null;
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
            if (size < 4) return pos + 4;
            if (size > data.Length - pos) return null;
            pos += (int)size;
        }
    }

    private static bool Fits(ReadOnlySpan<byte> data, int pos, int length) => pos >= 0 && pos <= data.Length - length;
}
