using System.Windows.Controls;
using System.Windows.Input;

namespace NewDesk.Shell;

/// <summary>
/// Scrolling in step with the wheel or touchpad. WPF scrolls a whole wheel notch (three lines) for every
/// wheel message, but a touchpad sends many messages with small steps for one swipe, so a page flies
/// by. Here each message scrolls in proportion to its step: a notch of a mouse wheel (120) moves
/// <c>pixelsPerNotch</c>, a touchpad's small steps move a little each.
/// </summary>
internal static class Wheel
{
    public static void ScrollGently(ScrollViewer viewer, double pixelsPerNotch = 48)
    {
        viewer.PreviewMouseWheel += (_, e) =>
        {
            if (e.Handled || viewer.ScrollableHeight <= 0) return;
            // A list inside this one (the headlines in the widgets board) scrolls first, until its end.
            if (InnerCanScroll(viewer, e.OriginalSource as System.Windows.DependencyObject, e.Delta)) return;
            viewer.ScrollToVerticalOffset(viewer.VerticalOffset - e.Delta * pixelsPerNotch / 120.0);
            e.Handled = true;
        };
    }

    private static bool InnerCanScroll(ScrollViewer outer, System.Windows.DependencyObject? from, int delta)
    {
        for (var d = from; d is not null && d != outer;
             d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d) : System.Windows.LogicalTreeHelper.GetParent(d))
        {
            if (d is ScrollViewer inner && inner.ScrollableHeight > 0)
                return delta > 0 ? inner.VerticalOffset > 0 : inner.VerticalOffset < inner.ScrollableHeight;
        }
        return false;
    }
}
