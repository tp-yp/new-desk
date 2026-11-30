using System.Windows;
using System.Windows.Controls;

namespace NewDesk.Shell;

/// <summary>
/// Material shapes that stay true at any size: <c>local:Round.Pill="True"</c> on a Border gives it fully
/// round ends (a circle when it is square), however wide or tall it is laid out. A fixed corner
/// radius only looks right at one size; at any other it turns into an oval or a squashed box.
/// </summary>
public static class Round
{
    public static readonly DependencyProperty PillProperty =
        DependencyProperty.RegisterAttached("Pill", typeof(bool), typeof(Round), new PropertyMetadata(false, OnPillChanged));

    public static bool GetPill(DependencyObject element) => (bool)element.GetValue(PillProperty);

    public static void SetPill(DependencyObject element, bool value) => element.SetValue(PillProperty, value);

    private static void OnPillChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Border border) return;
        border.SizeChanged -= OnSizeChanged;
        if (e.NewValue is true)
        {
            border.SizeChanged += OnSizeChanged;
            Apply(border);
        }
    }

    private static void OnSizeChanged(object sender, SizeChangedEventArgs e) => Apply((Border)sender);

    private static void Apply(Border border)
    {
        var size = Math.Min(border.ActualWidth, border.ActualHeight);
        if (size > 0) border.CornerRadius = new CornerRadius(size / 2);
    }
}
