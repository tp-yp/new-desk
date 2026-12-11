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
/// The widgets board's layout: a grid of equal columns and rows (as on Android's home screen). Each part
/// takes some columns and some rows. A part the user dragged to a place keeps it (it is pinned there);
/// the rest go in the user's order, each to the first free place from the top, so a wider board fills
/// up side by side and a narrower one stacks them, without gaps or overlaps.
/// </summary>
public static class BoardLayout
{
    /// <summary>The width a board column aims at; the board is widened or narrowed a whole column at a time.</summary>
    public const double ColumnWidth = 88;

    public const double Gap = 8;

    /// <summary>The height of one row of the board's grid (heights go by whole rows).</summary>
    public const double RowHeight = 40;

    public const double RowPitch = RowHeight + Gap;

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

    /// <summary>The height of <paramref name="rows"/> rows and the gaps between them.</summary>
    public static double HeightOf(int rows) => Math.Max(1, rows) * RowPitch - Gap;

    /// <summary>How many rows a dragged height comes nearest to (at least one).</summary>
    public static int RowsNear(double height) => Math.Max(1, (int)Math.Round((height + Gap) / RowPitch));

    /// <summary>How many rows content of this height needs, so none of it is cut (at least one).</summary>
    public static int RowsFor(double height) => Math.Max(1, (int)Math.Ceiling((height + Gap) / RowPitch - 0.02));

    /// <summary>
    /// Places parts of the given sizes (in columns and rows). Pinned parts go first, to their place (moved
    /// in from the far side when the board got narrower); then the others, in order, each to the first free
    /// place from the top (the earliest column on a row). Hidden parts get (0, 0) and take no room.
    /// </summary>
    public static List<BoardSpot> Pack(IReadOnlyList<BoardItem> items, int columns)
    {
        columns = Math.Max(1, columns);
        var taken = new List<bool[]>();
        var result = new BoardSpot[items.Count];
        bool Free(int col, int row, int span, int rows)
        {
            for (var r = row; r < row + rows; r++)
            {
                if (r >= taken.Count) return true;
                for (var c = col; c < col + span; c++)
                    if (taken[r][c]) return false;
            }
            return true;
        }
        void Take(int col, int row, int span, int rows)
        {
            while (taken.Count < row + rows) taken.Add(new bool[columns]);
            for (var r = row; r < row + rows; r++)
                for (var c = col; c < col + span; c++)
                    taken[r][c] = true;
        }

        var flowing = new List<int>();
        // Pinned ones top first, so two that now clash (a narrower board) keep the upper one in place.
        var pinned = Enumerable.Range(0, items.Count)
            .Where(i => !items[i].Hidden && items[i].Pinned is not null)
            .OrderBy(i => items[i].Pinned!.Value.Row).ThenBy(i => items[i].Pinned!.Value.Column);
        foreach (var i in pinned)
        {
            var item = items[i];
            var span = Math.Clamp(item.Columns, 1, columns);
            var rows = Math.Max(1, item.Rows);
            var pin = item.Pinned!.Value;
            var col = Math.Clamp(pin.Column, 0, columns - span);
            var row = Math.Max(0, pin.Row);
            if (Free(col, row, span, rows))
            {
                Take(col, row, span, rows);
                result[i] = new BoardSpot(col, row);
            }
            else flowing.Add(i);
        }
        flowing.AddRange(Enumerable.Range(0, items.Count).Where(i => !items[i].Hidden && items[i].Pinned is null));
        flowing.Sort();
        foreach (var i in flowing)
        {
            var span = Math.Clamp(items[i].Columns, 1, columns);
            var rows = Math.Max(1, items[i].Rows);
            for (var row = 0; ; row++)
            {
                var found = -1;
                for (var col = 0; col + span <= columns; col++)
                    if (Free(col, row, span, rows)) { found = col; break; }
                if (found < 0) continue;
                Take(found, row, span, rows);
                result[i] = new BoardSpot(found, row);
                break;
            }
        }
        return [.. result];
    }

    /// <summary>How many rows the parts take in all.</summary>
    public static int RowsUsed(IReadOnlyList<BoardItem> items, IReadOnlyList<BoardSpot> spots)
    {
        var rows = 0;
        for (var i = 0; i < items.Count; i++)
            if (!items[i].Hidden) rows = Math.Max(rows, spots[i].Row + Math.Max(1, items[i].Rows));
        return rows;
    }

