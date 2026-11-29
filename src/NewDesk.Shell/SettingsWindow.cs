using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// NewDesk's own settings: the look (Windows 11 / Material, light or dark, accent colour,
/// transparency) and the small choices made elsewhere until now. Every change applies at once.
/// </summary>
public sealed class SettingsWindow : Window
{
    /// <summary>Accent colours to choose from (besides Windows' own).</summary>
    private static readonly string[] Swatches =
        ["#0067C0", "#6750A4", "#B3261E", "#E8710A", "#2E7D32", "#00796B", "#C2185B", "#5D6B7A"];

    private readonly ShellTheme _theme = Theme.Current;
    private readonly StackPanel _page = new() { Margin = new Thickness(28, 20, 28, 28) };

    public SettingsWindow()
    {
        Title = Strings.NewDeskSettings;
        Width = 760;
        Height = 720;
        MinWidth = 560;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = _theme.SolidMenu;
        Foreground = _theme.Text;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Content = new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Build();
    }

    private void Build()
    {
        var s = UiSettings.Current;
        _page.Children.Add(new TextBlock
        {
            Text = Strings.NewDeskSettings,
            FontSize = 28,
            FontWeight = FontWeights.SemiBold,
            FontFamily = _theme.HeadingFont,
            Margin = new Thickness(0, 0, 0, 16),
        });

        // ---- Style ----
        var styles = new UniformGrid { Columns = 3, Margin = new Thickness(-6, 0, -6, 0) };
        styles.Children.Add(StyleCard(ShellStyle.Windows11, Strings.SetStyleWindows, Strings.SetStyleWindowsHint, s.Style == ShellStyle.Windows11, enabled: true));
        styles.Children.Add(StyleCard(ShellStyle.Material, Strings.SetStyleMaterial, Strings.SetStyleMaterialHint, s.Style == ShellStyle.Material, enabled: true));
        styles.Children.Add(StyleCard(ShellStyle.Mac, Strings.SetStyleMac, Strings.SetStyleMacHint, false, enabled: false));
        Section(Strings.SetStyle, styles);

        // ---- Colours ----
        var modes = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (mode, text) in new[] { (ColorMode.System, Strings.SetModeSystem), (ColorMode.Light, Strings.SetModeLight), (ColorMode.Dark, Strings.SetModeDark) })
            modes.Children.Add(Segment(text, s.ColorMode == mode, () => { UiSettings.Current.ColorMode = mode; SaveLook(); }));

        var swatches = new WrapPanel();
        swatches.Children.Add(Swatch(null, s.Accent is null));
        foreach (var hex in Swatches)
            swatches.Children.Add(Swatch(hex, string.Equals(s.Accent, hex, StringComparison.OrdinalIgnoreCase)));

        var colors = new StackPanel();
        colors.Children.Add(Label(Strings.SetMode));
        colors.Children.Add(modes);
        colors.Children.Add(Label(Strings.SetAccent, top: 16));
        colors.Children.Add(swatches);
        if (s.Style != ShellStyle.Material)
            colors.Children.Add(Toggle(Strings.SetTransparency, Strings.SetTransparencyHint, s.Transparency,
                on => { UiSettings.Current.Transparency = on; SaveLook(); }, top: 16));
        Section(Strings.SetColors, Card(colors));

        // ---- What used to be in right-click menus ----
        var app = (App)Application.Current;
        var more = new StackPanel();
        more.Children.Add(Toggle(Strings.SetDesktop, Strings.SetDesktopHint, app.IsDesktopEnabled, app.SetDesktopEnabled));
        more.Children.Add(Toggle(Strings.SetBatteryPercent, null, s.BatteryPercent,
            on => { UiSettings.Current.BatteryPercent = on; UiSettings.Save(); }, top: 12));
        more.Children.Add(Toggle(Strings.SetHebrewCalendar, null, s.HebrewCalendar,
            on => { UiSettings.Current.HebrewCalendar = on; UiSettings.Save(); }, top: 12));
        Section(Strings.SetGeneral, Card(more));

