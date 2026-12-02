using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NewDesk.Core;

namespace NewDesk.Shell;

/// <summary>
/// Lays the desktop's icons out on a grid, each in the cell the desktop gives it, and draws the
/// spot where dragged icons would land. In right-to-left the whole panel is mirrored by WPF, so
/// column 0 is on the right, as on a Hebrew Windows desktop.
/// </summary>
public sealed class IconPanel : Panel
{
    public const double Pad = 4;

    /// <summary>One icon's cell, for the icon size the user chose.</summary>
    public static double CellWidth => DesktopIconSize.CellWidth;
    public static double CellHeight => DesktopIconSize.CellHeight;

    /// <summary>The smallest row height an icon still fits in (picture, two lines of name, padding).</summary>
    public static double MinCellHeight => CellHeight - 8;

    /// <summary>
    /// The row height in use: rows are spread over the whole height of the screen so no empty strip is
    /// left at the bottom. When the strip is big enough, one more row is added and the rows get a little tighter.
    /// </summary>
    public double RowHeight { get; private set; } = CellHeight;

    /// <summary>Room kept free at the bottom for the page dots (grows with their size).</summary>
    public double BottomReserve { get; set; } = 34;

    /// <summary>Rows and columns that fit whole on the screen, from the last layout.</summary>
    public int Rows { get; private set; } = 1;

    public int Columns { get; private set; } = 1;

    private static readonly Brush MarkerFill = Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)));
    private static readonly Pen MarkerPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF)), 1));

    private Cell? _marker;
    private Rect? _band;
    private static readonly Brush BandFill = Frozen(new SolidColorBrush(Color.FromArgb(0x40, 0x3A, 0x96, 0xDD)));
    private static readonly Pen BandPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xE0, 0x3A, 0x96, 0xDD)), 1));

    public IconPanel() => Background = Brushes.Transparent;

    /// <summary>Told how many rows fit, before the icons are placed.</summary>
    public Action<int>? RowsAvailable { get; set; }

    /// <summary>Gives each icon (its data item) its cell.</summary>
    public Func<object?, Cell>? CellOf { get; set; }

    /// <summary>Gives an icon its free spot when grid alignment is off (null: it sits in its cell).</summary>
    public Func<object?, FreeSpot?>? FreeOf { get; set; }

    /// <summary>The cell to highlight while icons are dragged over the desktop (null: none).</summary>
    public Cell? Marker
    {
        get => _marker;
        set
        {
            if (_marker == value) return;
            _marker = value;
            InvalidateVisual();
        }
    }

    /// <summary>The selection rectangle being drawn with the mouse (null: none).</summary>
    public Rect? Band
    {
        get => _band;
        set
        {
            if (_band == value) return;
            _band = value;
            InvalidateVisual();
        }
    }

    /// <summary>How many rows fit in this height.</summary>
    public int RowsFor(double height) => Fit(height).Rows;

    private (int Rows, double RowHeight) Fit(double height)
    {
        var usable = Math.Max(CellHeight, height - 2 * Pad - BottomReserve);
        var rows = Math.Max(1, (int)(usable / CellHeight));
        if (usable / (rows + 1) >= MinCellHeight) rows++;
        return (rows, usable / rows);
    }

    private static int ColumnsFor(double width) => Math.Max(1, (int)((width - 2 * Pad) / CellWidth));

    /// <summary>
    /// The cell under a point in this panel's coordinates. Points in the strip below the last whole row
    /// (or past the last whole column) belong to the last row (column), so a drop there lands on the grid
    /// instead of jumping to the first free place.
    /// </summary>
    public Cell CellAt(Point point) =>
        new(Math.Clamp((int)Math.Floor((point.X - Pad) / CellWidth), 0, Columns - 1),
            Math.Clamp((int)Math.Floor((point.Y - Pad) / RowHeight), 0, Rows - 1));

    /// <summary>The free spot (an icon's top-left corner) that keeps an icon whole on the screen.</summary>
    public FreeSpot ClampSpot(Point topLeft) =>
        new((int)Math.Round(Math.Clamp(topLeft.X, 0, Math.Max(0, ActualWidth - CellWidth))),
            (int)Math.Round(Math.Clamp(topLeft.Y, 0, Math.Max(0, ActualHeight - CellHeight - BottomReserve))));

    /// <summary>The cell an icon at a free spot counts as (the one under its middle).</summary>
    public Cell CellOfSpot(FreeSpot spot) => CellAt(new Point(spot.X + CellWidth / 2, spot.Y + RowHeight / 2));

    /// <summary>Where a cell is in this panel.</summary>
    public Rect RectOf(Cell cell) => new(Pad + cell.Col * CellWidth, Pad + cell.Row * RowHeight, CellWidth, RowHeight);

    protected override Size MeasureOverride(Size available)
    {
        foreach (UIElement child in InternalChildren)
            child.Measure(new Size(CellWidth, double.PositiveInfinity));
        return new Size(double.IsInfinity(available.Width) ? 0 : available.Width, double.IsInfinity(available.Height) ? 0 : available.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        (Rows, RowHeight) = Fit(final.Height);
        Columns = ColumnsFor(final.Width);
        RowsAvailable?.Invoke(Rows);
        foreach (UIElement child in InternalChildren)
        {
            var data = (child as FrameworkElement)?.DataContext;
            var cell = CellOf?.Invoke(data) ?? default;
            var rect = RectOf(cell);
            if (FreeOf?.Invoke(data) is { } spot)
            {
                // Kept whole on the screen even if the screen got smaller since.
                rect.X = Math.Clamp(spot.X, 0, Math.Max(0, final.Width - CellWidth));
                rect.Y = Math.Clamp(spot.Y, 0, Math.Max(0, final.Height - CellHeight - BottomReserve));
            }
            // A selected icon shows its whole name, which may run into the cell below (as on Windows).
            child.Arrange(new Rect(rect.X, rect.Y, CellWidth, Math.Max(RowHeight, child.DesiredSize.Height)));
        }
        return final;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (_marker is { } cell)
        {
            var rect = RectOf(cell);
            rect.Inflate(-3, -3);
            dc.DrawRoundedRectangle(MarkerFill, MarkerPen, rect, 6, 6);
        }
        if (_band is { } band) dc.DrawRectangle(BandFill, BandPen, band);
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
