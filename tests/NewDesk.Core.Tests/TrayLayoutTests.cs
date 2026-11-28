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
        Assert.Equal("title:my tool", TrayLayout.KeyOf(null, Guid.Empty, "My Tool\nrunning"));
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

public class ToastPayloadTests
{
    [Fact]
    public void Reads_title_body_and_protocol_launch()
    {
        var xml = """
            <toast activationType="protocol" launch="https://example.com/mail/1">
              <visual><binding template="ToastGeneric">
                <text>Dana</text><text>Lunch?</text><text>Tomorrow at 12</text>
                <image placement="appLogoOverride" src="x.png"/>
              </binding></visual>
              <actions><action content="Reply" arguments="r"/></actions>
            </toast>
            """;
        var t = ToastPayload.Parse(xml)!;
        Assert.Equal("Dana", t.Title);
        Assert.Equal("Lunch?" + Environment.NewLine + "Tomorrow at 12", t.Body);
        Assert.Equal("https://example.com/mail/1", t.LaunchUri);
    }

    [Fact]
    public void Foreground_launch_is_not_a_link_and_bad_xml_is_null()
    {
        var t = ToastPayload.Parse("<toast launch=\"action=open\"><visual><binding template=\"ToastText01\"><text id=\"1\">Hi</text></binding></visual></toast>")!;
        Assert.Equal("Hi", t.Title);
        Assert.Equal("", t.Body);
        Assert.Null(t.LaunchUri);
        Assert.Null(ToastPayload.Parse("<tile/>"));
        Assert.Null(ToastPayload.Parse("not xml"));
        Assert.Null(ToastPayload.Parse("<toast><visual><binding/></visual></toast>"));
    }

    [Fact]
    public void File_time_round_trips()
    {
        var when = new DateTime(2026, 11, 29, 1, 0, 0, DateTimeKind.Local);
        Assert.Equal(when, ToastPayload.FromFileTime(when.ToFileTimeUtc()));
    }
}
