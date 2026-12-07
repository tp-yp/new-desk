using System.Globalization;
using NewDesk.Core;
using Xunit;

namespace NewDesk.Core.Tests;

public class TaskbarLayoutTests
{
    [Fact]
    public void Nothing_saved_gives_windows_order()
    {
        var layout = TaskbarLayout.Normalize(null);
        Assert.Equal(TaskbarLayout.Default, layout);
    }

    [Fact]
    public void Apps_are_always_visible_in_main()
    {
        var layout = TaskbarLayout.Normalize([new(BarItem.Apps, BarZone.Corner, false)]);
        Assert.Contains(new BarSlot(BarItem.Apps, BarZone.Main, true), layout);
        Assert.Equal(TaskbarLayout.Default.Count, layout.Count);
    }

    [Fact]
    public void Missing_items_are_added_after_their_windows_neighbour()
    {
        var saved = TaskbarLayout.Default.Where(s => s.Item != BarItem.Volume).ToList();
        var layout = TaskbarLayout.Normalize(saved);
        var items = layout.Select(s => s.Item).ToList();
        Assert.Equal(items.IndexOf(BarItem.Network) + 1, items.IndexOf(BarItem.Volume));
    }

    [Fact]
    public void Duplicates_are_dropped()
    {
        var layout = TaskbarLayout.Normalize([new(BarItem.Time, BarZone.Main, true), new(BarItem.Time, BarZone.Corner, false)]);
        Assert.Single(layout, s => s.Item == BarItem.Time);
        Assert.Equal(BarZone.Main, layout.Single(s => s.Item == BarItem.Time).Zone);
    }

    [Fact]
    public void Mac_layout_has_dock_and_two_top_ends()
    {
        var layout = TaskbarLayout.Normalize(null, mac: true);
        Assert.Equal(TaskbarLayout.MacDefault, layout);
        Assert.Equal([BarItem.Start, BarItem.Apps], TaskbarLayout.InZone(layout, BarZone.Main).Select(s => s.Item));
        Assert.Equal([BarItem.Date, BarItem.Time, BarItem.ShowDesktop], TaskbarLayout.InZone(layout, BarZone.TopRight).Select(s => s.Item));
        Assert.Equal(BarItem.Settings, TaskbarLayout.InZone(layout, BarZone.TopLeft)[0].Item);
        Assert.Empty(TaskbarLayout.InZone(layout, BarZone.Corner));
        Assert.Equal(Enum.GetValues<BarItem>().Length, layout.Count);
    }

    [Fact]
    public void Each_look_moves_items_out_of_parts_it_does_not_have()
    {
        var mac = TaskbarLayout.Normalize([new(BarItem.Time, BarZone.Corner, true)], mac: true);
        Assert.Equal(BarZone.TopRight, mac.Single(s => s.Item == BarItem.Time).Zone);
        var windows = TaskbarLayout.Normalize([new(BarItem.Volume, BarZone.TopLeft, false)]);
        Assert.Equal(new BarSlot(BarItem.Volume, BarZone.Corner, false), windows.Single(s => s.Item == BarItem.Volume));
    }

    [Fact]
    public void New_buttons_are_hidden_in_the_windows_look()
    {
        var layout = TaskbarLayout.Normalize(TaskbarLayout.Default.Where(s => s.Item is not (BarItem.ControlCenter or BarItem.Settings)));
        Assert.False(layout.Single(s => s.Item == BarItem.ControlCenter).Visible);
        Assert.False(layout.Single(s => s.Item == BarItem.Settings).Visible);
        Assert.Equal(6, TaskbarLayout.Segments(layout, BarZone.Corner).Count);
    }

    [Fact]
    public void Move_to_zone_puts_item_at_that_part_end()
    {
        var moved = TaskbarLayout.MoveToZone(TaskbarLayout.MacDefault, BarItem.Time, BarZone.TopLeft);
        Assert.Equal(BarItem.Time, TaskbarLayout.InZone(moved, BarZone.TopLeft).Last().Item);
        Assert.Equal([BarItem.Date, BarItem.ShowDesktop], TaskbarLayout.InZone(moved, BarZone.TopRight).Select(s => s.Item));
        moved = TaskbarLayout.MoveToZone(moved, BarItem.Language, BarZone.Main);
        Assert.Equal(BarItem.Language, TaskbarLayout.InZone(moved, BarZone.Main).Last().Item);
        Assert.Equal(TaskbarLayout.MacDefault, TaskbarLayout.MoveToZone(TaskbarLayout.MacDefault, BarItem.Apps, BarZone.TopLeft));
    }

