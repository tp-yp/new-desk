using System.Windows;
using System.Windows.Controls;
using NewDesk.Core;

namespace NewDesk.Shell;

/// <summary>
/// Lays out the widgets board on a grid of equal columns and rows (see <see cref="BoardLayout"/>): each part
/// takes <see cref="SpanProperty"/> columns and <see cref="RowsProperty"/> rows (0: as many as its content
/// needs). A part with a <see cref="PinProperty"/> stays at that place; the others fill the free places in
/// order. In Hebrew the columns count from the right, as WPF mirrors the panel.
/// </summary>
internal sealed class BoardPanel : Panel
{
    private const FrameworkPropertyMetadataOptions Layout =
        FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange;

    public static readonly DependencyProperty SpanProperty = DependencyProperty.RegisterAttached(
        "Span", typeof(int), typeof(BoardPanel), new FrameworkPropertyMetadata(BoardLayout.DefaultColumns, Layout));

    public static void SetSpan(UIElement element, int value) => element.SetValue(SpanProperty, value);

    public static int GetSpan(UIElement element) => (int)element.GetValue(SpanProperty);

    /// <summary>The part's height in rows; 0 for as many as its content needs.</summary>
    public static readonly DependencyProperty RowsProperty = DependencyProperty.RegisterAttached(
        "Rows", typeof(int), typeof(BoardPanel), new FrameworkPropertyMetadata(0, Layout));

    public static void SetRows(UIElement element, int value) => element.SetValue(RowsProperty, value);

    public static int GetRows(UIElement element) => (int)element.GetValue(RowsProperty);

    /// <summary>The place the user dragged the part to (null: it flows).</summary>
    public static readonly DependencyProperty PinProperty = DependencyProperty.RegisterAttached(
        "Pin", typeof(BoardSpot?), typeof(BoardPanel), new FrameworkPropertyMetadata(null, Layout));

    public static void SetPin(UIElement element, BoardSpot? value) => element.SetValue(PinProperty, value);

    public static BoardSpot? GetPin(UIElement element) => (BoardSpot?)element.GetValue(PinProperty);

    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
        nameof(Columns), typeof(int), typeof(BoardPanel),
        new FrameworkPropertyMetadata(BoardLayout.DefaultColumns, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    private List<BoardSpot> _spots = [];
    private List<BoardItem> _items = [];
    private double _unit = BoardLayout.ColumnWidth;

    /// <summary>The parts as last laid out (size and pin), in the children's order.</summary>
    public IReadOnlyList<BoardItem> Items => _items;

    /// <summary>Where each part was last put, in the children's order.</summary>
    public IReadOnlyList<BoardSpot> Spots => _spots;

    /// <summary>The width of a column and the gap after it.</summary>
    public double ColumnPitch => _unit + BoardLayout.Gap;

    private double WidthOf(int span) => span * _unit + (span - 1) * BoardLayout.Gap;

    /// <summary>The grid cell under a point of this panel (in its own, reading-order, coordinates).</summary>
    public BoardSpot CellAt(Point point) =>
        new(Math.Clamp((int)Math.Floor(point.X / ColumnPitch), 0, Math.Max(0, Columns - 1)), Math.Max(0, (int)Math.Floor(point.Y / BoardLayout.RowPitch)));

    /// <summary>The rectangle a part of this size takes at a place.</summary>
    public Rect RectOf(BoardSpot spot, int span, int rows) =>
        new(spot.Column * ColumnPitch, spot.Row * BoardLayout.RowPitch, WidthOf(span), BoardLayout.HeightOf(rows));

    protected override Size MeasureOverride(Size available)
    {
        var columns = Math.Max(1, Columns);
        var width = double.IsInfinity(available.Width) ? BoardLayout.WidthOf(columns) : available.Width;
        _unit = BoardLayout.UnitIn(width, columns);
        var items = new List<BoardItem>(InternalChildren.Count);
        foreach (UIElement child in InternalChildren)
        {
            var span = Math.Clamp(GetSpan(child), 1, columns);
            var rows = GetRows(child);
            var hidden = child.Visibility == Visibility.Collapsed;
            if (rows > 0) child.Measure(new Size(WidthOf(span), BoardLayout.HeightOf(rows)));
            else
            {
                child.Measure(new Size(WidthOf(span), double.PositiveInfinity));
                rows = BoardLayout.RowsFor(child.DesiredSize.Height);
            }
            items.Add(new BoardItem(span, rows, GetPin(child), hidden));
        }
        _items = items;
        _spots = BoardLayout.Pack(items, columns);
        var used = BoardLayout.RowsUsed(items, _spots);
        return new Size(width, used == 0 ? 0 : BoardLayout.HeightOf(used));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var columns = Math.Max(1, Columns);
        _unit = BoardLayout.UnitIn(final.Width, columns);
        for (var i = 0; i < InternalChildren.Count && i < _spots.Count; i++)
        {
            var item = _items[i];
            InternalChildren[i].Arrange(RectOf(_spots[i], Math.Clamp(item.Columns, 1, columns), item.Rows));
        }
        return final;
    }
}
