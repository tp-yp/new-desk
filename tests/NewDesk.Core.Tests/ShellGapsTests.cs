using Xunit;

namespace NewDesk.Core.Tests;

public class VirtualDesktopTests
{
    [Fact]
    public void Switching_hides_the_visible_windows_and_shows_the_target_ones()
    {
        var set = new VirtualDesktopSet();
        set.Add();
        var (hide, show) = set.SwitchTo(1, [10, 11]);
        Assert.Equal([10, 11], hide);
        Assert.Empty(show);
        Assert.Equal(1, set.Current);

        (hide, show) = set.SwitchTo(0, [20]);
        Assert.Equal([20], hide);
        Assert.Equal([10, 11], show);
        Assert.Equal([20], set.WindowsOf(1));
        Assert.Empty(set.WindowsOf(0));
    }

    [Fact]
    public void A_window_that_showed_itself_belongs_to_the_desktop_in_view()
    {
        var set = new VirtualDesktopSet();
        set.Add();
        set.SwitchTo(1, [10]);           // 10 hidden on desktop 0
        var (hide, _) = set.SwitchTo(0, [10, 20]); // 10 came back by itself on desktop 1
        Assert.Equal([10, 20], hide);
        Assert.Equal([10, 20], set.WindowsOf(1));
        Assert.Empty(set.WindowsOf(0));
    }

    [Fact]
    public void Windows_on_every_desktop_are_never_hidden()
    {
        var set = new VirtualDesktopSet();
        set.Add();
        set.SetEverywhere(5, true);
        var (hide, _) = set.SwitchTo(1, [5, 6]);
        Assert.Equal([6], hide);
    }

    [Fact]
    public void Moving_a_window_hides_it_on_the_other_desktop()
    {
        var set = new VirtualDesktopSet();
        set.Add();
        Assert.True(set.Move(7, 1));
        Assert.False(set.Move(7, 0));
        Assert.Equal([7], set.WindowsOf(1));
        var (_, show) = set.SwitchTo(1, []);
        Assert.Equal([7], show);
    }

    [Fact]
    public void Closing_the_desktop_in_view_brings_the_neighbour_with_its_windows()
    {
        var set = new VirtualDesktopSet();
        set.Add();
        set.Add();
        set.SwitchTo(1, [1]);   // 1 on desktop 0
        set.SwitchTo(2, [2]);   // 2 on desktop 1, view desktop 2
        var show = set.Remove(2);
        Assert.Equal([2], show);
        Assert.Equal(1, set.Current);
        Assert.Equal(2, set.Count);
        Assert.Equal([1], set.WindowsOf(0));
    }

    [Fact]
    public void Closing_another_desktop_moves_its_windows_to_the_one_before()
    {
        var set = new VirtualDesktopSet();
        set.Add();
        set.Add();
        set.Move(3, 2);
        set.Move(4, 1);
        var show = set.Remove(1); // its windows go to desktop 0, which is in view
        Assert.Equal([4], show);
        Assert.Equal([3], set.WindowsOf(1)); // desktop 2 is now desktop 1
        Assert.Equal(0, set.Current);
    }

    [Fact]
    public void Closing_the_first_desktop_moves_its_windows_to_the_second()
    {
        var set = new VirtualDesktopSet();
        set.Add();
        set.SwitchTo(1, [9]);
        Assert.Equal([9], set.Remove(0)); // shown again on the desktop in view, not lost
        Assert.Equal(0, set.Current);
        Assert.Equal(1, set.Count);
        Assert.Empty(set.Hidden);
    }

    [Fact]
    public void The_last_desktop_cannot_be_closed() => Assert.Empty(new VirtualDesktopSet().Remove(0));

    [Fact]
    public void Names_round_trip()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var set = new VirtualDesktopSet();
        set.Add();
        set.Rename(1, " עבודה ");
        set.SaveNames(file);
        var again = VirtualDesktopSet.FromNames(VirtualDesktopSet.LoadNames(file));
        Assert.Equal(2, again.Count);
        Assert.Equal("עבודה", again.NameOf(1));
        Assert.Null(again.NameOf(0));
        File.Delete(file);
    }
}

public class ClipHistoryTests
{
    private static ClipItem Text(string text, int minutesAgo = 0) => new()
    {
        Kind = ClipKind.Text, Text = text, Hash = ClipHistory.HashOf(text), Copied = DateTimeOffset.Now.AddMinutes(-minutesAgo),
    };

    [Fact]
    public void The_same_text_copied_again_moves_to_the_top_and_stays_pinned()
    {
        var history = new ClipHistory();
        var a = history.Add(Text("a")).Top;
        history.Add(Text("b"));
        history.SetPinned(a.Id, true);
        var (top, _) = history.Add(Text("a"));
        Assert.Same(a, top);
        Assert.True(top.Pinned);
        Assert.Equal(2, history.Items.Count);
        Assert.Equal("a", history.Items[0].Text);
    }