    [Fact]
    public void Mac_top_left_groups_network_volume_battery()
    {
        var segments = TaskbarLayout.Segments(TaskbarLayout.MacDefault, BarZone.TopLeft);
        Assert.Equal([BarItem.Settings], segments[0].Items);
        Assert.Equal([BarItem.ControlCenter], segments[1].Items);
        Assert.Equal([BarItem.Widgets], segments[2].Items);
        Assert.True(segments[3].IsQuickSettings);
        Assert.Equal([BarItem.Network, BarItem.Volume, BarItem.Battery], segments[3].Items);
        Assert.True(TaskbarLayout.Segments(TaskbarLayout.MacDefault, BarZone.TopRight).Single().IsClock);
    }

    [Theory]
    [InlineData(10, 56)]
    [InlineData(72, 72)]
    [InlineData(500, 88)]
    public void Dock_height_is_kept_in_range(int asked, int expected) => Assert.Equal(expected, TaskbarLayout.ClampDockHeight(asked));

    [Fact]
    public void Move_stays_inside_its_part()
    {
        var layout = TaskbarLayout.Default;
        // Notifications is the first corner item; moving it up must not cross into the main part.
        Assert.Equal(layout, TaskbarLayout.Move(layout, BarItem.Notifications, -1));
        var moved = TaskbarLayout.Move(layout, BarItem.Notifications, +1);
        Assert.Equal([BarItem.TrayArrow, BarItem.Notifications], TaskbarLayout.InZone(moved, BarZone.Corner).Take(2).Select(s => s.Item));
    }

    [Fact]
    public void Every_look_has_three_parts()
    {
        Assert.Equal([BarZone.Start, BarZone.Main, BarZone.Corner], TaskbarLayout.Zones(mac: false));
        Assert.Equal([BarZone.TopLeft, BarZone.TopCenter, BarZone.TopRight], TaskbarLayout.Zones(mac: true).Where(z => z != BarZone.Main));
        Assert.Equal([BarItem.Widgets, BarItem.CustomText], TaskbarLayout.InZone(TaskbarLayout.Default, BarZone.Start).Select(s => s.Item));
        var moved = TaskbarLayout.MoveToZone(TaskbarLayout.Default, BarItem.Time, BarZone.Start);
        Assert.Equal(BarItem.Time, TaskbarLayout.InZone(moved, BarZone.Start).Last().Item);
    }

    [Fact]
    public void Items_new_to_a_saved_layout_land_where_they_belong()
    {
        // A layout saved before the widgets, the own text and the notifications existed.
        var old = TaskbarLayout.Default.Where(s => s.Item is not (BarItem.Widgets or BarItem.CustomText or BarItem.Notifications)).ToList();
        var layout = TaskbarLayout.Normalize(old);
        Assert.Equal(BarItem.Notifications, TaskbarLayout.InZone(layout, BarZone.Corner)[0].Item);
        Assert.Equal([BarItem.Widgets, BarItem.CustomText], TaskbarLayout.InZone(layout, BarZone.Start).Select(s => s.Item));
        Assert.False(layout.Single(s => s.Item == BarItem.CustomText).Visible);
    }

    [Fact]
    public void Neighbouring_status_items_share_a_button()
    {
        var segments = TaskbarLayout.Segments(TaskbarLayout.Default, BarZone.Corner);
        Assert.Equal(6, segments.Count);
        Assert.True(segments[4].IsQuickSettings);
        Assert.Equal([BarItem.Network, BarItem.Volume, BarItem.Battery], segments[4].Items);
        Assert.True(segments[5].IsClock);
        Assert.Equal([BarItem.Time, BarItem.Date], segments[5].Items);
    }

    [Fact]
    public void Status_items_apart_get_their_own_buttons()
    {
        var layout = TaskbarLayout.Move(TaskbarLayout.Default, BarItem.Language, +1); // Network, Language, Volume...
        layout = TaskbarLayout.Move(layout, BarItem.Language, +1);
        var segments = TaskbarLayout.Segments(layout, BarZone.Corner);
        Assert.Contains(segments, s => s.Items.SequenceEqual([BarItem.Network, BarItem.Volume]));
        var hidden = TaskbarLayout.SetVisible(TaskbarLayout.Default, BarItem.Volume, false);
        Assert.Contains(TaskbarLayout.Segments(hidden, BarZone.Corner), s => s.Items.SequenceEqual([BarItem.Network, BarItem.Battery]));
    }

