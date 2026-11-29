using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace NewDesk.Shell;

public enum StatusIconKind
{
    Wifi,
    Wired,
    NoNetwork,
    Volume,
    Battery,
    /// <summary>Just the charging bolt (next to the battery percentage).</summary>
    Bolt,
}

/// <summary>
/// The network, volume and battery icons, drawn by NewDesk as simple vector shapes in the bar's text
/// colour, so they stay sharp at any scaling and match light and dark themes. Designed on a 16x16 grid.
/// </summary>
public sealed class StatusIcon : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = Register(nameof(Kind), StatusIconKind.Volume);
    /// <summary>Wi-Fi: arcs lit (1-4). Volume: waves (0-3). Battery: percent (0-100).</summary>
    public static readonly DependencyProperty LevelProperty = Register(nameof(Level), 0);
    public static readonly DependencyProperty MutedProperty = Register(nameof(Muted), false);
    public static readonly DependencyProperty ChargingProperty = Register(nameof(Charging), false);
    public static readonly DependencyProperty ForegroundProperty = Register<Brush>(nameof(Foreground), Brushes.Black);
    /// <summary>The colour behind the icon, used to cut the charging bolt out of the battery fill.</summary>
    /// <summary>Colour of the battery fill and bolt (charging green, low orange/red); the frame keeps the foreground.</summary>
    public static readonly DependencyProperty AccentProperty = Register<Brush?>(nameof(Accent), null);
    public static readonly DependencyProperty KnockoutProperty = Register<Brush>(nameof(Knockout), Brushes.White);
    /// <summary>Android (Material) icons: a filled Wi-Fi fan, a filled speaker, an upright battery.</summary>
    public static readonly DependencyProperty FilledProperty = Register(nameof(Filled), false);
    /// <summary>Connected, but the network has no internet: a small "no entry" badge, as on Windows 11.</summary>
    public static readonly DependencyProperty NoInternetProperty = Register(nameof(NoInternet), false);

    private static DependencyProperty Register<T>(string name, T value) =>
        DependencyProperty.Register(name, typeof(T), typeof(StatusIcon), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));

    public StatusIconKind Kind { get => (StatusIconKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public int Level { get => (int)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    public bool Muted { get => (bool)GetValue(MutedProperty); set => SetValue(MutedProperty, value); }
    public bool Charging { get => (bool)GetValue(ChargingProperty); set => SetValue(ChargingProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public Brush? Accent { get => (Brush?)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public Brush Knockout { get => (Brush)GetValue(KnockoutProperty); set => SetValue(KnockoutProperty, value); }
    public bool Filled { get => (bool)GetValue(FilledProperty); set => SetValue(FilledProperty, value); }
    public bool NoInternet { get => (bool)GetValue(NoInternetProperty); set => SetValue(NoInternetProperty, value); }


    public StatusIcon()
    {
        Width = Height = 16;
        // Icons are pictures, not text: they must not be mirrored in right-to-left layouts.
        FlowDirection = FlowDirection.LeftToRight;
        SnapsToDevicePixels = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        dc.PushTransform(new TranslateTransform((ActualWidth - size) / 2, (ActualHeight - size) / 2));
        dc.PushTransform(new ScaleTransform(size / 16, size / 16));
        // An invisible square under the drawing, so the whole icon reacts to the mouse (tooltips,
        // hover), not only the thin lines.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 16, 16));
        if (Filled && Kind is StatusIconKind.Wifi or StatusIconKind.NoNetwork or StatusIconKind.Volume or StatusIconKind.Battery)
        {
            switch (Kind)
            {
                case StatusIconKind.Wifi: DrawFilledWifi(dc, Math.Clamp(Level, 1, 4), crossed: false); break;
                case StatusIconKind.NoNetwork: DrawFilledWifi(dc, 0, crossed: true); break;
                case StatusIconKind.Volume: DrawFilledVolume(dc); break;
                case StatusIconKind.Battery: DrawUprightBattery(dc); break;
            }
            DrawNoInternet(dc);
            dc.Pop();
            dc.Pop();
            return;
        }
        switch (Kind)
        {
            case StatusIconKind.Wifi: DrawWifi(dc, Math.Clamp(Level, 1, 4), crossed: false); break;
            case StatusIconKind.NoNetwork: DrawWifi(dc, 0, crossed: true); break;
            case StatusIconKind.Wired: DrawWired(dc); break;
            case StatusIconKind.Volume: DrawVolume(dc); break;
            case StatusIconKind.Battery: DrawBattery(dc); break;
            case StatusIconKind.Bolt:
                dc.DrawGeometry(Accent ?? Foreground, null, Geometry.Parse("M 9.6,1 L 3.6,9 L 7.4,9 L 6.2,15 L 12.4,6.8 L 8.6,6.8 Z"));
                break;
        }
        DrawNoInternet(dc);
        dc.Pop();
        dc.Pop();
    }

    /// <summary>Windows 11's "no internet" mark: a small circle with a bar, at the bottom corner.</summary>
    private void DrawNoInternet(DrawingContext dc)
    {
        if (!NoInternet || Kind is not (StatusIconKind.Wifi or StatusIconKind.Wired)) return;
        var center = new Point(12.6, 12.6);
        dc.DrawEllipse(Knockout, null, center, 4.1, 4.1);
        dc.DrawEllipse(null, Stroke(1.2), center, 3, 3);
        dc.DrawLine(Stroke(1.2), new Point(10.5, 14.7), new Point(14.7, 10.5));
    }

    private Pen Stroke(double width, double opacity = 1)
    {
        var brush = Foreground;
        if (opacity < 1)
        {
            brush = brush.Clone();
            brush.Opacity = opacity;
        }
        return new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
    }

    /// <summary>A fan of arcs above a dot, like Windows 11. Unlit arcs are drawn faint.</summary>
    private void DrawWifi(DrawingContext dc, int lit, bool crossed)
    {
        // Same height as the speaker beside it: from 2.8 to 13.4 on the 16 grid.
        var center = new Point(8, 12.4);
        var dim = Stroke(1.3, 0.3);
        var on = Stroke(1.3);
        dc.DrawEllipse(lit > 0 ? Foreground : dim.Brush, null, center, 1.05, 1.05);
        double[] radii = [3.6, 6.5, 9.6];
        for (var i = 0; i < radii.Length; i++)
            dc.DrawGeometry(null, i + 2 <= lit ? on : dim, Arc(center, radii[i], 225, 315));
        if (crossed)
        {
            var x = Stroke(1.5);
            dc.DrawLine(x, new Point(11, 10), new Point(15, 14));
            dc.DrawLine(x, new Point(15, 10), new Point(11, 14));
        }
    }

    /// <summary>A screen with a cable, like Windows 11's wired network icon, on the same band as the others.</summary>
    private void DrawWired(DrawingContext dc)
    {
        var pen = Stroke(1.2);
        dc.DrawRoundedRectangle(null, pen, new Rect(1.6, 2.8, 12.8, 8), 1.4, 1.4);
        dc.DrawLine(pen, new Point(8, 10.8), new Point(8, 13.2));
        dc.DrawLine(pen, new Point(4.6, 13.2), new Point(11.4, 13.2));
    }

    private void DrawVolume(DrawingContext dc)
    {
        var pen = Stroke(1.2);
        var speaker = Geometry.Parse("M 1.5,6 L 4.5,6 L 8.2,2.8 L 8.2,13.4 L 4.5,10.2 L 1.5,10.2 Z");
        dc.DrawGeometry(null, pen, speaker);
        if (Muted)
        {
            var x = Stroke(1.3);
            dc.DrawLine(x, new Point(10.8, 5.8), new Point(15, 10.2));
            dc.DrawLine(x, new Point(15, 5.8), new Point(10.8, 10.2));
            return;
        }
        var center = new Point(8.2, 8);
        double[] radii = [2.6, 4.7, 6.8];
        var waves = Math.Clamp(Level, 0, 3);
        for (var i = 0; i < radii.Length; i++)
            dc.DrawGeometry(null, i < waves ? Stroke(1.2) : Stroke(1.2, 0.25), Arc(center, radii[i], -48, 48));
    }

    private void DrawBattery(DrawingContext dc)
    {
        var percent = Math.Clamp(Level, 0, 100);
        var fill = Accent ?? Foreground;
        var body = new Rect(1, 4.2, 12.6, 7.6);
        dc.DrawRoundedRectangle(null, Stroke(1.1), body, 2, 2);
        dc.DrawRoundedRectangle(Foreground, null, new Rect(14.2, 6.4, 1.3, 3.2), 0.6, 0.6);
        var inner = new Rect(body.X + 1.6, body.Y + 1.6, (body.Width - 3.2) * percent / 100.0, body.Height - 3.2);
        if (inner.Width > 0.3)
            dc.DrawRoundedRectangle(fill, null, inner, 0.8, 0.8);
        if (Charging)
        {
            // The bolt stays inside the battery's frame (crossing the frame made it look broken). A thin
            // line in the background colour keeps it apart from the fill.
            var bolt = Geometry.Parse("M 8.3,4.9 L 5.2,8.5 L 7.1,8.5 L 6.5,11.1 L 9.6,7.4 L 7.7,7.4 Z");
            dc.PushClip(new RectangleGeometry(new Rect(body.X + 0.6, body.Y + 0.6, body.Width - 1.2, body.Height - 1.2)));
            dc.DrawGeometry(fill, new Pen(Knockout, 0.9) { LineJoin = PenLineJoin.Round }, bolt);
            dc.Pop();
        }
    }

    // ---- Material (Android) icons ----

    /// <summary>A filled fan, like Android's Wi-Fi icon: the lit part solid, the rest faint.</summary>
    private void DrawFilledWifi(DrawingContext dc, int lit, bool crossed)
    {
        // Same height as the filled speaker beside it (2.2 to 13.8).
        var apex = new Point(8, 13.8);
        const double full = 11.6;
        var faint = Foreground.Clone();
        faint.Opacity = 0.3;
        dc.DrawGeometry(faint, null, Sector(apex, full, 225, 315));
        if (lit > 0)
            dc.DrawGeometry(Foreground, null, Sector(apex, full * (lit + 1) / 5.0, 225, 315));
        if (crossed)
        {
            var x = Stroke(1.6);
            dc.DrawLine(x, new Point(11, 10), new Point(15, 14));
            dc.DrawLine(x, new Point(15, 10), new Point(11, 14));
        }
    }

    private void DrawFilledVolume(DrawingContext dc)
    {
        dc.DrawGeometry(Foreground, null, Geometry.Parse("M 1.5,5.6 L 4.6,5.6 L 8.4,2.2 L 8.4,13.8 L 4.6,10.4 L 1.5,10.4 Z"));
        if (Muted)
        {
            var x = Stroke(1.5);
            dc.DrawLine(x, new Point(10.8, 5.8), new Point(15, 10.2));
            dc.DrawLine(x, new Point(15, 5.8), new Point(10.8, 10.2));
            return;
        }
        var center = new Point(8.4, 8);
        double[] radii = [2.8, 5.2];
        var waves = Math.Clamp(Level, 0, 3);
        for (var i = 0; i < radii.Length; i++)
            dc.DrawGeometry(null, i < Math.Min(waves, 2) || (i == 1 && waves == 3) ? Stroke(1.5) : Stroke(1.5, 0.3), Arc(center, radii[i], -50, 50));
    }

    /// <summary>Android's upright battery: filled from the bottom.</summary>
    private void DrawUprightBattery(DrawingContext dc)
    {
        var percent = Math.Clamp(Level, 0, 100);
        var fill = Accent ?? Foreground;
        var body = new Rect(4.4, 2.6, 7.2, 12.4);
        var faint = Foreground.Clone();
        faint.Opacity = 0.3;
        dc.DrawRoundedRectangle(faint, null, body, 1.6, 1.6);
        dc.DrawRoundedRectangle(faint, null, new Rect(6.4, 1, 3.2, 2), 0.6, 0.6);
        var height = body.Height * percent / 100.0;
        if (height > 0.3)
        {
            dc.PushClip(new RectangleGeometry(body, 1.6, 1.6));
            dc.DrawRectangle(fill, null, new Rect(body.X, body.Bottom - height, body.Width, height));
            dc.Pop();
        }
        if (Charging)
        {
            var bolt = Geometry.Parse("M 8.9,4.4 L 5.8,9.2 L 7.8,9.2 L 7.1,13.2 L 10.2,8.2 L 8.2,8.2 Z");
            dc.DrawGeometry(Foreground, new Pen(Knockout, 0.8) { LineJoin = PenLineJoin.Round }, bolt);
        }
    }

    /// <summary>A filled pie slice (angles as in <see cref="Arc"/>).</summary>
    private static Geometry Sector(Point center, double radius, double fromDegrees, double toDegrees)
    {
        static Point At(Point c, double r, double deg) =>
            new(c.X + r * Math.Cos(deg * Math.PI / 180), c.Y + r * Math.Sin(deg * Math.PI / 180));
        var figure = new PathFigure { StartPoint = center, IsClosed = true, IsFilled = true };
        figure.Segments.Add(new LineSegment(At(center, radius, fromDegrees), true));
        figure.Segments.Add(new ArcSegment(At(center, radius, toDegrees), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true));
        var geometry = new PathGeometry([figure]);
        geometry.Freeze();
        return geometry;
    }

    /// <summary>An arc around a centre, angles in degrees (0 = right, clockwise, as on screen).</summary>
    private static Geometry Arc(Point center, double radius, double fromDegrees, double toDegrees)
    {
        static Point At(Point c, double r, double deg) =>
            new(c.X + r * Math.Cos(deg * Math.PI / 180), c.Y + r * Math.Sin(deg * Math.PI / 180));
        var figure = new PathFigure { StartPoint = At(center, radius, fromDegrees), IsClosed = false };
        figure.Segments.Add(new ArcSegment(At(center, radius, toDegrees), new Size(radius, radius), 0,
            Math.Abs(toDegrees - fromDegrees) > 180, SweepDirection.Clockwise, true));
        var geometry = new PathGeometry([figure]);
        geometry.Freeze();
        return geometry;
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
