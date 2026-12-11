using Xunit;

namespace NewDesk.Core.Tests;

public class IconGridTests
{
    private static IconGrid Grid(int rows, params (string, int, int)[] saved)
    {
        var grid = new IconGrid(saved.ToDictionary(s => s.Item1, s => new Cell(s.Item2, s.Item3)));
        grid.SetRows(rows);
        return grid;
    }

    [Fact]
    public void New_icons_fill_columns_top_to_bottom()
    {
        var grid = Grid(2);
        Assert.Equal(new Cell(0, 0), grid.CellOf("a"));
        Assert.Equal(new Cell(0, 1), grid.CellOf("b"));
        Assert.Equal(new Cell(1, 0), grid.CellOf("c"));
        Assert.Equal(new Cell(0, 0), grid.CellOf("A")); // names ignore case, like Windows
    }

    [Fact]
    public void Saved_cells_are_kept_and_skipped()
    {
        var grid = Grid(3, ("x", 0, 0), ("y", 0, 2));
        Assert.Equal(new Cell(0, 1), grid.CellOf("new"));
        Assert.Equal(new Cell(0, 2), grid.CellOf("y"));
    }

    [Fact]
    public void Wanted_cell_is_used_when_free_else_nearest()
    {
        var grid = Grid(4, ("x", 3, 1));
        Assert.Equal(new Cell(5, 2), grid.CellOf("dropped", new Cell(5, 2)));
        Assert.Equal(new Cell(3, 0), grid.CellOf("other", new Cell(3, 1)));
    }

    [Fact]
    public void Moving_onto_an_icon_pushes_it_to_the_nearest_free_cell()
    {
        var grid = Grid(3, ("a", 0, 0), ("b", 0, 1));
        grid.Move([("a", new Cell(0, 1))]);
        Assert.Equal(new Cell(0, 1), grid.CellOf("a"));
        Assert.Equal(new Cell(0, 0), grid.CellOf("b")); // a's old cell was the nearest free one
    }

    [Fact]
    public void Group_moves_keep_every_icon_on_its_own_cell()
    {
        var grid = Grid(3, ("a", 0, 0), ("b", 0, 1), ("c", 2, 2));
        grid.Move([("a", new Cell(2, 1)), ("b", new Cell(2, 2))]);
        var cells = new[] { "a", "b", "c" }.Select(k => grid.CellOf(k)).ToList();
        Assert.Equal(new Cell(2, 1), cells[0]);
        Assert.Equal(new Cell(2, 2), cells[1]);
        Assert.Equal(3, cells.Distinct().Count());
    }

    [Fact]
    public void Drop_below_the_last_row_lands_on_the_last_row()
    {
        var grid = Grid(2);
        grid.CellOf("a");
        grid.Move([("a", new Cell(1, 9))]);
        Assert.Equal(new Cell(1, 1), grid.CellOf("a"));
    }

    [Fact]
    public void Smaller_screen_replaces_icons_that_no_longer_fit()
    {
        var grid = Grid(5, ("low", 0, 4));
        grid.SetRows(3);
        Assert.False(grid.Has("low"));
        Assert.Equal(new Cell(0, 0), grid.CellOf("low"));
    }

    [Fact]
    public void Rename_keeps_the_cell_and_forget_frees_it()
    {
        var grid = Grid(3, ("old.txt", 2, 1));
        grid.Rename("old.txt", "new.txt");
        Assert.Equal(new Cell(2, 1), grid.CellOf("new.txt"));
        grid.Forget("new.txt");
        Assert.Equal(new Cell(2, 1), grid.CellOf("again", new Cell(2, 1)));
    }

    [Fact]
    public void File_round_trip_and_damage()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        Assert.Empty(IconGridFile.Load(file));
        IconGridFile.Save(file, new Dictionary<string, IReadOnlyDictionary<string, Cell>> { [@"c:\x"] = new Dictionary<string, Cell> { ["a.txt"] = new(3, 4) } });
        Assert.Equal(new Cell(3, 4), IconGridFile.Load(file)[@"C:\X"]["A.TXT"]);
        File.WriteAllText(file, "[1,2");
        Assert.Empty(IconGridFile.Load(file));
        File.Delete(file);
    }

    [Fact]
    public void Free_spots_keep_a_cell_and_never_push_others()
    {
        var grid = Grid(3, ("a", 0, 0), ("b", 0, 1));
        grid.MoveFree([("c", new Cell(0, 0), new FreeSpot(10, 20))]);
        Assert.Equal(new Cell(0, 0), grid.CellOf("a"));
        Assert.Equal(new FreeSpot(10, 20), grid.FreeOf("c"));
        Assert.NotEqual(new Cell(0, 0), grid.CellOf("c"));
        Assert.NotEqual(grid.CellOf("b"), grid.CellOf("c"));
        // A new icon does not land in the cell the free icon reserved.
        var reserved = grid.CellOf("c");
        Assert.NotEqual(reserved, grid.CellOf("d"));
    }

    [Fact]
    public void Snapped_move_puts_a_free_icon_back_on_the_grid()
    {
        var grid = Grid(3);
        grid.MoveFree([("a", new Cell(2, 2), new FreeSpot(300, 250))]);
        grid.Move([("a", new Cell(1, 1))]);
        Assert.Null(grid.FreeOf("a"));
        Assert.Equal(new Cell(1, 1), grid.CellOf("a"));
    }

    [Fact]
    public void Free_spot_follows_rename_and_goes_with_forget()
    {
        var grid = new IconGrid(null, new Dictionary<string, FreeSpot> { ["old.txt"] = new(5, 6), ["bad"] = new(-1, 3) });
        grid.SetRows(3);
        Assert.Null(grid.FreeOf("bad"));
        grid.CellOf("old.txt");
        grid.Rename("old.txt", "new.txt");
        Assert.Equal(new FreeSpot(5, 6), grid.FreeOf("new.txt"));
        grid.Forget("new.txt");
        Assert.Null(grid.FreeOf("new.txt"));
    }
}

public class IconGridBlockedTests
{
    [Fact]
    public void New_icons_skip_cells_under_widgets()
    {
        var grid = new IconGrid();
        grid.SetRows(3);
        grid.Blocked = c => c.Col == 0 && c.Row < 2;
        Assert.Equal(new Cell(0, 2), grid.CellOf("a"));
        Assert.Equal(new Cell(1, 0), grid.CellOf("b"));
    }

    [Fact]
    public void An_icon_dropped_on_a_widget_goes_beside_it()
    {
        var grid = new IconGrid();
        grid.SetRows(4);
        grid.Blocked = c => c.Col == 2 && c.Row == 1;
        grid.CellOf("a");
        grid.Move([("a", new Cell(2, 1))]);
        var cell = grid.CellOf("a");
        Assert.NotEqual(new Cell(2, 1), cell);
        Assert.True(Math.Abs(cell.Col - 2) + Math.Abs(cell.Row - 1) <= 2);
    }
}
