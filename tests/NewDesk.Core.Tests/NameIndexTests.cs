using Xunit;

namespace NewDesk.Core.Tests;

public class NameIndexTests
{
    private static readonly char S = Path.DirectorySeparatorChar;

    private static (NameIndex Index, int Root, int Docs, int Budget) Sample()
    {
        var index = new NameIndex();
        var root = index.AddRoot($"{S}r");
        var docs = index.Add(root, "Documents", folder: true, 0, DateTime.UnixEpoch);
        var budget = index.Add(docs, "Budget 2026.xlsx", folder: false, 1200, DateTime.UnixEpoch.AddDays(2));
        index.Add(docs, "budget.txt", folder: false, 50, DateTime.UnixEpoch.AddDays(1));
        index.Add(docs, "תקציב משפחה.pdf", folder: false, 900, DateTime.UnixEpoch);
        var pics = index.Add(root, "Pictures", folder: true, 0, DateTime.UnixEpoch);
        index.Add(pics, "budget-chart.png", folder: false, 3000, DateTime.UnixEpoch);
        return (index, root, docs, budget);
    }

    [Fact]
    public void Every_word_must_be_in_the_name_in_any_case()
    {
        var (index, _, _, _) = Sample();
        Assert.Equal(3, index.Search("BUDGET", 10).Total);
        Assert.Equal(["Budget 2026.xlsx"], index.Search("budget 2026", 10).Hits.Select(h => h.Name));
        Assert.Equal(["תקציב משפחה.pdf"], index.Search("משפחה", 10).Hits.Select(h => h.Name));
    }

    [Fact]
    public void The_closest_names_come_first()
    {
        var (index, _, _, _) = Sample();
        var names = index.Search("budget", 10).Hits.Select(h => h.Name).ToList();
        Assert.Equal("budget.txt", names[0]);
    }

    [Fact]
    public void Types_wildcards_paths_and_kinds_narrow_the_search()
    {
        var (index, _, _, _) = Sample();
        Assert.Equal(["budget-chart.png"], index.Search("ext:png;jpg", 10).Hits.Select(h => h.Name));
        Assert.Equal(["budget.txt"], index.Search("*.txt", 10).Hits.Select(h => h.Name));
        Assert.Equal(["budget-chart.png"], index.Search("pictures\\ budget", 10).Hits.Select(h => h.Name));
        Assert.Equal(["Documents", "Pictures"], index.Search("folder:", 10, NameSort.Name).Hits.Select(h => h.Name));
    }

    [Fact]
    public void Sorting_by_size_and_time()
    {
        var (index, _, _, _) = Sample();
        Assert.Equal("budget-chart.png", index.Search("budget", 10, NameSort.Size, descending: true).Hits[0].Name);
        Assert.Equal("budget.txt", index.Search("budget", 10, NameSort.Size).Hits[0].Name);
        Assert.Equal("Budget 2026.xlsx", index.Search("budget", 10, NameSort.Modified, descending: true).Hits[0].Name);
    }

    [Fact]
    public void Paths_are_found_and_built()
    {
        var (index, _, docs, budget) = Sample();
        var path = $"{S}r{S}Documents{S}Budget 2026.xlsx";
        Assert.Equal(path, index.PathOf(budget));
        Assert.Equal(budget, index.Find(path));
        Assert.Equal(budget, index.Find(path.ToUpperInvariant()));
        Assert.Equal(docs, index.Find($"{S}r{S}Documents"));
        Assert.Equal(-1, index.Find($"{S}r{S}Nothing"));
    }

    [Fact]
    public void Renaming_a_folder_moves_everything_in_it_and_removing_takes_it_all_away()
    {
        var (index, _, docs, budget) = Sample();
        index.Rename(docs, "Papers");
        Assert.Equal($"{S}r{S}Papers{S}Budget 2026.xlsx", index.PathOf(budget));
        Assert.Equal(budget, index.Find($"{S}r{S}Papers{S}Budget 2026.xlsx"));

        var before = index.Count;
        index.Remove(docs);
        Assert.Equal(before - 4, index.Count);
        Assert.Equal(["budget-chart.png"], index.Search("budget", 10).Hits.Select(h => h.Name));
        Assert.Equal(-1, index.Find($"{S}r{S}Papers"));
    }

    [Fact]
    public void A_saved_index_reads_back_the_same()
    {
        var (index, _, docs, _) = Sample();
        index.Remove(index.Find($"{S}r{S}Documents{S}budget.txt"));
        using var stream = new MemoryStream();
        index.Save(stream);
        stream.Position = 0;
        var loaded = NameIndex.Load(stream);
        Assert.NotNull(loaded);
        Assert.Equal(index.Count, loaded.Count);
        Assert.Equal(2, loaded.Search("budget", 10).Total);
        var hit = loaded.Search("2026", 10).Hits.Single();
        Assert.Equal($"{S}r{S}Documents{S}Budget 2026.xlsx", loaded.PathOf(hit.Entry));
        Assert.Equal(1200, hit.Size);
        Assert.Null(NameIndex.Load(new MemoryStream([1, 2, 3])));
    }

