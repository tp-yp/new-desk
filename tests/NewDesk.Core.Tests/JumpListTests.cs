using System.Buffers.Binary;
using System.Text;
using NewDesk.Core.JumpLists;
using OpenMcdf;
using Xunit;

namespace NewDesk.Core.Tests;

public class JumpListTests
{
    // File names that Windows uses for these AppIDs, as listed in published jump list ID tables.
    [Theory]
    [InlineData(@"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\notepad.exe", "9b9cdc69c1c24e2b")]
    [InlineData("Microsoft.Windows.Explorer", "f01b4d95cf55d32a")]
    [InlineData("Chrome", "5d696d521de238c3")]
    public void Hash_matches_windows_file_names(string appId, string expected) =>
        Assert.Equal(expected, AppIdHash.Of(appId));

    [Fact]
    public void Hash_ignores_case() =>
        Assert.Equal(AppIdHash.Of("chrome"), AppIdHash.Of("CHROME"));

    [Fact]
    public void Implicit_candidates_use_longest_known_folder_first_and_end_with_the_path()
    {
        var system = Guid.Parse("1AC14E77-02E7-4E5D-B744-2EB1AE5198B7");
        var windows = Guid.Parse("F38BF404-1D43-42F2-9305-67DE0B28FC23");
        var candidates = AppIdHash.ImplicitCandidates(@"C:\Windows\System32\notepad.exe",
            [(windows, @"C:\Windows"), (system, @"C:\Windows\System32\"), (Guid.NewGuid(), @"D:\Other")]);

        Assert.Equal(
            [@"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\notepad.exe", @"{F38BF404-1D43-42F2-9305-67DE0B28FC23}\System32\notepad.exe", @"C:\Windows\System32\notepad.exe"],
            candidates);
    }

    [Fact]
    public void Implicit_candidates_do_not_match_a_folder_that_only_shares_a_prefix()
    {
        var candidates = AppIdHash.ImplicitCandidates(@"C:\Program Files (x86)\App\app.exe", [(Guid.NewGuid(), @"C:\Program Files")]);
        Assert.Equal([@"C:\Program Files (x86)\App\app.exe"], candidates);
    }

    // ---- Shortcut measuring ----

    [Fact]
    public void Measures_a_shortcut_with_strings_and_extra_blocks()
    {
        var link = Link(arguments: "--new-window", extraBlocks: 2);
        var withTail = link.Concat(new byte[] { 1, 2, 3 }).ToArray();
        Assert.Equal(link.Length, ShellLinkSize.Measure(withTail));
    }

    [Fact]
    public void Rejects_a_cut_off_shortcut()
    {
        var link = Link(arguments: "--new-window", extraBlocks: 1);
        Assert.Null(ShellLinkSize.Measure(link.AsSpan(0, link.Length - 1)));
        Assert.Null(ShellLinkSize.Measure(new byte[10]));
    }

    // ---- Program's own jump list ----

    [Fact]
    public void Reads_custom_known_and_task_categories()
    {
        var data = CustomFile(
            Custom("Recently closed", Link("a"), Link("b")),
            Known(KnownCategory.Recent),
            Tasks(Link("--new-window"), Link("--incognito")));

        var categories = CustomDestinations.Parse(data);

        Assert.Equal(3, categories.Count);
        Assert.Equal(CategoryKind.Custom, categories[0].Kind);
        Assert.Equal("Recently closed", categories[0].Name);
        Assert.Equal(2, categories[0].Items.Count);
        Assert.Equal(Link("b"), categories[0].Items[1]);
        Assert.Equal(KnownCategory.Recent, categories[1].Known);
        Assert.Equal(CategoryKind.Tasks, categories[2].Kind);
        Assert.Equal(Link("--incognito"), categories[2].Items[1]);
    }

    [Fact]
    public void Keeps_categories_read_before_a_damaged_one()
    {
        var good = Tasks(Link("x"));
        var damaged = Tasks(Link("y"))[..^10];
        var categories = CustomDestinations.Parse(CustomFile(good, damaged));
        Assert.Single(categories);
    }

    [Fact]
    public void Empty_or_garbage_custom_file_gives_nothing()
    {
        Assert.Empty(CustomDestinations.Parse([]));
        Assert.Empty(CustomDestinations.Parse(Enumerable.Repeat((byte)0xFF, 64).ToArray()));
    }

    // ---- Windows' own recent/frequent/pinned list ----

    [Fact]
    public void Reads_destlist_entries_and_orders_them()
    {
        var old = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var data = DestList(
            (0x1, @"C:\a.txt", old, -1, 5f),
            (0xa, @"C:\b.txt", old.AddDays(2), -1, 1f),
            (0x1f, @"C:\pinned", old, 0, 0f));

        var entries = AutomaticDestinations.ParseDestList(data);

        Assert.Equal(["1", "a", "1f"], entries.Select(e => e.StreamName));
        Assert.Equal(@"C:\b.txt", entries[1].Path);
        Assert.Equal(old.AddDays(2), entries[1].LastAccessUtc);
        Assert.Equal([@"C:\pinned"], AutomaticDestinations.Pinned(entries).Select(e => e.Path));
        Assert.Equal([@"C:\b.txt", @"C:\a.txt"], AutomaticDestinations.Recent(entries).Select(e => e.Path));
        Assert.Equal([@"C:\a.txt", @"C:\b.txt"], AutomaticDestinations.Frequent(entries).Select(e => e.Path));
    }

    [Fact]
    public void Reads_shortcuts_from_the_compound_file()
    {
        var now = DateTime.UtcNow;
        using var file = new MemoryStream();
        using (var root = RootStorage.Create(file, OpenMcdf.Version.V3, StorageModeFlags.LeaveOpen))
        {
            using (var s = root.CreateStream("DestList")) s.Write(DestList((0xb, @"C:\doc.txt", now, -1, 1f), (0xc, @"C:\gone.txt", now, -1, 1f)));
            using (var s = root.CreateStream("b")) s.Write(Link("doc"));
        }
        file.Position = 0;

        var entries = AutomaticDestinations.Read(file);

        Assert.Equal(2, entries.Count);
        Assert.Equal(Link("doc"), entries[0].Link);
        Assert.Null(entries[1].Link);
    }

    // ---- Builders for test data ----

    private static byte[] Link(string arguments, int extraBlocks = 1)
    {
        var b = new List<byte>();
        var header = new byte[0x4C];
        BinaryPrimitives.WriteUInt32LittleEndian(header, 0x4C);
        ShellLinkSize.ShellLinkClsid.TryWriteBytes(header.AsSpan(4));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x14), 0x01 | 0x02 | 0x20 | 0x80); // ID list, link info, arguments, Unicode
        b.AddRange(header);
        b.AddRange(U16(4)); b.AddRange(new byte[] { 2, 0, 0, 0 }); // ID list: one empty terminator-ish item
        b.AddRange(U32(8)); b.AddRange(new byte[4]); // link info: size 8
        b.AddRange(U16((ushort)arguments.Length)); b.AddRange(Encoding.Unicode.GetBytes(arguments));
        for (var i = 0; i < extraBlocks; i++) { b.AddRange(U32(12)); b.AddRange(new byte[8]); }
        b.AddRange(U32(0));
        return b.ToArray();
    }

    private static byte[] CustomFile(params byte[][] categories) =>
        [.. U32(2), .. U32((uint)categories.Length), .. U32(0), .. categories.SelectMany(c => c), .. U32(0xBABFFBAB)];

    private static byte[] Custom(string name, params byte[][] links) =>
        [.. U32(0), .. U16((ushort)name.Length), .. Encoding.Unicode.GetBytes(name), .. Items(links), .. U32(0xBABFFBAB)];

    private static byte[] Known(KnownCategory id) => [.. U32(1), .. U32((uint)id), .. U32(0xBABFFBAB)];

    private static byte[] Tasks(params byte[][] links) => [.. U32(2), .. Items(links), .. U32(0xBABFFBAB)];

    private static byte[] Items(byte[][] links) =>
        [.. U32((uint)links.Length), .. links.SelectMany(l => ShellLinkSize.ShellLinkClsid.ToByteArray().Concat(l))];

    private static byte[] DestList(params (ulong Id, string Path, DateTime Accessed, int Pin, float Score)[] entries)
    {
        var b = new List<byte>();
        var header = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(header, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)entries.Length);
        b.AddRange(header);
        foreach (var e in entries)
        {
            var entry = new byte[0x82];
            BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(0x58), e.Id);
            BinaryPrimitives.WriteSingleLittleEndian(entry.AsSpan(0x60), e.Score);
            BinaryPrimitives.WriteInt64LittleEndian(entry.AsSpan(0x64), e.Accessed.ToFileTimeUtc());
            BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(0x6C), e.Pin);
            BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(0x80), (ushort)e.Path.Length);
            b.AddRange(entry);
            b.AddRange(Encoding.Unicode.GetBytes(e.Path));
            b.AddRange(new byte[4]);
        }
        return b.ToArray();
    }

    private static byte[] U16(ushort v) { var x = new byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(x, v); return x; }
    private static byte[] U32(uint v) { var x = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(x, v); return x; }
}
