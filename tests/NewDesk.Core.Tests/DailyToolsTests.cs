using Xunit;

namespace NewDesk.Core.Tests;

public class DarkScheduleTests
{
    [Theory]
    [InlineData("18:59", false)]
    [InlineData("19:00", true)]
    [InlineData("02:00", true)]
    [InlineData("07:00", false)]
    public void Hours_can_go_past_midnight(string now, bool dark) =>
        Assert.Equal(dark, DarkSchedule.IsBetween(TimeOnly.Parse(now), new(19, 0), new(7, 0)));

    [Fact]
    public void Hours_inside_one_day_and_equal_hours()
    {
        Assert.True(DarkSchedule.IsBetween(new(13, 0), new(12, 0), new(14, 0)));
        Assert.False(DarkSchedule.IsBetween(new(14, 0), new(12, 0), new(14, 0)));
        Assert.False(DarkSchedule.IsBetween(new(12, 0), new(12, 0), new(12, 0)));
    }

    [Fact]
    public void Night_is_from_sunset_to_sunrise()
    {
        var day = new DateTime(2026, 12, 23);
        DateTime rise = day.AddHours(6.6), set = day.AddHours(16.7);
        Assert.True(DarkSchedule.IsNight(day.AddHours(3), rise, set));
        Assert.False(DarkSchedule.IsNight(day.AddHours(12), rise, set));
        Assert.True(DarkSchedule.IsNight(set, rise, set));
    }

    [Theory]
    [InlineData("19:30", 19, 30)]
    [InlineData(" 7:05 ", 7, 5)]
    [InlineData("19.30", 19, 30)]
    [InlineData("1930", 19, 30)]
    [InlineData("730", 7, 30)]
    [InlineData("7", 7, 0)]
    public void Reads_times_as_typed(string text, int h, int m) => Assert.Equal(new TimeOnly(h, m), DarkSchedule.ParseTime(text));

    [Theory]
    [InlineData("")]
    [InlineData("25:00")]
    [InlineData("12:60")]
    [InlineData("1:2:3")]
    [InlineData("ערב")]
    public void Not_a_time(string text) => Assert.Null(DarkSchedule.ParseTime(text));

    [Fact]
    public void Until_morning_is_the_coming_morning()
    {
        Assert.Equal(new DateTime(2026, 12, 24, 7, 0, 0), QuietUntil.Morning(new DateTime(2026, 12, 23, 21, 0, 0)));
        Assert.Equal(new DateTime(2026, 12, 24, 7, 0, 0), QuietUntil.Morning(new DateTime(2026, 12, 24, 1, 0, 0)));
    }
}

public class PictureRotationTests
{
    private static readonly DateTime Start = new(2026, 12, 23, 10, 0, 0);

    [Fact]
    public void The_picture_changes_when_its_time_is_over_and_goes_around()
    {
        var first = PictureRotation.IndexAt(Start, 3, 30, 0, false);
        Assert.Equal(first, PictureRotation.IndexAt(Start.AddMinutes(29), 3, 30, 0, false));
        Assert.Equal((first + 1) % 3, PictureRotation.IndexAt(Start.AddMinutes(30), 3, 30, 0, false));
        Assert.Equal(first, PictureRotation.IndexAt(Start.AddMinutes(90), 3, 30, 0, false));
    }

    [Fact]
    public void Next_moves_one_on() =>
        Assert.Equal((PictureRotation.IndexAt(Start, 5, 60, 0, false) + 1) % 5, PictureRotation.IndexAt(Start, 5, 60, 1, false));

    [Theory]
    [InlineData(3)]
    [InlineData(7)]
    public void Mixed_order_never_repeats_a_picture_at_once(int count)
    {
        var shown = Enumerable.Range(0, 400).Select(i => PictureRotation.IndexAt(Start.AddMinutes(i), count, 1, 0, true)).ToList();
        Assert.All(shown, i => Assert.InRange(i, 0, count - 1));
        Assert.Equal(count, shown.Distinct().Count());
        Assert.DoesNotContain(shown.Zip(shown.Skip(1)), p => p.First == p.Second);
    }

    [Fact]
    public void Few_pictures()
    {
        Assert.Equal(-1, PictureRotation.IndexAt(Start, 0, 5, 0, true));
        Assert.Equal(0, PictureRotation.IndexAt(Start, 1, 5, 3, true));
    }

    [Fact]
    public void A_page_keeps_its_pictures_folder_in_the_file()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "desktops.json");
        new DesktopSet([new DesktopPage("a") { PicturesFolder = @"C:\pics", PicturesMinutes = 60, PicturesShuffle = true, PicturesSkip = 2 }]).Save(file);
        var page = DesktopSet.Load(file)!.CurrentPage;
        Assert.Equal((@"C:\pics", 60, true, 2), (page.PicturesFolder, page.PicturesMinutes, page.PicturesShuffle, page.PicturesSkip));
        // An older file has none of these.
        File.WriteAllText(file, """{"enabled":true,"current":0,"pages":[{"name":"a","fit":"fill","id":"x"}]}""");
        page = DesktopSet.Load(file)!.CurrentPage;
        Assert.Null(page.PicturesFolder);
        Assert.Equal(PictureRotation.DefaultMinutes, page.PicturesMinutes);
    }
}

