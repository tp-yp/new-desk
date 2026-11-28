using System.Buffers.Binary;
using System.Text;

namespace NewDesk.Core.JumpLists;

public enum CategoryKind
{
    /// <summary>A list the program named itself, such as "Recently closed".</summary>
    Custom,
    /// <summary>A place for Windows' own Frequent or Recent list.</summary>
    Known,
    /// <summary>The program's tasks, such as "New window".</summary>
    Tasks,
}

public enum KnownCategory
{
    Frequent = 1,
    Recent = 2,
}

/// <summary>One section of a program's own jump list. Items are serialized shortcuts.</summary>
public sealed record CustomCategory(CategoryKind Kind, string? Name, KnownCategory? Known, IReadOnlyList<byte[]> Items);

/// <summary>
/// Reads a program's own jump list (the *.customDestinations-ms file Windows writes when a program
/// sets its jump list). The format is not documented by Microsoft; this follows the published
/// forensic descriptions and stops at the first thing it does not recognize, keeping what it read.
/// </summary>
public static class CustomDestinations
{
    private const uint CategoryFooter = 0xBABFFBAB;
    private const int MaxItems = 1000;

    public static IReadOnlyList<CustomCategory> Parse(ReadOnlySpan<byte> data)
    {
        var result = new List<CustomCategory>();
        if (data.Length < 12) return result;
        var count = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        var pos = 12;

        for (var c = 0; c < count && c < 100; c++)
        {
            if (!TryReadUInt32(data, ref pos, out var type)) break;
            CustomCategory? category = type switch
            {
                0 => ReadCustom(data, ref pos),
                1 => ReadKnown(data, ref pos),
                2 => ReadTasks(data, ref pos),
                _ => null,
            };
            if (category is null) break;
            result.Add(category);
            if (pos <= data.Length - 4 && BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]) == CategoryFooter) pos += 4;
        }
        return result;
    }

    private static CustomCategory? ReadCustom(ReadOnlySpan<byte> data, ref int pos)
    {
        if (pos > data.Length - 2) return null;
        var chars = BinaryPrimitives.ReadUInt16LittleEndian(data[pos..]);
        pos += 2;
        if (pos > data.Length - chars * 2) return null;
        var name = Encoding.Unicode.GetString(data.Slice(pos, chars * 2));
        pos += chars * 2;
        var items = ReadItems(data, ref pos);
        return items is null ? null : new CustomCategory(CategoryKind.Custom, name, null, items);
    }

    private static CustomCategory? ReadKnown(ReadOnlySpan<byte> data, ref int pos)
    {
        if (!TryReadUInt32(data, ref pos, out var id)) return null;
        return Enum.IsDefined((KnownCategory)id)
            ? new CustomCategory(CategoryKind.Known, null, (KnownCategory)id, [])
            : null;
    }

    private static CustomCategory? ReadTasks(ReadOnlySpan<byte> data, ref int pos)
    {
        var items = ReadItems(data, ref pos);
        return items is null ? null : new CustomCategory(CategoryKind.Tasks, null, null, items);
    }

    /// <summary>A count, then that many (class ID, shortcut) pairs. Only shortcuts can be measured.</summary>
    private static List<byte[]>? ReadItems(ReadOnlySpan<byte> data, ref int pos)
    {
        if (!TryReadUInt32(data, ref pos, out var count) || count > MaxItems) return null;
        var items = new List<byte[]>();
        for (var i = 0; i < count; i++)
        {
            if (pos > data.Length - 16 || new Guid(data.Slice(pos, 16)) != ShellLinkSize.ShellLinkClsid) return null;
            pos += 16;
            var size = ShellLinkSize.Measure(data[pos..]);
            if (size is null) return null;
            items.Add(data.Slice(pos, size.Value).ToArray());
            pos += size.Value;
        }
        return items;
    }

    private static bool TryReadUInt32(ReadOnlySpan<byte> data, ref int pos, out uint value)
    {
        value = 0;
        if (pos > data.Length - 4) return false;
        value = BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
        pos += 4;
        return true;
    }
}
