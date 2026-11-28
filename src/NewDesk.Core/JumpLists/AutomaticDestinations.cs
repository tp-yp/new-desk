using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OpenMcdf;

namespace NewDesk.Core.JumpLists;

/// <summary>One item Windows remembers for a program: a file or folder it opened.</summary>
/// <param name="PinOrder">Position among pinned items, or null if not pinned.</param>
/// <param name="Score">Windows' frequency score; higher is used more.</param>
public sealed record DestListEntry(string StreamName, string Path, DateTime LastAccessUtc, int? PinOrder, float Score, byte[]? Link);

/// <summary>
/// Reads the list Windows keeps for each program by itself (the *.automaticDestinations-ms file):
/// recent, frequent and pinned items. The file is a compound file holding a "DestList" stream (the
/// index) and one shortcut stream per item. Not documented by Microsoft; this follows the published
/// forensic descriptions, for the Windows 7 layout (version 1) and the Windows 10 and 11 one (3, 4).
/// </summary>
public static class AutomaticDestinations
{
    public static IReadOnlyList<DestListEntry> Read(Stream file)
    {
        using var root = RootStorage.Open(file, StorageModeFlags.LeaveOpen);
        if (!root.TryGetEntryInfo("DestList", out _)) return [];
        var entries = ParseDestList(ReadAll(root.OpenStream("DestList")));
        return entries
            .Select(e => e with { Link = root.TryGetEntryInfo(e.StreamName, out _) ? ReadAll(root.OpenStream(e.StreamName)) : null })
            .ToList();
    }

    private static byte[] ReadAll(Stream stream)
    {
        using (stream)
        {
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }
    }

    public static IReadOnlyList<DestListEntry> ParseDestList(ReadOnlySpan<byte> data)
    {
        var result = new List<DestListEntry>();
        if (data.Length < 32) return result;
        var version = BinaryPrimitives.ReadUInt32LittleEndian(data);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        // Fixed part of an entry, and where the path length sits in it.
        var (fixedSize, trailer) = version switch
        {
            1 => (0x72, 0),
            >= 3 and <= 10 => (0x82, 4),
            _ => (0, 0),
        };
        if (fixedSize == 0) return result;

        var pos = 32;
        for (var i = 0; i < count && i < 10_000; i++)
        {
            if (pos > data.Length - fixedSize) break;
            var entry = data.Slice(pos, fixedSize);
            var id = BinaryPrimitives.ReadUInt64LittleEndian(entry[0x58..]);
            var score = BinaryPrimitives.ReadSingleLittleEndian(entry[0x60..]);
            var fileTime = BinaryPrimitives.ReadInt64LittleEndian(entry[0x64..]);
            var pin = BinaryPrimitives.ReadInt32LittleEndian(entry[0x6C..]);
            var chars = BinaryPrimitives.ReadUInt16LittleEndian(entry[(fixedSize - 2)..]);
            pos += fixedSize;
            if (pos > data.Length - chars * 2 - trailer) break;
            var path = Encoding.Unicode.GetString(data.Slice(pos, chars * 2));
            pos += chars * 2 + trailer;

            var accessed = fileTime > 0 && fileTime < DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTimeUtc(fileTime) : DateTime.MinValue;
            result.Add(new DestListEntry(
                id.ToString("x", CultureInfo.InvariantCulture), path, accessed, pin >= 0 ? pin : null, float.IsFinite(score) ? score : 0, null));
        }
        return result;
    }

    public static IEnumerable<DestListEntry> Pinned(IEnumerable<DestListEntry> entries) =>
        entries.Where(e => e.PinOrder is not null).OrderBy(e => e.PinOrder);

    public static IEnumerable<DestListEntry> Recent(IEnumerable<DestListEntry> entries) =>
        entries.Where(e => e.PinOrder is null).OrderByDescending(e => e.LastAccessUtc);

    public static IEnumerable<DestListEntry> Frequent(IEnumerable<DestListEntry> entries) =>
        entries.Where(e => e.PinOrder is null).OrderByDescending(e => e.Score).ThenByDescending(e => e.LastAccessUtc);
}
