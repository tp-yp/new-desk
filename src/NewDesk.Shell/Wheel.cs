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
            viewer.ScrollToVerticalOffset(viewer.VerticalOffset - e.Delta * pixelsPerNotch / 120.0);
            e.Handled = true;
        };
    }
}