public class LaunchGroupTests
{
    [Theory]
    [InlineData("example.org", "https://example.org/")]
    [InlineData("http://example.org/a?b=1", "http://example.org/a?b=1")]
    public void Web_addresses(string typed, string address) => Assert.Equal(address, LaunchGroupList.WebAddress(typed));

    [Theory]
    [InlineData("")]
    [InlineData("hello world")]
    [InlineData("file:///c:/windows/notepad.exe")]
    [InlineData("ms-settings://x")]
    [InlineData("word")]
    public void Not_web_addresses(string typed) => Assert.Null(LaunchGroupList.WebAddress(typed));

    [Fact]
    public void Pins_follow_a_groups_name_and_leave_with_it()
    {
        var group = new LaunchGroup { Name = "old" };
        var app = new PinnedApp(@"C:\a.exe", null, @"C:\a.exe", "a");
        List<PinnedApp> pins = [app, LaunchGroupList.PinFor(group)];
        group.Name = "new";
        Assert.Equal(["a", "new"], LaunchGroupList.Refresh(pins, [group]).Select(p => p.Name));
        Assert.Equal([app], LaunchGroupList.Refresh(pins, []));
    }

    [Fact]
    public void Kept_in_a_file()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "launch-groups.json");
        Assert.Empty(LaunchGroupList.Load(file));
        LaunchGroupList.Save(file, [new LaunchGroup { Name = "לימוד", Items = [new("https://example.org/", null, null, "אתר")] }]);
        var group = Assert.Single(LaunchGroupList.Load(file));
        Assert.Equal("לימוד", group.Name);
        Assert.True(LaunchGroupList.IsWeb(Assert.Single(group.Items)));
        File.WriteAllText(file, "{broken");
        Assert.Empty(LaunchGroupList.Load(file));
    }
}

public class TaskProgressTests
{
    [Fact]
    public void The_state_that_needs_attention_wins()
    {
        Assert.Equal((TaskProgressKind.None, 0), TaskProgress.Of([(0, 0)]));
        Assert.Equal((TaskProgressKind.Normal, 0.5), TaskProgress.Of([(2, TaskProgress.Full / 2), (0, 0)]));
        Assert.Equal((TaskProgressKind.Error, 1), TaskProgress.Of([(2, 100), (4, TaskProgress.Full)]));
        Assert.Equal((TaskProgressKind.Busy, 0), TaskProgress.Of([(1, 0)]));
        Assert.Equal(TaskProgressKind.Normal, TaskProgress.Of([(0, 1000)]).Kind);
        Assert.Equal(TaskProgressKind.Paused, TaskProgress.Of([(8, 1000), (2, 5)]).Kind);
    }
}

public class SortIconsTests
{
    [Fact]
    public void Arranging_fills_the_columns_in_order_and_can_be_undone()
    {
        var grid = new IconGrid(new Dictionary<string, Cell> { ["a"] = new(5, 1), ["b"] = new(0, 0) });
        grid.SetRows(2);
        grid.SetFree("a", new FreeSpot(300, 40));
        var cells = grid.Cells.ToDictionary();
        var free = grid.FreeSpots.ToDictionary();

        grid.Arrange(["a", "b", "c"]);
        Assert.Equal([new Cell(0, 0), new Cell(0, 1), new Cell(1, 0)], new[] { "a", "b", "c" }.Select(k => grid.CellOf(k)));
        Assert.Null(grid.FreeOf("a"));

        grid.Restore(cells, free);
        Assert.Equal(new Cell(5, 1), grid.CellOf("a"));
        Assert.Equal(new Cell(0, 0), grid.CellOf("b"));
        Assert.Equal(new FreeSpot(300, 40), grid.FreeOf("a"));
        Assert.Equal(3, grid.Cells.Values.Distinct().Count());
    }

    [Fact]
    public void Arranging_goes_around_widgets()
    {
        var grid = new IconGrid { Blocked = c => c.Col == 0 };
        grid.SetRows(3);
        grid.Arrange(["a"]);
        Assert.Equal(new Cell(1, 0), grid.CellOf("a"));
    }
}

public class IconSortTests
{
    private static readonly SortedIcon[] Icons =
    [
        new("b.txt", "b", false, false, ".txt", new(2026, 1, 1), 10),
        new("bin", "Recycle Bin", true, false, "", default, 0),
        new("a.zip", "a", false, false, ".zip", new(2026, 3, 1), 5),
        new("z", "z", false, true, "", new(2026, 2, 1), 0),
        new("c.doc", "c", false, false, ".doc", new(2026, 2, 1), 90),
    ];

    [Theory]
    [InlineData(DesktopSort.Name, false, "bin z a.zip b.txt c.doc")]
    [InlineData(DesktopSort.Name, true, "bin z c.doc b.txt a.zip")]
    [InlineData(DesktopSort.Type, false, "bin z c.doc b.txt a.zip")]
    [InlineData(DesktopSort.Date, false, "bin z a.zip c.doc b.txt")]
    [InlineData(DesktopSort.Size, false, "bin z c.doc b.txt a.zip")]
    [InlineData(DesktopSort.Size, true, "bin z a.zip b.txt c.doc")]
    public void Sorts_with_system_icons_and_folders_first(DesktopSort by, bool reverse, string order) =>
        Assert.Equal(order, string.Join(' ', IconSort.Order(Icons, by, reverse, StringComparer.Ordinal)));
}
