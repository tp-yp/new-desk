using NewDesk.Core;
using Xunit;

namespace NewDesk.Core.Tests;

public class WidgetLayoutTests
{
    private static readonly WidgetGrid Grid = new(Cell: 96, Gap: 12, Margin: 20);

    [Fact]
    public void The_default_grid_has_real_cells()
    {
        var grid = new WidgetGrid();
        Assert.Equal(96, grid.Cell);
        Assert.Equal(204, grid.LengthOf(2));
        Assert.Equal(20, grid.SnapStart(-5, 204, 1000));
    }

    [Fact]
    public void Lengths_snap_to_whole_cells()
    {
        Assert.Equal(96, Grid.LengthOf(1));
        Assert.Equal(204, Grid.LengthOf(2));
        Assert.Equal(2, Grid.CellsOf(200));
        Assert.Equal(1, Grid.CellsOf(10));
        Assert.Equal(204, Grid.SnapLength(230, 1000));
    }

    [Fact]
    public void A_widget_never_sits_on_the_edge()
    {
        // Dropped half past the start edge: it goes to the first cell, a margin away from the edge.
        Assert.Equal(20, Grid.SnapStart(-40, 204, 1000));
        Assert.Equal(20 + 108, Grid.SnapStart(130, 204, 1000));
        // Dropped past the far edge: the last cell it still fits in.
        var count = Grid.CountIn(1000);
        Assert.Equal(20 + (count - 2) * 108, Grid.SnapStart(990, 204, 1000));
        Assert.True(Grid.SnapStart(990, 204, 1000) + 204 <= 1000 - 20);
    }

    [Fact]
    public void Board_columns_follow_the_width()
    {
        Assert.Equal(4, BoardLayout.ColumnsIn(BoardLayout.WidthOf(4)));
        Assert.Equal(6, BoardLayout.ColumnsIn(BoardLayout.WidthOf(6) + 20));
        Assert.Equal(BoardLayout.MinColumns, BoardLayout.ColumnsIn(10));
        Assert.Equal(2, BoardLayout.SpanOf(180, 88, 4));
        Assert.Equal(4, BoardLayout.SpanOf(999, 88, 4));
        Assert.Equal(1, BoardLayout.SpanOf(5, 88, 4));
    }

    [Fact]
    public void Two_small_widgets_share_a_row()
    {
        var places = BoardLayout.Place([(4, 100), (2, 50), (2, 200), (2, 50)], 4);
        Assert.Equal((0, 0.0), places[0]);
        Assert.Equal((0, 108.0), places[1]);
        Assert.Equal((2, 108.0), places[2]);
        // The fourth fills the space under the short one, beside the tall one.
        Assert.Equal((0, 166.0), places[3]);
    }

    [Fact]
    public void A_wider_board_fits_more_side_by_side()
    {
        var places = BoardLayout.Place([(4, 100), (4, 100), (2, 80)], 8);
        Assert.Equal((0, 0.0), places[0]);
        Assert.Equal((4, 0.0), places[1]);
        Assert.Equal((0, 108.0), places[2]);
    }

    [Fact]
    public void A_hidden_part_takes_no_room()
    {
        var places = BoardLayout.Place([(4, 0), (2, 50)], 4);
        Assert.Equal((0, 0.0), places[1]);
    }
}
