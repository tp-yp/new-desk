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

    private static StartLink Link(string name, string? target, string? folder = null) =>
        new($@"C:\Programs\{name}.lnk", folder, folder, name, target, null);

    [Fact]
    public void Without_explorer_new_programs_are_added_and_removed_ones_go()
    {
        StartApp[] listed =
        [
            App("Old", @"C:\old.exe", @"C:\old.exe"),
            App("Removed", @"C:\removed.exe", @"C:\removed.exe"),
            App("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
            App("Gone", "Some.Gone_8wekyb3d8bbwe!App"),
        ];
        StartLink[] links =
        [
            Link("Old", @"C:\old.exe"), Link("Old, second shortcut", @"C:\old.exe"), Link("New", @"C:\new.exe", "New Suite"),
            Link("Readme", @"C:\readme.txt"), Link("Not there yet", @"C:\later.exe"), Link("Command Prompt", @"C:\cmd.exe", "System Tools"),
            Link("Uninstall New", @"C:\new-setup.exe"), Link("הסר את New", @"C:\new-setup.exe"), Link("Remove New", @"C:\unins000.exe"),
        ];
        var packages = new Dictionary<string, List<StartApp>>
        {
            ["Microsoft.WindowsCalculator_8wekyb3d8bbwe"] = [],
            ["Fresh_8wekyb3d8bbwe"] = [App("Fresh", "Fresh_8wekyb3d8bbwe!App")],
        };
        bool Exists(string p) => p is @"C:\old.exe" or @"C:\new.exe" or @"C:\cmd.exe" or @"C:\readme.txt" or @"C:\new-setup.exe" or @"C:\unins000.exe";

        var now = StartLayout.CatchUp(StartLayout.Assign(listed, links), links, packages, Exists);
        Assert.Equal(["Old", "Calculator", "New", "Fresh"], now.Select(a => a.Name));
        var added = now.Single(a => a.Name == "New");
        Assert.Equal(@"C:\Programs\New.lnk", added.LaunchPath);
        Assert.Equal("New Suite", added.Folder);
        Assert.Null(added.ToPin().AppUserModelId);

        // Without the package list, Store apps are left as they are.
        Assert.Contains(StartLayout.CatchUp(listed, links, null, Exists), a => a.Name == "Gone");
    }

    [Fact]
    public void Pins_move_from_the_shortcut_to_windows_id()
    {
        const string link = @"C:\Programs\New.lnk";
        List<StartPin> pins = [StartPin.App("a"), StartPin.App(link), StartPin.Folder("f", ["b", link])];
        // Still only known by its shortcut: nothing to do.
        Assert.Same(pins, StartLayout.AdoptIds(pins, [new StartApp(link, "New", null, null, link)]));
        var moved = StartLayout.AdoptIds(pins, [new StartApp("New.Id", "New", null, null, link)]);
        Assert.Equal("New.Id", moved[1].AppId);
        Assert.Equal(["b", "New.Id"], moved[2].Apps);
    }

    [Fact]
    public void Default_pins_are_the_installed_ones_with_files_first()
    {
        var installed = new[] { App("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"), App("Edge", "MSEdge"), App("Files", "Files_abc!App") };
        Assert.Equal(["Files_abc!App", "MSEdge", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"], StartPinList.DefaultsFor(installed).Select(p => p.AppId));
    }

    [Fact]
    public void Start_pins_round_trip()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        Assert.Null(StartPinList.Load(file));
        // The first format was a plain list of IDs; it must still load.
        File.WriteAllText(file, "[\"a\", \"b\"]");
        Assert.Equal(["a", "b"], StartPinList.Load(file)!.Select(p => p.AppId));
        StartPinList.Save(file, [StartPin.App("a"), StartPin.Folder("כלים", ["b", "c"])]);
        var loaded = StartPinList.Load(file)!;
        Assert.Equal("a", loaded[0].AppId);
        Assert.Equal("כלים", loaded[1].FolderName);
        Assert.Equal(["b", "c"], loaded[1].Apps);
        File.WriteAllText(file, "{broken");
        Assert.Empty(StartPinList.Load(file)!);
        File.Delete(file);
        File.Delete(file + ".bad");
    }
}

public class StartLayoutTests
{
    private static StartLink Link(string name, string? top, string? target = null, string? appId = null) =>
        new($@"C:\Start\{top}\{name}.lnk", top, top is null ? null : top + " (shown)", name, target, appId);

    [Fact]
    public void Programs_get_their_folder_and_windows_tools_are_hidden()
    {
        StartApp[] apps =
        [
            new("{guid}\\7zFM.exe", "7-Zip File Manager", @"C:\7-Zip\7zFM.exe", null),
            new("Microsoft.AutoGenerated.{X}", "Run", null, null),
            new("MSEdge", "Microsoft Edge", null, null),
            new("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "Calculator", null, null),
            new("Lonely", "Not in Start", null, null),
        ];
        StartLink[] links =
        [
            Link("7-Zip File Manager", "7-Zip", @"C:\7-Zip\7zFM.exe"),
            Link("Run", "System Tools"),
            Link("Microsoft Edge", null, @"C:\Edge\msedge.exe", "MSEdge"),
            Link("Calculator", "Accessories"),
        ];
        var result = StartLayout.Assign(apps, links).ToDictionary(a => a.Name);

        Assert.Equal("7-Zip (shown)", result["7-Zip File Manager"].Folder);
        Assert.True(result["Run"].Hidden);
        Assert.Null(result["Run"].Folder);
        Assert.Equal(@"C:\Start\\Microsoft Edge.lnk", result["Microsoft Edge"].LinkPath);
        Assert.Equal(@"C:\Edge\msedge.exe", result["Microsoft Edge"].TargetPath);
        Assert.Null(result["Microsoft Edge"].Folder);
        // Store apps are never matched to shortcuts, so a same-named shortcut can't hide them.
        Assert.False(result["Calculator"].Hidden);
        Assert.Null(result["Not in Start"].LinkPath);
    }

    [Fact]
    public void Same_name_shortcuts_are_told_apart_by_target()
    {
        StartApp[] apps = [new("a", "Help", @"C:\B\help.exe", null)];
        StartLink[] links = [Link("Help", "A", @"C:\A\help.exe"), Link("Help", "B", @"C:\B\help.exe")];
        Assert.Equal("B (shown)", StartLayout.Assign(apps, links).Single().Folder);
    }
}

public class StartPinTests
{
    private static List<StartPin> Pins(params StartPin[] pins) => [.. pins];
    private static string Show(List<StartPin> pins) =>
        string.Join(" ", pins.Select(p => p.IsFolder ? $"{p.FolderName}[{string.Join(",", p.Apps!)}]" : p.AppId));

    [Fact]
    public void Dropping_on_a_program_makes_a_folder_in_its_place()
    {
        var pins = Pins(StartPin.App("a"), StartPin.App("b"), StartPin.App("c"));
        Assert.Equal("a F[c,b]", Show(StartPinList.Group(pins, "b", pins[2], "F")));
        Assert.Equal("F[a,c] b", Show(StartPinList.Group(pins, "c", pins[0], "F")));
    }

    [Fact]
    public void Dropping_on_a_folder_adds_to_it_and_a_folder_left_with_one_program_dissolves()
    {
        var folder = StartPin.Folder("F", ["x", "y"]);
        var pins = Pins(StartPin.App("a"), folder, StartPin.Folder("G", ["p", "q"]));
        Assert.Equal("F[x,y,a] G[p,q]", Show(StartPinList.Group(pins, "a", folder, "new")));
        Assert.Equal("a F[x,y,p] q", Show(StartPinList.Group(pins, "p", folder, "new")));
        Assert.Same(pins, StartPinList.Group(pins, "x", folder, "new"));
    }

    [Fact]
    public void Take_out_unpin_rename_ungroup_and_move()
    {
        var folder = StartPin.Folder("F", ["x", "y", "z"]);
        var pins = Pins(StartPin.App("a"), folder);
        Assert.Equal("a F[x,z] y", Show(StartPinList.TakeOut(pins, "y")));
        Assert.Equal("a F[x,y]", Show(StartPinList.Unpin(pins, "z")));
        Assert.Equal("a", Show(StartPinList.Unpin(StartPinList.Unpin(StartPinList.Unpin(pins, "z"), "y"), "x")));
        Assert.Equal("a G[x,y,z]", Show(StartPinList.Rename(pins, folder, "G")));
        Assert.Equal("a x y z", Show(StartPinList.Ungroup(pins, folder)));
        Assert.Equal("F[x,y,z] a", Show(StartPinList.MoveToFront(pins, folder)));
        Assert.True(StartPinList.IsPinned(pins, "Y"));
        Assert.Equal("a F[x,y,z] b", Show(StartPinList.Pin(StartPinList.Pin(pins, "b"), "x")));
        Assert.Equal("N[a] F[x,y,z]", Show(StartPinList.NewFolder(pins, "a", "N")));
    }
}