    /// <summary>
    /// A part dropped with its corner on <paramref name="target"/>: where it goes and how big it becomes.
    /// It stays whole on the board (moved in from the far side). A pinned part that only its far end would
    /// cover makes it narrower or shorter, so it fits the free place it was dropped in; pinned parts under
    /// the very spot it was dropped on give up their place (they are no longer pinned, and flow around it).
    /// Returns the part's place and size, and the indexes of the parts that are no longer pinned.
    /// </summary>
    public static (BoardSpot Spot, int Columns, int Rows, List<int> Unpinned) Drop(
        IReadOnlyList<BoardItem> items, IReadOnlyList<BoardSpot> spots, int moving, BoardSpot target, int columns)
    {
        columns = Math.Max(1, columns);
        var span = Math.Clamp(items[moving].Columns, 1, columns);
        var rows = Math.Max(1, items[moving].Rows);
        var col = Math.Clamp(target.Column, 0, columns - span);
        var row = Math.Max(0, target.Row);
        var unpinned = new List<int>();
        for (var i = 0; i < items.Count; i++)
        {
            if (i == moving || items[i].Hidden || items[i].Pinned is null) continue;
            var (c, r) = (spots[i].Column, spots[i].Row);
            var w = Math.Clamp(items[i].Columns, 1, columns);
            var h = Math.Max(1, items[i].Rows);
            if (col >= c + w || c >= col + span || row >= r + h || r >= row + rows) continue; // not in the way
            var underCorner = col >= c && col < c + w && row >= r && row < r + h;
            if (underCorner) { unpinned.Add(i); continue; }
            // Only the far end would cover it: the dropped part gets smaller, to the free place.
            // (narrower or shorter, whichever keeps more of it).
            var narrower = c > col ? (c - col) * rows : 0;
            var shorter = r > row ? span * (r - row) : 0;
            if (narrower == 0 && shorter == 0) unpinned.Add(i);
            else if (narrower >= shorter) span = c - col;
            else rows = r - row;
        }
        return (new BoardSpot(col, row), span, rows, unpinned);
    }
}

/// <summary>A place on the widgets board's grid: column from the reading-start side, row from the top.</summary>
public readonly record struct BoardSpot(int Column, int Row);

/// <summary>A part of the widgets board for <see cref="BoardLayout.Pack"/>: its size in columns and rows, and its pinned place if any.</summary>
public readonly record struct BoardItem(int Columns, int Rows, BoardSpot? Pinned = null, bool Hidden = false);

/// <summary>A rectangle on the desktop, for keeping widgets off the icons.</summary>
public readonly record struct Box(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public bool Overlaps(Box other) =>
        X < other.Right - 0.5 && other.X < Right - 0.5 && Y < other.Bottom - 0.5 && other.Y < Bottom - 0.5;
}

/// <summary>Finds a widget a place on the desktop where it covers no icon and no other widget.</summary>
public static class WidgetPlacement
{
    /// <summary>
    /// Of the places whose corner is one of <paramref name="xs"/> × <paramref name="ys"/>, the one nearest to
    /// <paramref name="wanted"/> where a widget of its size stays inside <paramref name="area"/> and covers
    /// none of <paramref name="blocked"/>. <paramref name="wanted"/> itself when it is free; null when no place is.
    /// </summary>
    public static Box? Nearest(Box wanted, IReadOnlyList<Box> blocked, double areaWidth, double areaHeight, IEnumerable<double> xs, IEnumerable<double> ys)
    {
        bool Fits(Box b) => b.X >= -0.5 && b.Y >= -0.5 && b.Right <= areaWidth + 0.5 && b.Bottom <= areaHeight + 0.5 && !blocked.Any(b.Overlaps);
        if (Fits(wanted)) return wanted;
        // Nearest first: the first place that fits is the answer.
        var ylist = ys.ToList();
        var places = new List<(double Distance, double X, double Y)>();
        foreach (var x in xs)
            foreach (var y in ylist)
                places.Add(((x - wanted.X) * (x - wanted.X) + (y - wanted.Y) * (y - wanted.Y), x, y));
        places.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        foreach (var (_, x, y) in places)
        {
            var box = wanted with { X = x, Y = y };
            if (Fits(box)) return box;
        }
        return null;
    }

    /// <summary>Corner positions every <paramref name="step"/> along an edge, for free placing.</summary>
    public static IEnumerable<double> Steps(double length, double size, double step)
    {
        for (var v = 0.0; v + size <= length + 0.5; v += step) yield return v;
        if (length - size > 0) yield return length - size;
    }
}
