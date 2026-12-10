using System.Windows;
using System.Windows.Controls;
using NewDesk.Core;

namespace NewDesk.Shell;

/// <summary>
/// Lays out the widgets board: columns of equal width across the board, each part as many columns wide as
/// its <see cref="SpanProperty"/>, each in turn at the highest free place it fits (see <see cref="BoardLayout"/>).
/// In Hebrew the columns count from the right, as WPF mirrors the panel.
/// </summary>
internal sealed class BoardPanel : Panel
{
    public static readonly DependencyProperty SpanProperty = DependencyProperty.RegisterAttached(
        "Span", typeof(int), typeof(BoardPanel),
        new FrameworkPropertyMetadata(BoardLayout.DefaultColumns, FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static void SetSpan(UIElement element, int value) => element.SetValue(SpanProperty, value);

    public static int GetSpan(UIElement element) => (int)element.GetValue(SpanProperty);

    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
        nameof(Columns), typeof(int), typeof(BoardPanel),
        new FrameworkPropertyMetadata(BoardLayout.DefaultColumns, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    private List<(int Column, double Top)> _places = [];
    private double _unit;

    private double WidthOf(int span) => span * _unit + (span - 1) * BoardLayout.Gap;

    protected override Size MeasureOverride(Size available)
    {
        var columns = Math.Max(1, Columns);
        var width = double.IsInfinity(available.Width) ? BoardLayout.WidthOf(columns) : available.Width;
        _unit = BoardLayout.UnitIn(width, columns);
        var parts = new List<(int, double)>(InternalChildren.Count);
        foreach (UIElement child in InternalChildren)
        {
            var span = Math.Clamp(GetSpan(child), 1, columns);
            child.Measure(new Size(WidthOf(span), double.PositiveInfinity));
            parts.Add((span, child.Visibility == Visibility.Collapsed ? 0 : child.DesiredSize.Height));
        }
        _places = BoardLayout.Place(parts, columns);
        var height = 0.0;
        for (var i = 0; i < parts.Count; i++)
            if (parts[i].Item2 > 0) height = Math.Max(height, _places[i].Top + parts[i].Item2);
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var columns = Math.Max(1, Columns);
        _unit = BoardLayout.UnitIn(final.Width, columns);
        for (var i = 0; i < InternalChildren.Count && i < _places.Count; i++)
        {
            var child = InternalChildren[i];
            var span = Math.Clamp(GetSpan(child), 1, columns);
            var (column, top) = _places[i];
            child.Arrange(new Rect(column * (_unit + BoardLayout.Gap), top, WidthOf(span), child.DesiredSize.Height));
        }
        return final;
    }
}
