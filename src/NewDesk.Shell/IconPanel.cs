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
    public const double CellWidth = 84, CellHeight = 102, Pad = 4;

    /// <summary>Room kept free at the bottom for the page dots.</summary>
    public const double BottomReserve = 34;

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
    public static int RowsFor(double height) => Math.Max(1, (int)((height - 2 * Pad - BottomReserve) / CellHeight));

    /// <summary>The cell under a point in this panel's coordinates.</summary>
    public static Cell CellAt(Point point) =>
        new(Math.Max(0, (int)Math.Floor((point.X - Pad) / CellWidth)), Math.Max(0, (int)Math.Floor((point.Y - Pad) / CellHeight)));

    private static Rect RectOf(Cell cell) => new(Pad + cell.Col * CellWidth, Pad + cell.Row * CellHeight, CellWidth, CellHeight);

    protected override Size MeasureOverride(Size available)
    {
        foreach (UIElement child in InternalChildren)
            child.Measure(new Size(CellWidth, double.PositiveInfinity));
        return new Size(double.IsInfinity(available.Width) ? 0 : available.Width, double.IsInfinity(available.Height) ? 0 : available.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        RowsAvailable?.Invoke(RowsFor(final.Height));
        foreach (UIElement child in InternalChildren)
        {
            var cell = CellOf?.Invoke((child as FrameworkElement)?.DataContext) ?? default;
            var rect = RectOf(cell);
            // A selected icon shows its whole name, which may run into the cell below (as on Windows).
            child.Arrange(new Rect(rect.X, rect.Y, CellWidth, Math.Max(CellHeight, child.DesiredSize.Height)));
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
