using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>The media and battery widgets.</summary>
internal static partial class WidgetViews
{
    // ---- Media: what plays now, with previous / play-pause / next (and the volume, when big) ----

    private static FrameworkElement MediaView(bool small)
    {
        MediaNow.Start();
        var panel = new StackPanel();
        panel.Children.Add(Heading(WidgetKind.Media));

        var picture = new Border
        {
            Width = small ? 44 : 64, Height = small ? 44 : 64, CornerRadius = new CornerRadius(Look.IsMaterial ? 14 : 6),
            Background = Look.Hover, Margin = new Thickness(0, 0, 10, 0), ClipToBounds = true,
        };
        var placeholder = Glyph("", small ? 18 : 24);
        var row = new DockPanel();
        DockPanel.SetDock(picture, Dock.Left);
        row.Children.Add(picture);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = Text("", small ? 13 : 14, weight: FontWeights.SemiBold);
        var artist = Text("", 12, subtle: true);
        var app = Text("", 11, subtle: true);
        words.Children.Add(title);
        words.Children.Add(artist);
        if (!small) words.Children.Add(app);
        row.Children.Add(words);
        panel.Children.Add(row);

        var playGlyph = Glyph("", 16);
        var previous = FlatButton(Glyph(""), MediaNow.Previous, Strings.MediaPrevious);
        var play = FlatButton(playGlyph, MediaNow.PlayPause, Strings.MediaPlayPause);
        var next = FlatButton(Glyph(""), MediaNow.Next, Strings.MediaNext);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0), FlowDirection = FlowDirection.LeftToRight };
        buttons.Children.Add(previous);
        buttons.Children.Add(play);
        buttons.Children.Add(next);
        panel.Children.Add(buttons);

        Slider? volume = null;
        if (!small)
        {
            var volumeRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0), FlowDirection = FlowDirection.LeftToRight };
            var speaker = Glyph("", 13);
            DockPanel.SetDock(speaker, Dock.Left);
            volumeRow.Children.Add(speaker);
            volume = new Slider { Minimum = 0, Maximum = 100, Margin = new Thickness(8, 0, 0, 0), IsMoveToPointEnabled = true, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
            var setting = false;
            volume.ValueChanged += (_, e) => { if (!setting) Audio.SetLevel((float)(e.NewValue / 100)); };
            volume.Tag = (Action)(() =>
            {
                if (Audio.Read() is not { } now || volume.IsMouseCaptureWithin) return;
                setting = true;
                volume.Value = now.Muted ? 0 : now.Level * 100;
                setting = false;
            });
            volumeRow.Children.Add(volume);
            panel.Children.Add(volumeRow);
        }

        void Update()
        {
            var has = MediaNow.HasSession && (MediaNow.Title.Length > 0 || MediaNow.Playing);
            title.Text = has ? MediaNow.Title : Strings.MediaNothing;
            artist.Text = has ? MediaNow.Artist : Strings.MediaNothingHint;
            app.Text = has ? MediaNow.App : "";
            picture.Child = MediaNow.Picture is { } image
                ? new Image { Source = image, Stretch = Stretch.UniformToFill }
                : placeholder;
            playGlyph.Text = MediaNow.Playing ? "" : "";
            play.IsEnabled = MediaNow.HasSession;
            previous.IsEnabled = MediaNow.CanPrevious;
            next.IsEnabled = MediaNow.CanNext;
            previous.Opacity = previous.IsEnabled ? 1 : 0.4;
            next.Opacity = next.IsEnabled ? 1 : 0.4;
            play.Opacity = play.IsEnabled ? 1 : 0.4;
        }
        Follow(panel, h => MediaNow.Changed += h, h => MediaNow.Changed -= h, Update);
        // The volume follows the keys and other programs.
        return volume is null ? panel : Ticking(panel, TimeSpan.FromSeconds(1), () => (volume.Tag as Action)?.Invoke());
    }

    // ---- Battery: charge, whether it charges, time left, battery saver ----

    private static FrameworkElement BatteryView(bool small)
    {
        var panel = new StackPanel();
        panel.Children.Add(Heading(WidgetKind.Battery));
        var big = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = Glyph("", small ? 22 : 28);
        icon.Foreground = Look.Accent;
        icon.Margin = new Thickness(0, 0, 10, 0);
        var percent = Text("", small ? 26 : 32, weight: FontWeights.SemiBold);
        big.Children.Add(icon);
        big.Children.Add(percent);
        panel.Children.Add(big);
        var meter = Meter(panel, "");
        var state = Text("", 12, subtle: true);
        state.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(state);
        var saver = small ? null : Text("", 12, subtle: true);
        if (saver is not null) panel.Children.Add(saver);

        return Ticking(panel, TimeSpan.FromSeconds(10), () =>
        {
            if (PowerStatus.Read() is not { } p || !p.HasBattery)
            {
                percent.Text = "";
                icon.Text = "";
                state.Text = Strings.BatteryNone;
                SetMeter(meter, 0, "");
                if (saver is not null) saver.Text = "";
                return;
            }
            percent.Text = p.Percent.ToString(CultureInfo.CurrentCulture) + "%";
            SetMeter(meter, p.Percent, "");
            meter.Fill.Background = p.Percent <= 15 && !p.OnAcPower ? Brushes.IndianRed : Look.Accent;
            icon.Text = p.OnAcPower ? "" : BatteryGlyph(p.Percent);
            state.Text = p.OnAcPower
                ? (p.Percent >= 100 ? Strings.BatteryFull : Strings.BatteryCharging)
                : p.SecondsLeft > 0
                    ? string.Format(CultureInfo.CurrentCulture, Strings.BatteryLeft, p.SecondsLeft / 3600, p.SecondsLeft / 60 % 60)
                    : Strings.BatteryOnBattery;
            if (saver is not null) saver.Text = p.BatterySaver ? Strings.BatterySaverOn : "";
        });
    }

    /// <summary>Segoe's battery glyphs, empty to full in ten steps.</summary>
    private static string BatteryGlyph(int percent) => ((char)(0xE850 + Math.Clamp(percent / 10, 0, 10))).ToString();
}