    [Fact]
    public void A_saved_index_keeps_what_is_hidden()
    {
        var index = new NameIndex();
        var root = index.AddRoot("C:");
        index.Add(root, "secret.txt", folder: false, 1, DateTime.UtcNow, hidden: true);
        index.Add(root, "plain.txt", folder: false, 1, DateTime.UtcNow);
        using var stream = new MemoryStream();
        index.Save(stream);
        stream.Position = 0;
        var loaded = NameIndex.Load(stream)!;
        var filter = new SearchFilter { SkipHidden = true };
        Assert.Equal(["plain.txt"], loaded.Search("txt", 10, filter: filter).Hits.Select(h => h.Name));
    }

    [Fact]
    public void Wildcards_fit_the_whole_name()
    {
        Assert.True(NameIndex.Wildcard("report.PDF", "*.pdf"));
        Assert.True(NameIndex.Wildcard("a1b", "a?b"));
        Assert.False(NameIndex.Wildcard("report.pdf.bak", "*.pdf"));
        Assert.True(NameIndex.Wildcard("x", "*"));
    }

    [Fact]
    public void A_folder_tree_is_read_from_disk()
    {
        var root = Path.Combine(Path.GetTempPath(), "nameindex-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "a", "b"));
            File.WriteAllText(Path.Combine(root, "a", "b", "deep note.txt"), "hi");
            File.WriteAllText(Path.Combine(root, "top.md"), "x");
            var index = NameIndexScanner.Scan([root]);
            Assert.Equal(5, index.Count); // root, a, b, two files
            var hit = index.Search("deep", 10).Hits.Single();
            Assert.Equal(Path.Combine(root, "a", "b", "deep note.txt"), index.PathOf(hit.Entry));
            Assert.Equal(2, hit.Size);

            Directory.CreateDirectory(Path.Combine(root, "new", "inner"));
            File.WriteAllText(Path.Combine(root, "new", "inner", "late.txt"), "");
            var added = index.Add(index.Find(root), "new", folder: true, 0, DateTime.UtcNow);
            NameIndexScanner.ScanInto(index, added, Path.Combine(root, "new"));
            Assert.Equal(1, index.Search("late", 10).Total);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}

public class NameIndexFilterTests
{
    private static readonly char S = Path.DirectorySeparatorChar;

    private static (NameIndex Index, int Books, int Secret) Sample()
    {
        var index = new NameIndex();
        var root = index.AddRoot($"{S}r");
        var books = index.Add(root, "ספרים", folder: true, 0, DateTime.UnixEpoch);
        index.Add(books, "משנה ברורה.pdf", folder: false, 10, DateTime.UnixEpoch);
        var other = index.Add(root, "הורדות", folder: true, 0, DateTime.UnixEpoch);
        index.Add(other, "משנה ברורה עותק.pdf", folder: false, 10, DateTime.UnixEpoch);
        index.Add(other, "משנה", folder: true, 0, DateTime.UnixEpoch);
        var secret = index.Add(root, "סודי", folder: true, 0, DateTime.UnixEpoch, hidden: true);
        index.Add(secret, "משנה.txt", folder: false, 1, DateTime.UnixEpoch);
        return (index, books, secret);
    }

    [Fact]
    public void A_word_before_a_colon_is_a_folder_the_item_is_in()
    {
        var (index, _, _) = Sample();
        Assert.Equal(["משנה ברורה.pdf"], index.Search("ספרים:משנה ברורה", 10).Hits.Select(h => h.Name));
    }

    [Fact]
    public void Folders_come_first_and_an_empty_search_shows_everything()
    {
        var (index, _, _) = Sample();
        var hits = index.Search("משנה", 10, filter: new SearchFilter()).Hits;
        Assert.True(hits[0].IsFolder);
        Assert.Equal(index.Count - 1, index.Search("", 100).Total);
    }

    [Fact]
    public void Hidden_left_out_and_only_chosen_folders()
    {
        var (index, books, secret) = Sample();
        Assert.DoesNotContain("משנה.txt", index.Search("משנה", 10, filter: new SearchFilter { SkipHidden = true }).Hits.Select(h => h.Name));
        Assert.Equal(["משנה ברורה.pdf"], index.Search("משנה", 10, filter: new SearchFilter { OnlyUnder = [books] }).Hits.Select(h => h.Name));
        Assert.DoesNotContain("משנה.txt", index.Search("משנה", 10, filter: new SearchFilter { Excluded = [secret] }).Hits.Select(h => h.Name));
        Assert.All(index.Search("", 10, filter: new SearchFilter { Extensions = ["pdf"] }).Hits, h => Assert.EndsWith(".pdf", h.Name));
    }
}