        // ---- About ----
        var about = new StackPanel();
        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        about.Children.Add(new TextBlock { Text = $"NewDesk {version.Split('+')[0]}", FontWeight = FontWeights.SemiBold });
        about.Children.Add(new TextBlock { Text = Strings.SetAboutHint, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12) });
        var buttons = new WrapPanel();
        buttons.Children.Add(PlainButton(Strings.SetOpenLogs, () => Open(Log.Directory)));
        buttons.Children.Add(PlainButton(Strings.RestoreButton, app.RestoreAndExit));
        about.Children.Add(buttons);
        Section(Strings.SetAbout, Card(about));
    }

    private void SaveLook()
    {
        UiSettings.Save();
        // NewDesk rebuilds its windows, this one included (it comes back in the same place).
        Theme.Reload();
    }

    // ---- Building blocks ----

    private void Section(string title, UIElement content)
    {
        _page.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 18, 0, 8) });
        _page.Children.Add(content);
    }

    private Border Card(UIElement child) => new()
    {
        Background = _theme.Card,
        BorderBrush = _theme.MenuBorder,
        BorderThickness = new Thickness(1),
        CornerRadius = _theme.CardRadius,
        Padding = new Thickness(18, 14, 18, 16),
        Child = child,
    };

    private TextBlock Label(string text, double top = 0) =>
        new() { Text = text, Foreground = _theme.SubtleText, FontSize = 12, Margin = new Thickness(0, top, 0, 6) };

    /// <summary>A style choice with a small drawing of how it looks.</summary>
    private UIElement StyleCard(ShellStyle style, string title, string hint, bool selected, bool enabled)
    {
        var content = new StackPanel();
        content.Children.Add(Preview(style));
        content.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2) });
        content.Children.Add(new TextBlock { Text = hint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap });
        var card = new Border
        {
            Margin = new Thickness(6),
            Padding = new Thickness(12),
            CornerRadius = _theme.CardRadius,
            Background = _theme.Card,
            BorderThickness = new Thickness(selected ? 2 : 1),
            BorderBrush = selected ? _theme.Accent : _theme.MenuBorder,
            Child = content,
            Opacity = enabled ? 1 : 0.55,
            Cursor = enabled ? Cursors.Hand : Cursors.Arrow,
        };
        if (enabled && !selected)
        {
            card.MouseEnter += (_, _) => card.BorderBrush = _theme.Accent;
            card.MouseLeave += (_, _) => card.BorderBrush = _theme.MenuBorder;
            card.MouseLeftButtonUp += (_, _) => { UiSettings.Current.Style = style; SaveLook(); };
        }
        return card;
    }

    /// <summary>A tiny picture of the style: wallpaper, bar, and its Start.</summary>
    private static UIElement Preview(ShellStyle style)
    {
        var dark = Color.FromRgb(0x20, 0x20, 0x20);
        var canvas = new Canvas { Width = 196, Height = 112, ClipToBounds = true, FlowDirection = FlowDirection.LeftToRight };
        var wall = new LinearGradientBrush(Color.FromRgb(0x5B, 0x8D, 0xEF), Color.FromRgb(0xA7, 0x7B, 0xE8), 45);
        canvas.Children.Add(new Rectangle { Width = 196, Height = 112, RadiusX = 6, RadiusY = 6, Fill = wall });
        void Box(double x, double y, double w, double h, Brush fill, double r) =>
            canvas.Children.Add(Positioned(new Rectangle { Width = w, Height = h, RadiusX = r, RadiusY = r, Fill = fill }, x, y));
        void Dot(double x, double y, double d, Brush fill) =>
            canvas.Children.Add(Positioned(new Ellipse { Width = d, Height = d, Fill = fill }, x, y));
        var white = new SolidColorBrush(Color.FromArgb(0xF0, 0xF8, 0xF8, 0xF8));
        var icon = new SolidColorBrush(Color.FromRgb(0x5B, 0x8D, 0xEF));
        switch (style)
        {
            case ShellStyle.Windows11:
                Box(48, 14, 100, 76, white, 4);                        // Start
                Box(56, 22, 84, 8, new SolidColorBrush(Color.FromRgb(0xE4, 0xE4, 0xE4)), 4); // search
                for (var i = 0; i < 6; i++) Box(58 + i * 13.5, 38, 8, 8, icon, 2);
                for (var i = 0; i < 6; i++) Box(58 + i * 13.5, 54, 8, 8, icon, 2);
                Box(0, 98, 196, 14, white, 0);                          // bar
                for (var i = 0; i < 5; i++) Box(72 + i * 11, 101, 8, 8, i == 0 ? icon : new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)), 2);
                break;
            case ShellStyle.Material:
                Box(54, 6, 88, 88, white, 12);                          // drawer
                Box(62, 13, 72, 10, new SolidColorBrush(Color.FromRgb(0xE3, 0xDE, 0xF0)), 5); // search pill
                for (var row = 0; row < 4; row++)
                    for (var col = 0; col < 5; col++)
                        Dot(64 + col * 14, 30 + row * 15, 9, new SolidColorBrush(Color.FromRgb(0x67, 0x50, 0xA4)));
                Box(0, 98, 196, 14, new SolidColorBrush(Color.FromArgb(0xF0, 0xF3, 0xEE, 0xFA)), 0);
                Dot(70, 100, 10, new SolidColorBrush(Color.FromRgb(0xE3, 0xDE, 0xF0)));
                for (var i = 0; i < 4; i++) Dot(86 + i * 12, 100.5, 9, new SolidColorBrush(Color.FromRgb(0x67, 0x50, 0xA4)));
                Box(156, 100, 34, 10, new SolidColorBrush(Color.FromRgb(0xE3, 0xDE, 0xF0)), 5);
                break;
            default:
                Box(0, 0, 196, 9, new SolidColorBrush(Color.FromArgb(0xC0, 0xF8, 0xF8, 0xF8)), 0); // menu bar
                Box(46, 94, 104, 14, new SolidColorBrush(Color.FromArgb(0xB0, 0xF8, 0xF8, 0xF8)), 5); // dock
                for (var i = 0; i < 7; i++) Box(51 + i * 14, 96.5, 9, 9, new SolidColorBrush(Color.FromRgb(dark.R, dark.G, dark.B)), 2.5);
                break;
        }
        return canvas;
    }

    private static UIElement Positioned(UIElement e, double x, double y)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        return e;
    }

    private UIElement Segment(string text, bool selected, Action choose)
    {
        var button = new ToggleButton
        {
            Content = text,
            IsChecked = selected,
            MinWidth = 96,
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 6, 0),
        };
        button.Click += (_, _) => { if (!selected) choose(); else button.IsChecked = true; };
        return button;
    }

    /// <summary>A round colour choice; the first one (null) is Windows' own accent colour.</summary>
    private UIElement Swatch(string? hex, bool selected)
    {
        var color = Theme.ParseColor(hex);
        Brush fill = color is { } c ? new SolidColorBrush(c) : new SolidColorBrush(SafeWindowsAccent());
        var dot = new Grid { Width = 36, Height = 36, Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand, ToolTip = hex is null ? Strings.SetAccentWindows : hex };
        dot.Children.Add(new Ellipse { Fill = fill, Stroke = selected ? _theme.Text : _theme.MenuBorder, StrokeThickness = selected ? 3 : 1 });
        if (hex is null)
            dot.Children.Add(new TextBlock
            {
                Text = "\uE895", // Windows' "sync" glyph: follows Windows
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 14,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        else if (selected)
            dot.Children.Add(new TextBlock
            {
                Text = "\uE73E", // check mark
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 14,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        if (!selected)
            dot.MouseLeftButtonUp += (_, _) => { UiSettings.Current.Accent = hex; SaveLook(); };
        return dot;
    }

    private static Color SafeWindowsAccent()
    {
        try { return SystemColors.AccentColor; }
        catch { return Color.FromRgb(0x00, 0x67, 0xC0); }
    }

    private UIElement Toggle(string text, string? hint, bool on, Action<bool> changed, double top = 0)
    {
        var box = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, top, 0, 0) };
        var label = new StackPanel();
        label.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        if (hint is not null)
            label.Children.Add(new TextBlock { Text = hint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap });
        box.Content = label;
        box.Click += (_, _) => changed(box.IsChecked == true);
        return box;
    }

    private static Button PlainButton(string text, Action click)
    {
        var button = new Button { Content = text, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
        button.Click += (_, _) => click();
        return button;
    }

    private static void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write($"Settings: could not open {target}: {ex.Message}");
        }
    }
}
