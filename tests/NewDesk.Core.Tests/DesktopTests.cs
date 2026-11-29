using Xunit;

namespace NewDesk.Core.Tests;

public class DesktopTests
{
    [Fact]
    public void Empty_set_has_one_page_showing_the_Windows_desktop()
    {
        var set = new DesktopSet();
        Assert.Single(set.Pages);
        Assert.True(set.CurrentPage.IsWindowsDesktop);
        Assert.Null(set.CurrentPage.Wallpaper);
        Assert.True(set.Enabled);
    }

    [Fact]
    public void Step_wraps_around_both_ways()
    {
        var set = new DesktopSet([new("A"), new("B"), new("C")]);
        Assert.True(set.Step(-1));
        Assert.Equal("C", set.CurrentPage.Name);
        Assert.True(set.Step(1));
        Assert.Equal("A", set.CurrentPage.Name);
        Assert.True(set.Step(5)); // any positive number is one step
        Assert.Equal("B", set.CurrentPage.Name);
    }

    [Fact]
    public void One_page_does_not_step()
    {
        var set = new DesktopSet();
        Assert.False(set.Step(1));
        Assert.Equal(0, set.Current);
    }

    [Fact]
    public void Add_goes_after_the_current_page_and_shows_it()
    {
        var set = new DesktopSet([new("A"), new("B")]);
        set.Add(new DesktopPage("New", @"C:\Work"));
        Assert.Equal(["A", "New", "B"], set.Pages.Select(p => p.Name));
        Assert.Equal(1, set.Current);
    }

    [Fact]
    public void The_last_page_can_not_be_removed()
    {
        var set = new DesktopSet([new("A"), new("B")], current: 1);
        Assert.True(set.RemoveCurrent());
        Assert.Equal("A", set.CurrentPage.Name);
        Assert.False(set.RemoveCurrent());
        Assert.Single(set.Pages);
    }

    [Fact]
    public void Move_keeps_the_page_current()
    {
        var set = new DesktopSet([new("A"), new("B"), new("C")]);
        Assert.False(set.MoveCurrent(-1));
        Assert.True(set.MoveCurrent(1));
        Assert.Equal(["B", "A", "C"], set.Pages.Select(p => p.Name));
        Assert.Equal("A", set.CurrentPage.Name);
    }

    [Fact]
    public void Bad_values_are_cleaned()
    {
        var set = new DesktopSet([new("  ", "  ", ""), new("B", Fit: (WallpaperFit)99)], current: 7);
        Assert.Equal(DesktopSet.DefaultName, set.Pages[0].Name);
        Assert.True(set.Pages[0].IsWindowsDesktop);
        Assert.Null(set.Pages[0].Wallpaper);
        Assert.Equal(WallpaperFit.Fill, set.Pages[1].Fit);
        Assert.Equal(1, set.Current);
    }

    [Fact]
    public void Next_name_is_unused()
    {
        var set = new DesktopSet([new("A"), new($"{DesktopSet.DefaultName} 3")]);
        Assert.Equal($"{DesktopSet.DefaultName} 4", set.NextName());
    }

    [Fact]
    public void Save_and_load_round_trip()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var set = new DesktopSet([new("A"), new("עבודה", @"D:\עבודה", @"D:\pics\sea.jpg", WallpaperFit.Fit)], current: 1, enabled: false);
        set.Save(file);
        var loaded = DesktopSet.Load(file)!;
        Assert.Equal(set.Pages, loaded.Pages);
        Assert.Equal(1, loaded.Current);
        Assert.False(loaded.Enabled);
        File.Delete(file);
    }

    [Fact]
    public void Every_page_keeps_its_own_id()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var old = new DesktopSet([new("A", Id: "keep"), new("B")]);
        Assert.True(old.IdsAdded);
        Assert.Equal("keep", old.Pages[0].Id);
        old.Add(new DesktopPage("C"));
        old.ReplaceCurrent(old.CurrentPage with { Name = "C2" });
        Assert.Equal(3, old.Pages.Select(p => p.Id).Distinct().Count());
        old.Save(file);
        var loaded = DesktopSet.Load(file)!;
        Assert.False(loaded.IdsAdded);
        Assert.Equal(old.Pages.Select(p => p.Id), loaded.Pages.Select(p => p.Id));
        File.Delete(file);
    }

    [Fact]
    public void Missing_or_damaged_file_loads_null()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        Assert.Null(DesktopSet.Load(file));
        File.WriteAllText(file, "{ not json");
        Assert.Null(DesktopSet.Load(file));
        File.Delete(file);
    }

    [Fact]
    public void Hand_written_file_with_few_fields_loads()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        File.WriteAllText(file, """{ "enabled": true, "pages": [ { "name": "X", "folder": "C:\\X", "fit": "tile" } ] }""");
        var set = DesktopSet.Load(file)!;
        Assert.Equal(new DesktopPage("X", @"C:\X", null, WallpaperFit.Tile, set.CurrentPage.Id), set.CurrentPage);
        Assert.True(set.IdsAdded);
        File.Delete(file);
    }
}

