using System.Text;

namespace NewDesk.Core.JumpLists;

/// <summary>
/// Windows stores each program's jump list in files named after a hash of the program's
/// AppUserModelID: a CRC-64 (polynomial 0x92C64265D32139A4, reflected, initial value all ones,
/// no final XOR) of the upper-cased ID in UTF-16. Checked against IDs whose file names are well
/// known (Notepad, File Explorer, Chrome).
/// </summary>
public static class AppIdHash
{
    private const ulong Polynomial = 0x92C64265D32139A4;
    private static readonly ulong[] Table = BuildTable();

    private static ulong[] BuildTable()
    {
        var table = new ulong[256];
        for (ulong i = 0; i < 256; i++)
        {
            var c = i;
            for (var bit = 0; bit < 8; bit++)
                c = (c & 1) != 0 ? (c >> 1) ^ Polynomial : c >> 1;
            table[i] = c;
        }
        return table;
    }

    /// <summary>The 16 lower-case hex digits Windows uses as the jump list file name.</summary>
    public static string Of(string appId)
    {
        var crc = ulong.MaxValue;
        foreach (var b in Encoding.Unicode.GetBytes(appId.ToUpperInvariant()))
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The AppIDs Windows may have given a program that does not name its own: its path, with the
    /// longest matching known folder written as that folder's ID (for example
    /// "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\notepad.exe"). Several candidates are returned, most
    /// likely first, because which known folder Windows picks is not documented; the caller uses the
    /// first one that has a jump list.
    /// </summary>
    public static IReadOnlyList<string> ImplicitCandidates(string exePath, IEnumerable<(Guid Id, string Path)> knownFolders)
    {
        var result = new List<string>();
        foreach (var (id, folder) in knownFolders
                     .Where(f => !string.IsNullOrEmpty(f.Path))
                     .OrderByDescending(f => f.Path.TrimEnd('\\').Length))
        {
            var prefix = folder.TrimEnd('\\') + "\\";
            if (!exePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var candidate = "{" + id.ToString().ToUpperInvariant() + "}\\" + exePath[prefix.Length..];
            if (!result.Contains(candidate, StringComparer.OrdinalIgnoreCase)) result.Add(candidate);
        }
        result.Add(exePath);
        return result;
    }
}
