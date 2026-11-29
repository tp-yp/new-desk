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
        var theme = Theme.Current;
        if (theme.RoundedByWpf)
        {
            Popups.SquareCorners(handle);
            return;
        }
        Popups.RoundCorners(handle);
        if (!theme.UseBackdrop) return;
        if (HwndSource.FromHwnd(handle)?.CompositionTarget is { } target && Popups.UseAcrylic(handle, !theme.IsLight))
        {
            target.BackgroundColor = Colors.Transparent;
            return;
        }
        Log.Write($"{window.Title}: Windows did not accept the acrylic background; using a solid one.");
        window.Background = solidBackground;
    }

    /// <summary>A rounded clip for a panel of the given radius (used for Start's own root).</summary>
    public static void ClipToRadius(FrameworkElement element, double radius)
    {
        element.SizeChanged += (_, e) =>
            element.Clip = new RectangleGeometry(new Rect(e.NewSize), radius, radius);
    }
}
