using NewDesk.Core;
using Xunit;

namespace NewDesk.Core.Tests;

public class DesktopExtrasTests
{
    [Fact]
    public void A_group_needs_two_icons()
    {
        var set = new DesktopGroupSet();
        Assert.Null(set.Create(["a.lnk"], "x"));
        Assert.Null(set.Create(["a.lnk", "A.LNK"], "x"));
        var group = set.Create(["a.lnk", "b.lnk"], "Games");
        Assert.NotNull(group);
        Assert.True(set.IsGrouped("B.lnk"));
    }

    [Fact]
    public void Taking_the_second_last_icon_out_undoes_the_group()
    {
        var set = new DesktopGroupSet();
        var group = set.Create(["a", "b", "c"], "g")!;
        set.Remove("a");
        Assert.Single(set.Groups);
        set.Remove("b");
        Assert.Empty(set.Groups);
        Assert.False(set.IsGrouped("c"));
        Assert.Equal(["c"], group.Members);
    }

    [Fact]
    public void An_icon_moves_between_groups()
    {
        var set = new DesktopGroupSet();
        var one = set.Create(["a", "b", "c"], "1")!;
        var two = set.Create(["d", "e"], "2")!;
        set.Add(two, ["a"]);
        Assert.Equal(["b", "c"], one.Members);
        Assert.Equal(["d", "e", "a"], two.Members);
        set.Renamed("a", "z");
        Assert.Same(two, set.GroupOf("z"));
    }

    [Fact]
    public void Saved_groups_are_cleaned()
    {
        var set = new DesktopGroupSet([
            new DesktopGroup { Name = "1", Members = ["a", "b"] },
            new DesktopGroup { Name = "2", Members = ["b", "c"] }, // b is taken: one left, no group
        ]);
        Assert.Single(set.Groups);
    }

    [Theory]
    [InlineData("21:30", 2026, 12, 1, 21, 30)]
    [InlineData("08:00", 2026, 12, 2, 8, 0)]   // passed today: tomorrow
    [InlineData("+10", 2026, 12, 1, 12, 10)]
    [InlineData("90", 2026, 12, 1, 13, 30)]
    public void Reminder_times(string input, int y, int mo, int d, int h, int mi)
    {
        var now = new DateTime(2026, 12, 1, 12, 0, 0);
        Assert.True(ReminderTime.TryParse(input, now, out var when));
        Assert.Equal(new DateTime(y, mo, d, h, mi, 0), when);
    }

    [Theory]
    [InlineData("")]
    [InlineData("25:00")]
    [InlineData("12:5")]
    [InlineData("soon")]
    [InlineData("-5")]
    public void Bad_reminder_times(string input) => Assert.False(ReminderTime.TryParse(input, DateTime.Now, out _));

    [Fact]
    public void Extras_file_round_trips()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var extras = new DesktopExtrasFile();
        extras.Groups["C:\\Desk"] = [new DesktopGroup { Name = "g", Members = ["a", "b"] }];
        extras.Widgets.Add(new PlacedWidget { Kind = WidgetKind.Timer, Size = WidgetSize.Large, PageId = "p", X = 10, Y = 20 });
        extras.Save(file);
        var back = DesktopExtrasFile.Load(file);
        File.Delete(file);
        Assert.Equal(["a", "b"], back.Groups["c:\\desk"][0].Members);
        Assert.Equal(WidgetKind.Timer, back.Widgets[0].Kind);
        Assert.Equal(WidgetSize.Large, back.Widgets[0].Size);
    }
}

public class PlacesTests
{
    [Theory]
    [InlineData("ירושלים", "ירושלים")]
    [InlineData(" פתח תקווה ", "פתח תקוה")]
    [InlineData("קריית יערים", "קרית יערים")]
    [InlineData("מודיעין-עילית", "מודיעין עילית")]
    public void Known_towns(string typed, string expected) => Assert.Equal(expected, Places.Find(typed)?.Name);

    [Fact]
    public void Unknown_town() => Assert.Null(Places.Find("לונדון"));
}