    [Fact]
    public void Unavailable_items_do_not_split_a_button()
    {
        var layout = TaskbarLayout.Move(TaskbarLayout.Default, BarItem.Language, +1);
        var segments = TaskbarLayout.Segments(layout, BarZone.Corner, item => item != BarItem.Language);
        Assert.Contains(segments, s => s.Items.SequenceEqual([BarItem.Network, BarItem.Volume, BarItem.Battery]));
    }

    [Theory]
    [InlineData("dd/MM/yyyy", "dd/MM")]
    [InlineData("M/d/yyyy", "M/d")]
    [InlineData("d.M.yyyy", "d.M")]
    [InlineData("yyyy-MM-dd", "MM-dd")]
    [InlineData("dd/MM/yy", "dd/MM")]
    public void Short_date_without_year(string pattern, string expected) =>
        Assert.Equal(expected, BarDate.WithoutYear(pattern));

    [Fact]
    public void Both_dates_are_short_and_without_year()
    {
        var culture = CultureInfo.GetCultureInfo("he-IL");
        var text = BarDate.Format(new DateTime(2026, 11, 29), BarDateMode.Both, false, culture, longStyle: false);
        Assert.Matches(@"29[./]11$", text);
        Assert.DoesNotContain("2026", text);
        Assert.Contains("כסלו", text);
        Assert.DoesNotContain("תשפ", text);
    }

    [Fact]
    public void Follow_calendar_uses_hebrew_only_when_the_calendar_is_hebrew()
    {
        var culture = CultureInfo.GetCultureInfo("he-IL");
        var day = new DateTime(2026, 11, 29);
        Assert.Equal(day.ToString("d", culture), BarDate.Format(day, BarDateMode.FollowCalendar, false, culture, false));
        Assert.Contains("כסלו", BarDate.Format(day, BarDateMode.FollowCalendar, true, culture, false));
    }

    [Fact]
    public void Narrow_date_for_a_side_bar_puts_each_calendar_on_its_own_line_without_year()
    {
        var culture = CultureInfo.GetCultureInfo("he-IL");
        var day = new DateTime(2026, 11, 29);
        var both = BarDate.FormatNarrow(day, BarDateMode.Both, false, culture);
        var lines = both.Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.Contains("כסלו", lines[0]);
        Assert.DoesNotContain("2026", both);
        Assert.DoesNotContain("\n", BarDate.FormatNarrow(day, BarDateMode.Gregorian, false, culture));
        Assert.DoesNotContain("2026", BarDate.FormatNarrow(day, BarDateMode.Gregorian, false, culture));
    }

    [Fact]
    public void Both_shows_the_hebrew_date_once_when_windows_uses_the_hebrew_calendar()
    {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("he-IL").Clone();
        culture.DateTimeFormat.Calendar = new HebrewCalendar();
        var text = BarDate.Format(new DateTime(2026, 11, 29), BarDateMode.Both, true, culture, longStyle: false);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "כסלו"));
        Assert.Matches(@"29[./]11$", text);
    }
}

public class BarEditTests
{
    private static readonly List<BarSlot> Layout =
    [
        new(BarItem.Widgets, BarZone.Start, true),
        new(BarItem.Start, BarZone.Main, true),
        new(BarItem.Apps, BarZone.Main, true),
        new(BarItem.Network, BarZone.Corner, true),
        new(BarItem.Time, BarZone.Corner, true),
    ];

    [Fact]
    public void An_item_moves_before_another_in_another_part()
    {
        var moved = TaskbarLayout.MoveBefore(Layout, [BarItem.Time], BarZone.Main, BarItem.Apps);
        Assert.Equal([BarItem.Widgets, BarItem.Start, BarItem.Time, BarItem.Apps, BarItem.Network], moved.Select(s => s.Item));
        Assert.Equal(BarZone.Main, moved.Single(s => s.Item == BarItem.Time).Zone);
    }

    [Fact]
    public void Items_go_to_the_end_of_a_part_and_programs_stay_in_the_main_part()
    {
        var moved = TaskbarLayout.MoveBefore(Layout, [BarItem.Start], BarZone.Start, null);
        Assert.Equal([BarItem.Widgets, BarItem.Start], moved.Where(s => s.Zone == BarZone.Start).Select(s => s.Item));
        Assert.Equal(Layout, TaskbarLayout.MoveBefore(Layout, [BarItem.Apps], BarZone.Corner, null));
        var reordered = TaskbarLayout.MoveBefore(Layout, [BarItem.Apps], BarZone.Main, BarItem.Start);
        Assert.Equal([BarItem.Widgets, BarItem.Apps, BarItem.Start, BarItem.Network, BarItem.Time], reordered.Select(s => s.Item));
    }
}