    [Fact]
    public void Old_items_go_but_pinned_ones_stay()
    {
        var history = new ClipHistory();
        var old = history.Add(Text("old", minutesAgo: 60 * 24 * 10)).Top;
        var oldPinned = history.Add(Text("pinned", minutesAgo: 60 * 24 * 10)).Top;
        history.Add(Text("new"));
        history.SetPinned(oldPinned.Id, true);
        var gone = history.Prune(keepDays: 7, DateTimeOffset.Now);
        Assert.Equal([old], gone);
        Assert.Equal(2, history.Items.Count);
        Assert.Empty(history.Prune(keepDays: 0, DateTimeOffset.Now.AddYears(5)));
    }

    [Fact]
    public void Pinned_items_keep_the_users_order()
    {
        var history = new ClipHistory();
        var a = history.Add(Text("a")).Top;
        var b = history.Add(Text("b")).Top;
        var c = history.Add(Text("c")).Top;
        history.SetPinned(a.Id, true);
        history.SetPinned(b.Id, true);
        history.SetPinned(c.Id, true); // newest pin on top: c, b, a
        Assert.Equal(["c", "b", "a"], history.Pinned.Select(i => i.Text));
        history.MovePinned(a.Id, 0);
        Assert.Equal(["a", "c", "b"], history.Pinned.Select(i => i.Text));
        history.MovePinned(a.Id, 99);
        Assert.Equal(["c", "b", "a"], history.Pinned.Select(i => i.Text));
        history.SetPinned(b.Id, false);
        Assert.Equal(["c", "a"], history.Pinned.Select(i => i.Text));
    }

    [Fact]
    public void Clearing_keeps_pinned_items()
    {
        var history = new ClipHistory();
        var a = history.Add(Text("a")).Top;
        history.Add(Text("b"));
        history.SetPinned(a.Id, true);
        Assert.Single(history.ClearUnpinned());
        Assert.Equal([a], history.Items);
    }

    [Fact]
    public void Search_matches_every_word_in_any_case()
    {
        ClipItem[] items = [Text("Hello שלום world"), Text("hello there")];
        Assert.Single(ClipHistory.Search(items, "WORLD hello"));
        Assert.Equal(2, ClipHistory.Search(items, " ").Count());
    }

    [Fact]
    public void Survives_saving_and_loading()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var history = new ClipHistory();
        var a = history.Add(Text("a", minutesAgo: 5)).Top;
        history.Add(new ClipItem { Kind = ClipKind.Image, ImageFile = "x.png", Hash = "img", Copied = DateTimeOffset.Now });
        history.SetPinned(a.Id, true);
        history.Save(file);
        var again = ClipHistory.Load(file);
        Assert.Equal(2, again.Items.Count);
        Assert.Equal(ClipKind.Image, again.Items[0].Kind);
        Assert.True(again.Find(a.Id)!.Pinned);
        File.WriteAllText(file, "{ broken");
        Assert.Empty(ClipHistory.Load(file).Items);
        File.Delete(file);
        File.Delete(file + ".bad");
    }
}

public class StoreStartupTests
{
    private const string Manifest = """
        <?xml version="1.0" encoding="utf-8"?>
        <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
                 xmlns:uap5="http://schemas.microsoft.com/appx/manifest/uap/windows10/5"
                 xmlns:desktop="http://schemas.microsoft.com/appx/manifest/desktop/windows10">
          <Applications>
            <Application Id="App" Executable="app.exe">
              <Extensions>
                <uap5:Extension Category="windows.startupTask" Executable="app.exe" EntryPoint="Windows.FullTrustApplication">
                  <uap5:StartupTask TaskId="MyStartup" Enabled="true" DisplayName="My app" />
                </uap5:Extension>
                <uap5:Extension Category="windows.appExecutionAlias" />
              </Extensions>
            </Application>
            <Application Id="Helper">
              <Extensions>
                <desktop:Extension Category="windows.startupTask">
                  <desktop:StartupTask TaskId="HelperTask" Enabled="false" />
                </desktop:Extension>
              </Extensions>
            </Application>
          </Applications>
        </Package>
        """;

    [Fact]
    public void Reads_the_startup_tasks_of_every_app()
    {
        var tasks = StoreStartup.FromManifest("Pkg_abc", Manifest);
        Assert.Equal(2, tasks.Count);
        Assert.Equal("Pkg_abc!App", tasks[0].AppUserModelId);
        Assert.Equal("MyStartup", tasks[0].TaskId);
        Assert.True(tasks[0].EnabledInManifest);
        Assert.Equal("Pkg_abc/HelperTask", tasks[1].Key);
        Assert.False(tasks[1].EnabledInManifest);
        Assert.Empty(StoreStartup.FromManifest("x", "<not xml"));
    }

    [Theory]
    [InlineData(StoreStartup.Enabled, false, false, null, true)]
    [InlineData(StoreStartup.DisabledByUser, true, true, null, false)]
    [InlineData(null, true, true, null, true)]
    [InlineData(null, true, false, null, false)] // never used: does not start by itself
    [InlineData(StoreStartup.Enabled, false, true, false, false)] // the user turned it off in NewDesk
    [InlineData(StoreStartup.DisabledByUser, false, true, true, true)]
    [InlineData(StoreStartup.DisabledByPolicy, true, true, true, false)]
    [InlineData(StoreStartup.EnabledByPolicy, false, false, false, true)]
    public void Decides_whether_to_start(int? state, bool manifest, bool used, bool? choice, bool expected) =>
        Assert.Equal(expected, StoreStartup.ShouldStart(state, manifest, used, choice));
}
