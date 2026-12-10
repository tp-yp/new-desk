namespace NewDesk.Core;

/// <summary>
/// The desktop's grid for widgets, separate from the icons' grid: square cells with a gap between them
/// and a margin from the screen's edges, as on Android's home screen. A widget takes a whole number of
/// cells each way (1×1, 2×1, 2×2…), so widgets line up with each other and never sit on the edge.
/// Positions count from the reading-start edge (the right in Hebrew) and the top.
/// </summary>
public readonly record struct WidgetGrid(double Cell, double Gap, double Margin)
{
    /// <summary>The desktop's usual grid. (Without this, <c>new WidgetGrid()</c> of a struct would be all zeros.)</summary>
    public WidgetGrid() : this(96, 12, 20)
    {
    }

    public double Pitch => Cell + Gap;

    /// <summary>The length of <paramref name="cells"/> cells and the gaps between them.</summary>
    public double LengthOf(int cells) => Math.Max(1, cells) * Cell + (Math.Max(1, cells) - 1) * Gap;

    /// <summary>How many cells a length comes nearest to (at least one).</summary>
    public int CellsOf(double length) => Math.Max(1, (int)Math.Round((length + Gap) / Pitch));

    /// <summary>How many whole cells fit along an edge of <paramref name="area"/> (at least one).</summary>
    public int CountIn(double area) => Math.Max(1, (int)Math.Floor((area - 2 * Margin + Gap) / Pitch));

    /// <summary>A length snapped to whole cells, no more than fit in <paramref name="area"/>.</summary>
    public double SnapLength(double length, double area) => LengthOf(Math.Min(CellsOf(length), CountIn(area)));

    /// <summary>
    /// The start of the cell nearest to <paramref name="start"/> where something <paramref name="length"/>
    /// long still fits inside <paramref name="area"/>.
    /// </summary>
    public double SnapStart(double start, double length, double area)
    {
        var last = Math.Max(0, CountIn(area) - CellsOf(length));
        var index = Math.Clamp((int)Math.Round((start - Margin) / Pitch), 0, last);
        return Margin + index * Pitch;
    }
}

/// <summary>
/// The widgets board's layout: columns of equal width, and each widget takes some of them (a small
/// square takes one or two, a wide one all of them). Widgets go in the user's order, each to the
/// highest free place where it fits, so two small ones sit side by side and a short one fills the
/// space next to a tall one.
/// </summary>
public static class BoardLayout
{
    /// <summary>The width a board column aims at; the board is widened or narrowed a whole column at a time.</summary>
    public const double ColumnWidth = 88;

    public const double Gap = 8;

    public const int MinColumns = 2;

    public const int MaxColumns = 16;

    public const int DefaultColumns = 4;

    /// <summary>How many columns the board has at a width of its widgets' area.</summary>
    public static int ColumnsIn(double width) =>
        Math.Clamp((int)Math.Round((width + Gap) / (ColumnWidth + Gap)), MinColumns, MaxColumns);

    /// <summary>The widgets' area width that <paramref name="columns"/> columns take.</summary>
    public static double WidthOf(int columns) => columns * ColumnWidth + (columns - 1) * Gap;

    /// <summary>The width of one column when <paramref name="columns"/> share <paramref name="width"/>.</summary>
    public static double UnitIn(double width, int columns) => Math.Max(1, (width - (columns - 1) * Gap) / columns);

    /// <summary>How many columns a dragged width comes nearest to, from one to all of them.</summary>
    public static int SpanOf(double width, double unit, int columns) =>
        Math.Clamp((int)Math.Round((width + Gap) / (unit + Gap)), 1, Math.Max(1, columns));

    /// <summary>
    /// Places parts of the given spans and heights. Returns each one's column and top, in order.
    /// Each part goes to the highest spot where its columns are free (the earliest column on a tie).
    /// </summary>
    public static List<(int Column, double Top)> Place(IReadOnlyList<(int Span, double Height)> parts, int columns)
    {
        columns = Math.Max(1, columns);
        var bottoms = new double[columns];
        var result = new List<(int, double)>(parts.Count);
        foreach (var (wanted, height) in parts)
        {
            var span = Math.Clamp(wanted, 1, columns);
            var best = 0;
            var bestTop = double.MaxValue;
            for (var c = 0; c + span <= columns; c++)
            {
                var top = 0.0;
                for (var k = c; k < c + span; k++) top = Math.Max(top, bottoms[k]);
                if (top < bestTop - 0.5)
                {
                    bestTop = top;
                    best = c;
                }
            }
            result.Add((best, bestTop));
            // A part that shows nothing (hidden) takes no room.
            if (height <= 0) continue;
            for (var k = best; k < best + span; k++) bottoms[k] = bestTop + height + Gap;
        }
        return result;
    }
}
