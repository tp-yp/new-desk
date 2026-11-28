using Xunit;

namespace NewDesk.Core.Tests;

public class StartAppTests
{
    private static StartApp App(string name, string? id = null, string? target = null) => new(id ?? name, name, target, null);

    private static readonly StartApp[] Apps =
    [
        App("Visual Studio Code"),
        App("Notepad"),
        App("Microsoft Edge", "MSEdge"),
        App("Code Writer"),
        App("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
        App("מחשבון עברי"),
    ];

    [Fact]
    public void Name_start_beats_word_start_beats_initials_beats_anywhere()
    {
        Assert.Equal(["Code Writer", "Visual Studio Code"], AppSearch.Find(Apps, "code").Select(a => a.Name));
        Assert.Equal("Visual Studio Code", AppSearch.Find(Apps, "vsc").Single().Name);
        Assert.Equal("Calculator", AppSearch.Find(Apps, "ulat").Single().Name);
        Assert.Equal("Microsoft Edge", AppSearch.Find(Apps, "  EDGE ").Single().Name);
    }

    [Fact]
    public void Hebrew_names_are_found_and_empty_text_finds_nothing()
    {
        Assert.Equal("מחשבון עברי", AppSearch.Find(Apps, "עבר").Single().Name);
        Assert.Empty(AppSearch.Find(Apps, " "));
        Assert.Empty(AppSearch.Find(Apps, "zzz"));
    }

    [Fact]
    public void Groups_by_first_letter_and_symbols_go_under_hash()
    {
        Assert.Equal("N", AppSearch.GroupOf("notepad"));
        Assert.Equal("מ", AppSearch.GroupOf("מחשבון"));
        Assert.Equal("#", AppSearch.GroupOf("7-Zip"));
    }

    [Fact]
    public void Clean_drops_repeats_and_sorts()
    {
        var cleaned = AppSearch.Clean([App("b"), App("a"), App("a"), App("a", "other"), App(" ", "blank")]);
        Assert.Equal(["a", "a", "b"], cleaned.Select(a => a.Name));
        var same = AppSearch.Clean([App("Tool", "x", @"C:\t.exe"), App("Tool", "y", @"C:\t.exe")]);
        Assert.Single(same);
    }

    [Fact]
    public void Pins_for_the_taskbar_keep_ids_that_windows_carry()
    {
        var store = App("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App").ToPin();
        Assert.Equal(@"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", store.LaunchPath);
        Assert.Equal("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", store.AppUserModelId);

        var byPath = App("Tool", @"{6D809377-6AF0-444B-8957-A3773F02200E}\Tool\tool.exe", @"C:\Program Files\Tool\tool.exe").ToPin();
        Assert.Null(byPath.AppUserModelId);
        Assert.Equal(@"C:\Program Files\Tool\tool.exe", byPath.TargetPath);

        Assert.Equal("MSEdge", App("Edge", "MSEdge", @"C:\edge\msedge.exe").ToPin().AppUserModelId);
    }

    [Fact]
    public void Default_pins_are_the_installed_ones_with_files_first()
    {
        var installed = new[] { App("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"), App("Edge", "MSEdge"), App("Files", "Files_abc!App") };
        Assert.Equal(["Files_abc!App", "MSEdge", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"], StartPinList.DefaultsFor(installed));
    }

    [Fact]
    public void Start_pins_round_trip()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        Assert.Null(StartPinList.Load(file));
        StartPinList.Save(file, ["a", "b"]);
        Assert.Equal(["a", "b"], StartPinList.Load(file));
        File.WriteAllText(file, "{broken");
        Assert.Empty(StartPinList.Load(file)!);
        File.Delete(file);
        File.Delete(file + ".bad");
    }
}
