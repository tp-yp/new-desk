using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Gives NewDesk's pop-ups (Start, panels) the look of the current style: Windows 11 rounding and
/// acrylic, or Material's large rounded sheet drawn by WPF itself.
/// </summary>
internal static class WindowLook
{
    /// <summary>Call in the window's constructor, before it has a handle.</summary>
    public static void Prepare(Window window)
    {
        if (!Theme.Current.RoundedByWpf) return;
        window.AllowsTransparency = true;
        window.Background = Brushes.Transparent;
        window.BorderThickness = new Thickness(0);
    }

    /// <summary>
    /// Material: puts the window's content on a rounded sheet, clipped so nothing pokes out of the corners.
    /// Returns the sheet (or the content itself for other styles).
    /// </summary>
    public static UIElement Sheet(UIElement content, Brush background, Brush border)
    {
        var theme = Theme.Current;
        if (!theme.RoundedByWpf) return content;
        var radius = theme.PanelRadius.TopLeft;
        var sheet = new Border
        {
            Background = background,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = theme.PanelRadius,
            Padding = new Thickness(4),
            Child = content,
        };
        sheet.SizeChanged += (_, e) =>
            content.Clip = new RectangleGeometry(new Rect(0, 0, Math.Max(0, e.NewSize.Width - 10), Math.Max(0, e.NewSize.Height - 10)), radius - 5, radius - 5);
        return sheet;
    }

    /// <summary>Call once the window has its handle (OnSourceInitialized).</summary>
    public static void Apply(Window window, nint handle, Brush solidBackground)
    {
        if (Theme.Current.RoundedByWpf) Popups.SquareCorners(handle);
        else Popups.RoundCorners(handle);
    }

    /// <summary>
    /// Glass: just before the pop-up shows (already in place, still hidden), a blurred picture of what
    /// is behind it goes under <paramref name="surface"/>'s tint. Nothing changes when the look has no glass.
    /// </summary>
    public static void Frost(Border surface, nint handle, Brush tint)
    {
        if (!Theme.Current.Glass || handle == 0) return;
        var place = Popups.WindowRect(handle);
        var size = new Size(surface.ActualWidth > 0 ? surface.ActualWidth : surface.Width, surface.ActualHeight > 0 ? surface.ActualHeight : surface.Height);
        if (double.IsNaN(size.Width) || double.IsNaN(size.Height) || size.Width < 1 || size.Height < 1)
        {
            var scale = HwndSource.FromHwnd(handle)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            size = new Size(place.Width / scale, place.Height / scale);
        }
        surface.Background = Glass.Frosted(place, size, tint, surface.FlowDirection == FlowDirection.RightToLeft) ?? tint;
    }

    /// <summary>A rounded clip for a panel of the given radius (used for Start's own root).</summary>
    public static void ClipToRadius(FrameworkElement element, double radius)
    {
        element.SizeChanged += (_, e) =>
            element.Clip = new RectangleGeometry(new Rect(e.NewSize), radius, radius);
    }
}
