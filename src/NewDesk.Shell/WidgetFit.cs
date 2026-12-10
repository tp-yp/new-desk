using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NewDesk.Shell;

/// <summary>
/// Holds a widget's content in a card of any size the user dragged it to. The content gets the card's
/// width; when it is taller (or wider) than the card it is shrunk evenly to fit, so a clock in a small
/// square shows whole instead of cut off. A part marked <see cref="GrowProperty"/> (a list of headlines,
/// a note) instead takes whatever height the card has, more or less, and scrolls.
/// </summary>
internal sealed class WidgetFit : Decorator
{
    /// <summary>Marks the part of a widget that grows and shrinks with the card's height (its fixed height is dropped).</summary>
    public static readonly DependencyProperty GrowProperty =
        DependencyProperty.RegisterAttached("Grow", typeof(bool), typeof(WidgetFit), new PropertyMetadata(false));

    public static void SetGrow(DependencyObject element, bool value) => element.SetValue(GrowProperty, value);

    public static bool GetGrow(DependencyObject element) => (bool)element.GetValue(GrowProperty);

    /// <summary>Content smaller than the card is put in its middle (a clock), else at its top.</summary>
    public bool Center { get; set; }

    /// <summary>Never shrink the content (a browser window can't be): what does not fit is cut.</summary>
    public bool NoScale { get; set; }

    private double _scale = 1;
    private FrameworkElement? _grower;
    private bool _looked;

    public WidgetFit()
    {
        ClipToBounds = true;
    }

    /// <summary>The marked part, found once; its fixed height is set aside while the card's height is set.</summary>
    private FrameworkElement? Grower()
    {
        if (_looked) return _grower;
        _looked = true;
        _grower = Find(Child);
        return _grower;

        static FrameworkElement? Find(object? node)
        {
            if (node is FrameworkElement element && GetGrow(element)) return element;
            if (node is not DependencyObject d) return null;
            foreach (var child in LogicalTreeHelper.GetChildren(d))
                if (Find(child) is { } found) return found;
            return null;
        }
    }

    protected override Size MeasureOverride(Size available)
    {
        if (Child is not UIElement child) return default;
        // Only a card the user gave a height fixes the height; a panel's room (a wrap panel's) does not.
        var fixedHeight = !double.IsInfinity(available.Height) && HeightIsSet();
        var grower = fixedHeight ? Grower() : null;
        _growing = grower is not null;
        if (grower is not null)
        {
            // The list takes the card's height: the fixed height it has in a widget of its own size goes.
            grower.Height = double.NaN;
            grower.MaxHeight = double.PositiveInfinity;
            grower.MinHeight = Math.Min(grower.MinHeight, 40);
            child.Measure(available);
            var d = child.DesiredSize;
            _scale = 1;
            if (!double.IsInfinity(available.Width) && d.Width > available.Width + 0.5) _scale = Math.Max(0.2, available.Width / d.Width);
            return new Size(double.IsInfinity(available.Width) ? d.Width : available.Width, available.Height);
        }

        var width = available.Width;
        child.Measure(new Size(width, double.PositiveInfinity));
        var desired = child.DesiredSize;
        var scale = 1.0;
        if (!double.IsInfinity(width) && desired.Width > width + 0.5) scale = width / desired.Width;
        if (fixedHeight && desired.Height * scale > available.Height + 0.5) scale = Math.Min(scale, available.Height / Math.Max(1, desired.Height));
        scale = NoScale ? 1 : Math.Max(0.2, scale);
        if (scale < 1 && !double.IsInfinity(width))
        {
            // Shrunk: the content is laid out wider, so after shrinking it still fills the card's width.
            child.Measure(new Size(width / scale, double.PositiveInfinity));
            desired = child.DesiredSize;
        }
        _scale = scale;
        return new Size(
            double.IsInfinity(width) ? desired.Width * scale : width,
            fixedHeight ? available.Height : desired.Height * scale);
    }

    /// <summary>Whether this holder or the card around it (a few levels up) has a height of its own.</summary>
    private bool HeightIsSet()
    {
        FrameworkElement? element = this;
        for (var i = 0; i < 4 && element is not null; i++, element = element.Parent as FrameworkElement)
            if (!double.IsNaN(element.Height)) return true;
        return false;
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (Child is not UIElement child) return final;
        if (NoScale) _scale = 1;
        var s = _scale;
        child.RenderTransform = s == 1 ? Transform.Identity : new ScaleTransform(s, s);
        var width = final.Width / s;
        if (_growing)
        {
            child.Arrange(new Rect(0, 0, width, final.Height / s));
            return final;
        }
        var height = child.DesiredSize.Height;
        var top = Center ? Math.Max(0, (final.Height - height * s) / 2) : 0;
        child.Arrange(new Rect(0, top, width, height));
        return final;
    }

    private bool _growing;
}
