using Xunit;

namespace NewDesk.Core.Tests;

public class TrayLayoutTests
{
    [Fact]
    public void Key_prefers_program_path_then_guid()
    {
        var guid = Guid.Parse("7820ae76-23e3-4229-82c1-e41cb67d5b9c");
        Assert.Equal(@"c:\apps\tool.exe", TrayLayout.KeyOf(@"C:\Apps\Tool.exe", guid));
        Assert.Equal("7820ae76-23e3-4229-82c1-e41cb67d5b9c", TrayLayout.KeyOf(null, guid));
        Assert.Null(TrayLayout.KeyOf("  ", Guid.Empty));
    }

    [Fact]
    public void Save_and_load_round_trip_and_missing_file_is_null()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        Assert.Null(TrayLayout.Load(file));
        TrayLayout.Save(file, [@"c:\b.exe", @"C:\A.exe"]);
        var loaded = TrayLayout.Load(file)!;
        Assert.Contains(@"c:\a.exe", loaded);
        Assert.Contains(@"c:\b.exe", loaded);
        File.Delete(file);
    }

    [Fact]
    public void Damaged_file_loads_empty()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        File.WriteAllText(file, "[ broken");
        Assert.Empty(TrayLayout.Load(file)!);
        File.Delete(file);
        File.Delete(file + ".bad");
    }

    [Fact]
    public void Known_folder_guid_is_replaced_by_the_folder()
    {
        var programFiles = Guid.Parse("6D809377-6AF0-444B-8957-A3773F02200E");
        string? Resolve(Guid g) => g == programFiles ? @"C:\Program Files" : null;
        Assert.Equal(@"C:\Program Files\App\app.exe",
            TrayLayout.ExpandKnownFolder(@"{6D809377-6AF0-444B-8957-A3773F02200E}\App\app.exe", Resolve));
        Assert.Equal(@"D:\x.exe", TrayLayout.ExpandKnownFolder(@"D:\x.exe", Resolve));
        Assert.Null(TrayLayout.ExpandKnownFolder(@"{00000000-0000-0000-0000-000000000001}\x.exe", Resolve));
        Assert.Null(TrayLayout.ExpandKnownFolder(null, Resolve));
    }

    [Theory]
    [InlineData(0.5, true, 0)]
    [InlineData(0.0, false, 0)]
    [InlineData(0.2, false, 1)]
    [InlineData(0.5, false, 2)]
    [InlineData(1.0, false, 3)]
    public void Volume_waves(double level, bool muted, int waves) =>
        Assert.Equal(waves, StatusLevels.VolumeWaves(level, muted));

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(5, 4)]
    public void Wifi_arcs(int bars, int arcs) => Assert.Equal(arcs, StatusLevels.WifiArcs(bars));

    [Fact]
    public void Battery_percent_unknown_is_null()
    {
        Assert.Null(StatusLevels.BatteryPercent(255));
        Assert.Equal(42, StatusLevels.BatteryPercent(42));
        Assert.Equal((2, 5), StatusLevels.Remaining(7500));
        Assert.Null(StatusLevels.Remaining(-1));
    }

    [Fact]
    public void Hebrew_date_uses_the_hebrew_calendar()
    {
        var text = HebrewDate.Format(new DateTime(2026, 11, 29));
        if (text is null) return; // no ICU culture data on this machine
        Assert.Contains("כסלו", text);
    }
}
