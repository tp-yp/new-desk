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

    private static BoardItem Part(int columns, int rows, int? col = null, int? row = null, bool hidden = false) =>
        new(columns, rows, col is { } c && row is { } r ? new BoardSpot(c, r) : null, hidden);

    [Fact]
    public void Two_small_widgets_share_a_row()
    {
        var spots = BoardLayout.Pack([Part(4, 2), Part(2, 1), Part(2, 4), Part(2, 1)], 4);
        Assert.Equal(new BoardSpot(0, 0), spots[0]);
        Assert.Equal(new BoardSpot(0, 2), spots[1]);
        Assert.Equal(new BoardSpot(2, 2), spots[2]);
        // The fourth fills the space under the short one, beside the tall one.
        Assert.Equal(new BoardSpot(0, 3), spots[3]);
    }

    [Fact]
    public void A_wider_board_fits_more_side_by_side()
    {
        var spots = BoardLayout.Pack([Part(4, 3), Part(4, 3), Part(2, 2)], 8);
        Assert.Equal(new BoardSpot(0, 0), spots[0]);
        Assert.Equal(new BoardSpot(4, 0), spots[1]);
        Assert.Equal(new BoardSpot(0, 3), spots[2]);
    }

    [Fact]
    public void A_hidden_part_takes_no_room()
    {
        var spots = BoardLayout.Pack([Part(4, 2, hidden: true), Part(2, 1)], 4);
        Assert.Equal(new BoardSpot(0, 0), spots[1]);
    }

    [Fact]
    public void A_pinned_part_keeps_its_place_and_others_flow_around_it()
    {
        var spots = BoardLayout.Pack([Part(4, 2), Part(2, 2, col: 2, row: 0), Part(2, 1)], 4);
        Assert.Equal(new BoardSpot(2, 0), spots[1]);
        // The wide one can't share the top rows with it: it goes below.
        Assert.Equal(new BoardSpot(0, 2), spots[0]);
        Assert.Equal(new BoardSpot(0, 0), spots[2]);
    }

    [Fact]
    public void A_narrower_board_moves_a_pinned_part_in()
    {
        var spots = BoardLayout.Pack([Part(2, 2, col: 6, row: 0)], 4);
        Assert.Equal(new BoardSpot(2, 0), spots[0]);
    }

    [Fact]
    public void Parts_never_overlap()
    {
        var items = new[] { Part(4, 3), Part(2, 2, 0, 0), Part(3, 2, 1, 1), Part(1, 1), Part(2, 5), Part(4, 1, 0, 4) };
        foreach (var columns in new[] { 2, 3, 4, 6, 8 })
        {
            var spots = BoardLayout.Pack(items, columns);
            var cells = new HashSet<(int, int)>();
            for (var i = 0; i < items.Length; i++)
            {
                var span = Math.Min(items[i].Columns, columns);
                Assert.True(spots[i].Column + span <= columns);
                for (var c = 0; c < span; c++)
                    for (var r = 0; r < items[i].Rows; r++)
                        Assert.True(cells.Add((spots[i].Column + c, spots[i].Row + r)), $"overlap at {columns} columns");
            }
        }
    }

    [Fact]
    public void Rows_cover_the_content()
    {
        Assert.Equal(1, BoardLayout.RowsFor(10));
        Assert.Equal(1, BoardLayout.RowsFor(40));
        Assert.Equal(2, BoardLayout.RowsFor(41));
        Assert.Equal(2, BoardLayout.RowsNear(80));
        Assert.Equal(88, BoardLayout.HeightOf(2));
    }

    [Fact]
    public void A_drop_shrinks_the_part_to_the_free_place()
    {
        // A wide part dropped at the start of a row that has a pinned part two columns in: it becomes two wide.
        var items = new[] { Part(4, 2), Part(2, 2, 2, 5) };
        var spots = BoardLayout.Pack(items, 4);
        var (spot, columns, rows, unpinned) = BoardLayout.Drop(items, spots, 0, new BoardSpot(0, 5), 4);
        Assert.Equal(new BoardSpot(0, 5), spot);
        Assert.Equal(2, columns);
        Assert.Equal(2, rows);
        Assert.Empty(unpinned);
    }

    [Fact]
    public void A_drop_on_a_pinned_part_takes_its_place()
    {
        var items = new[] { Part(2, 2), Part(2, 2, 2, 0) };
        var spots = BoardLayout.Pack(items, 4);
        var (spot, _, _, unpinned) = BoardLayout.Drop(items, spots, 0, new BoardSpot(3, 1), 4);
        Assert.Equal(new BoardSpot(2, 1), spot);
        Assert.Equal([1], unpinned);
    }

    [Fact]
    public void A_widget_finds_the_nearest_place_off_the_icons()
    {
        var icons = new List<Box> { new(0, 0, 100, 100), new(0, 100, 100, 100) };
        var wanted = new Box(50, 50, 200, 200);
        var place = WidgetPlacement.Nearest(wanted, icons, 1000, 800, WidgetPlacement.Steps(1000, 200, 10), WidgetPlacement.Steps(800, 200, 10));
        Assert.NotNull(place);
        Assert.Equal(100, place!.Value.X);
        Assert.Equal(50, place.Value.Y);
        Assert.Null(WidgetPlacement.Nearest(new Box(0, 0, 900, 900), icons, 1000, 800, [0, 100], [0]));
    }

    [Fact]
    public void Currency_rates_are_read_in_shekels()
    {
        var boi = """{"exchangeRates":[{"key":"USD","currentExchangeRate":3.65,"currentChange":-0.3,"unit":1},{"key":"JPY","currentExchangeRate":2.4,"currentChange":0.1,"unit":100}]}""";
        var rates = CurrencyRates.ParseBankOfIsrael(boi);
        Assert.Equal(3.65, rates.Single(r => r.Code == "USD").Shekels, 3);
        Assert.Equal(0.024, rates.Single(r => r.Code == "JPY").Shekels, 4);
        var open = """{"result":"success","rates":{"USD":1,"ILS":3.6,"EUR":0.9}}""";
        var fromDollar = CurrencyRates.ParseAgainstDollar(open);
        Assert.Equal(3.6, fromDollar.Single(r => r.Code == "USD").Shekels, 3);
        Assert.Equal(4.0, fromDollar.Single(r => r.Code == "EUR").Shekels, 3);
        Assert.Empty(CurrencyRates.ParseBankOfIsrael("<html>"));
    }
}
