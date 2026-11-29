using System.Text;
using Xunit;

namespace NewDesk.Core.Tests;

public class PinTests
{
    private static readonly PinnedApp Chrome = new(@"C:\pins\Chrome.lnk", "Chrome", @"C:\Chrome\chrome.exe", "Chrome");
    private static readonly PinnedApp Notepad = new(@"C:\Windows\notepad.exe", null, @"C:\Windows\notepad.exe", "Notepad");
    private static readonly PinnedApp Store = new(@"shell:AppsFolder\Microsoft.WindowsStore_8wekyb3d8bbwe!App", "Microsoft.WindowsStore_8wekyb3d8bbwe!App", null, "Store");

    [Fact]
    public void Matches_by_id_first_then_by_executable()
    {
        PinnedApp[] pins = [Notepad, Chrome, Store];
        Assert.Equal(1, PinList.IndexOf(pins, "chrome", @"C:\Chrome\chrome.exe"));
        Assert.Equal(0, PinList.IndexOf(pins, null, @"c:\windows\NOTEPAD.EXE"));
        Assert.Equal(2, PinList.IndexOf(pins, "Microsoft.WindowsStore_8wekyb3d8bbwe!App", @"C:\Windows\System32\ApplicationFrameHost.exe"));
    }

    [Fact]
    public void A_web_app_with_its_own_id_does_not_match_the_browser_pin() =>
        Assert.Equal(-1, PinList.IndexOf([Chrome], "Chrome._crx_abc", @"C:\Chrome\chrome.exe"));

    [Fact]
    public void Save_and_load_round_trip_and_missing_file_is_null()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        Assert.Null(PinList.Load(file));
        PinList.Save(file, [Chrome, Store]);
        Assert.Equal([Chrome, Store], PinList.Load(file));
        File.Delete(file);
    }

    [Fact]
    public void Damaged_file_loads_empty()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        File.WriteAllText(file, "{ not json");
        Assert.Empty(PinList.Load(file)!);
        File.Delete(file);
        File.Delete(file + ".bad");
    }

    [Fact]
    public void Finds_store_ids_and_shortcut_names_in_pin_data_in_order()
    {
        var data = new byte[] { 0, 1, 2, 3 }
            .Concat(Encoding.Unicode.GetBytes("xx File Explorer.lnk yy"))
            .Concat(new byte[] { 0, 0, 7 })
            .Concat(Encoding.Unicode.GetBytes("Microsoft.WindowsStore_8wekyb3d8bbwe!App"))
            .Concat(new byte[] { 0, 0 })
            .ToArray();
        var store = Assert.Single(PinList.StoreAppIds(data));
        Assert.Equal("Microsoft.WindowsStore_8wekyb3d8bbwe!App", store.AppUserModelId);
        var explorer = PinList.PositionOf(data, "File Explorer.lnk");
        Assert.True(explorer >= 0 && explorer < store.Position);
        Assert.Equal(-1, PinList.PositionOf(data, "Missing.lnk"));
    }
}

public class TaskOrderTests
{
    [Theory]
    // Pinned buttons (the first 3) stay among the pinned ones, the others after them.
    [InlineData(0, 2, 3, 6, 2)]
    [InlineData(0, 5, 3, 6, 2)]
    [InlineData(4, 0, 3, 6, 3)]
    [InlineData(4, 5, 3, 6, 5)]
    [InlineData(5, -1, 3, 6, 3)]
    [InlineData(1, 9, 0, 4, 3)]
    public void Drop_place_is_kept_inside_its_part_of_the_bar(int from, int to, int pinned, int count, int expected) =>
        Assert.Equal(expected, TaskOrder.DropIndex(from, to, pinned, count));

    [Fact]
    public void Moving_a_pin_keeps_the_others_in_order() =>
        Assert.Equal(["b", "c", "a", "d"], TaskOrder.Move(["a", "b", "c", "d"], 0, 2));
}