public class SwipeTrackerTests
{
    private static readonly DateTime T0 = new(2026, 1, 1);

    [Fact]
    public void Small_steps_add_up_to_one_page()
    {
        var swipe = new SwipeTracker();
        Assert.Equal(0, swipe.Add(100, T0));
        Assert.Equal(0, swipe.Add(100, T0.AddMilliseconds(10)));
        Assert.Equal(1, swipe.Add(100, T0.AddMilliseconds(20)));
    }

    [Fact]
    public void The_glide_after_a_page_change_is_ignored()
    {
        var swipe = new SwipeTracker();
        Assert.Equal(-1, swipe.Add(-300, T0));
        // The touchpad keeps sending steps every 15 ms for a second.
        for (var ms = 15; ms < 1000; ms += 15)
            Assert.Equal(0, swipe.Add(-300, T0.AddMilliseconds(ms)));
        // A new swipe after a pause works again.
        Assert.Equal(-1, swipe.Add(-300, T0.AddMilliseconds(1500)));
    }

    [Fact]
    public void A_pause_drops_a_half_swipe()
    {
        var swipe = new SwipeTracker();
        Assert.Equal(0, swipe.Add(200, T0));
        Assert.Equal(0, swipe.Add(200, T0.AddSeconds(1)));
    }

    [Fact]
    public void Back_and_forth_cancels_out()
    {
        var swipe = new SwipeTracker();
        Assert.Equal(0, swipe.Add(200, T0));
        Assert.Equal(0, swipe.Add(-200, T0.AddMilliseconds(10)));
        Assert.Equal(0, swipe.Add(200, T0.AddMilliseconds(20)));
    }
}

public class DesktopItemTests
{
    private static readonly string[] Folders = [@"C:\Users\me\Desktop", @"C:\Users\Public\Desktop"];

    private static bool Show(string path, Dictionary<string, int>? settings = null) =>
        DesktopItems.Show(path, Folders, @"C:\Users\me", c => settings is not null && settings.TryGetValue(c, out var v) ? v : null);

    [Fact]
    public void Files_on_either_desktop_show()
    {
        Assert.True(Show(@"C:\Users\me\Desktop\notes.txt"));
        Assert.True(Show(@"C:\Users\Public\Desktop\Chrome.lnk"));
    }

    [Fact]
    public void Other_file_system_items_do_not()
    {
        Assert.False(Show(@"C:\Users\me")); // the user's folder, unless chosen
        Assert.False(Show(@"C:\Users\me\Documents"));
        Assert.True(Show(@"C:\Users\me", new() { [DesktopItems.UserFolder] = 0 }));
    }

    [Fact]
    public void System_icons_follow_Windows_desktop_icon_settings()
    {
        Assert.True(Show($"::{DesktopItems.RecycleBin}"));
        Assert.False(Show($"::{DesktopItems.RecycleBin}", new() { [DesktopItems.RecycleBin] = 1 }));
        const string thisPc = "{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
        Assert.False(Show($"::{thisPc}"));
        Assert.True(Show($"::{thisPc}", new() { [thisPc] = 0 }));
        Assert.False(Show("::{031E4825-7B94-4DC3-B131-E946B44C8DD5}")); // Libraries
        Assert.False(Show(@"::{26EE0668-A00A-44D7-9371-BEB064C98683}\0")); // inside Control Panel
    }
}
