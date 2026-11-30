using Xunit;

namespace NewDesk.Core.Tests;

public class DrawerLayoutTests
{
    private static StartApp App(string name, string? folder = null, bool hidden = false) => new(name.ToLowerInvariant(), name, null, null, Folder: folder, Hidden: hidden);

    private static readonly StartApp[] Apps =
    [
        App("Notepad"),
        App("Calculator"),
        App("Run", hidden: true),
        App("Command Prompt", hidden: true),
        App("7-Zip File Manager", "7-Zip"),
        App("7-Zip Help", "7-Zip"),
        App("Lonely", "Vendor"),
    ];

    private static string Show(IEnumerable<StartPin> pins) =>
        string.Join(" | ", pins.Select(p => p.IsFolder ? $"[{p.FolderName}: {string.Join(", ", p.Apps!)}]" : p.AppId));

    [Fact]
    public void Defaults_make_folders_for_start_folders_and_windows_tools_sorted_by_name()
    {
        var layout = DrawerLayout.Defaults(Apps, "Windows Tools");
        Assert.Equal("[7-Zip: 7-zip file manager, 7-zip help] | calculator | lonely | notepad | [Windows Tools: command prompt, run]", Show(layout));
    }

    [Fact]
    public void Merge_puts_new_programs_into_their_folder_or_in_name_order()
    {
        var layout = DrawerLayout.Defaults(Apps, "Tools");
        var more = Apps.Concat([App("Event Viewer", hidden: true), App("7-Zip Uninstall", "7-Zip"), App("Maps")]).ToList();
        var merged = DrawerLayout.Merge(layout, more, "Tools");
        Assert.Equal("[7-Zip: 7-zip file manager, 7-zip help, 7-zip uninstall] | calculator | lonely | maps | notepad | [Tools: command prompt, run, event viewer]", Show(merged));
        Assert.Same(merged, DrawerLayout.Merge(merged, more, "Tools"));
    }

    [Fact]
    public void Merge_keeps_programs_that_are_gone()
    {
        var layout = DrawerLayout.Defaults(Apps, "Tools");
        Assert.Same(layout, DrawerLayout.Merge(layout, Apps.Take(2).ToList(), "Tools"));
    }

    [Fact]
    public void Move_puts_a_program_before_or_after_another()
    {
        List<StartPin> layout = [StartPin.App("a"), StartPin.App("b"), StartPin.App("c")];
        Assert.Equal("c | a | b", Show(DrawerLayout.Move(layout, "c", null, StartPin.App("a"), after: false)));
        Assert.Equal("b | c | a", Show(DrawerLayout.Move(layout, "a", null, StartPin.App("c"), after: true)));
        Assert.Same(layout, DrawerLayout.Move(layout, "a", null, StartPin.App("a"), after: true));
    }

    [Fact]
    public void Move_takes_a_program_out_of_its_folder_and_moves_whole_folders()
    {
        var folder = StartPin.Folder("F", ["x", "y"]);
        List<StartPin> layout = [StartPin.App("a"), folder, StartPin.App("b")];
        Assert.Equal("a | y | b | x", Show(DrawerLayout.Move(layout, "x", null, StartPin.App("b"), after: true)));
        Assert.Equal("[F: x, y] | a | b", Show(DrawerLayout.Move(layout, null, folder, StartPin.App("a"), after: false)));
    }
}
