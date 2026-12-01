using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace NewDesk.Shell;

/// <summary>The overall look of NewDesk, chosen in NewDesk's settings.</summary>
public enum ShellStyle
{
    /// <summary>Like Windows 11: centred taskbar, Start with pinned apps, quick settings tiles.</summary>
    Windows11,
    /// <summary>Like Android (Material You): app drawer, rounded tiles, desktop-mode taskbar.</summary>
    Material,
    /// <summary>Like a Mac with the "glass" look: a dock at the bottom, a bar at the top of the screen.</summary>
    Mac,
}

/// <summary>Light or dark: follow Windows, or always one of them.</summary>
public enum ColorMode
{
    System,
    Light,
    Dark,
}

/// <summary>
/// Every colour and shape NewDesk's windows use, for one style in light or dark. Windows read
/// <see cref="Theme.Current"/> when they are built; when the user changes the look, NewDesk builds
/// its windows again (so no window has to follow changes on its own).
/// </summary>
public sealed class ShellTheme
{
    public ShellStyle Style { get; }
    public bool IsLight { get; }
    public bool IsMaterial => Style == ShellStyle.Material;
    public bool IsMac => Style == ShellStyle.Mac;

    /// <summary>Start opens as a grid of every program (Android's drawer; the Mac's apps screen).</summary>
    public bool UsesDrawer => IsMaterial || IsMac;

    /// <summary>
    /// Frosted glass bars (every look, when transparency is on): NewDesk blurs the desktop picture behind
    /// the bar itself, so it works whatever Windows' own transparency switch says.
    /// </summary>
    public bool Glass => Transparent;

    /// <summary>How see-through the glass is, in percent (the user's choice in settings).</summary>
    public int TransparencyLevel { get; }

    /// <summary>The bar's colour with nothing see-through (under the glass until the picture is ready).</summary>
    public Brush SolidBar { get; } = Brushes.Transparent;

    /// <summary>Mac: the light edge around glass surfaces (the dock, the top bar's pills).</summary>
    public Brush GlassRim { get; } = Brushes.Transparent;

    /// <summary>The tint laid over the blurred picture behind the bars (its strength follows the level).</summary>
    public Brush GlassTint { get; } = Brushes.Transparent;

    /// <summary>
    /// The pop-ups are transparent windows that draw their own rounded sheet: Material's large corners,
    /// and every look's glass (a blurred picture of what is behind, taken as the pop-up opens).
    /// </summary>
    public bool RoundedByWpf => IsMaterial || Glass;

    /// <summary>Start and the panels are see-through (frosted glass), as much as the level says.</summary>
    public bool UseBackdrop { get; }

    /// <summary>The user turned on transparency: the taskbar is see-through with a blur behind it.</summary>
    public bool Transparent { get; }

    public Color AccentColor { get; }
    public Brush Accent { get; }
    /// <summary>Text and icons on the accent colour.</summary>
    public Brush OnAccent { get; }
    /// <summary>A soft accent (Material "primary container"; Windows a faint accent wash).</summary>
    public Brush AccentSoft { get; }
    public Brush OnAccentSoft { get; }

    public Brush BarBackground { get; }
    public Brush Text { get; }
    public Brush SubtleText { get; }
    public Brush Hover { get; }
    public Brush Active { get; }
    public Brush MenuBackground { get; }
    /// <summary>The menu colour without see-through, for windows that never get the backdrop.</summary>
    public Brush SolidMenu { get; }
    public Brush MenuFooter { get; }
    public Brush MenuBorder { get; }
    public Brush Card { get; }
    /// <summary>A quick settings tile that is off.</summary>
    public Brush TileOff { get; }
    /// <summary>The rounded holder of the app icons on the bar (Material), else transparent.</summary>
    public Brush Dock { get; }
    /// <summary>Background of round buttons and pills (search box, status pill, power button).</summary>
    public Brush Chip { get; }
    public Brush Flashing { get; }

    public Brush BatteryCharging { get; }
    public Brush BatteryLow { get; }
    public Brush BatteryCritical { get; }

    public CornerRadius PanelRadius { get; }
    public CornerRadius ControlRadius { get; }
    public CornerRadius BarButtonRadius { get; }
    public CornerRadius TileRadius { get; }
    public CornerRadius SearchRadius { get; }
    public CornerRadius CardRadius { get; }

    /// <summary>Running-app marks under taskbar buttons: running, and in front.</summary>
    public double IndicatorWidth { get; }
    public double IndicatorActiveWidth { get; }
    public double IndicatorHeight { get; }
    public double IndicatorRadius => IndicatorHeight / 2;

    /// <summary>Taskbar app buttons: width and icon size.</summary>
    public double TaskButtonWidth { get; }
    public double TaskIconSize { get; }

    /// <summary>The quick settings and clock buttons on the bar (Material: pills).</summary>
    public double PillHeight { get; }
    public Thickness PillPadding { get; }

    public FontFamily HeadingFont { get; }

    public ShellTheme(ShellStyle style, bool light, Color? accent, bool transparency, int transparencyLevel = DefaultTransparencyLevel)
    {
        TransparencyLevel = Math.Clamp(transparencyLevel, 0, 100);
        var level = TransparencyLevel;
        // The tint over the glass, and the panels' see-through surfaces, follow the level.
        byte Tint() => (byte)Math.Round(255 * (1 - level / 100.0));
        byte Panel() => (byte)Math.Round(255 * (1 - level / 100.0 * 0.56));
        Style = style;
        IsLight = light;
        Transparent = transparency;
        var a = accent ?? WindowsAccent(light, Style);
        HeadingFont = new FontFamily("Segoe UI Variable Display, Segoe UI");

        BatteryCharging = Frozen(light ? Rgb(0x0E, 0x6B, 0x0E) : Rgb(0x6C, 0xCB, 0x5F));
        BatteryLow = Frozen(light ? Rgb(0xCA, 0x50, 0x10) : Rgb(0xF7, 0x93, 0x4C));
        BatteryCritical = Frozen(light ? Rgb(0xC4, 0x2B, 0x1C) : Rgb(0xFF, 0x6B, 0x6B));
        Flashing = Frozen(Color.FromArgb(0x66, 0xE8, 0x8A, 0x1A));

        if (IsMaterial)
        {
            // Material You tones, all taken from the accent's hue: tinted surfaces, a strong primary.
            var hue = ToHsl(a);
            Color Tone(double lightness, double saturation) => FromHsl(hue.H, Math.Min(hue.S, saturation), lightness);

            var primary = light ? Tone(0.40, 0.75) : Tone(0.80, 0.70);
            AccentColor = primary;
            Accent = Frozen(primary);
            OnAccent = Frozen(light ? Colors.White : Tone(0.18, 0.80));
            AccentSoft = Frozen(light ? Tone(0.90, 0.80) : Tone(0.30, 0.55));
            OnAccentSoft = Frozen(light ? Tone(0.12, 0.80) : Tone(0.92, 0.80));

            var surface = light ? Tone(0.975, 0.30) : Tone(0.07, 0.18);
            var materialBar = light ? Tone(0.94, 0.25) : Tone(0.10, 0.16);
            SolidBar = Frozen(materialBar);
            BarBackground = Frozen(SeeThrough(materialBar, transparency, level));
            GlassTint = Frozen(Color.FromArgb(Tint(), materialBar.R, materialBar.G, materialBar.B));
            SolidMenu = Frozen(surface);
            MenuBackground = Frozen(transparency ? Color.FromArgb(Panel(), surface.R, surface.G, surface.B) : surface);
            MenuFooter = Frozen(light ? Tone(0.93, 0.25) : Tone(0.12, 0.16));
            Card = Frozen(light ? Tone(0.93, 0.25) : Tone(0.13, 0.16));
            TileOff = Frozen(light ? Tone(0.89, 0.22) : Tone(0.19, 0.14));
            Dock = Frozen(light ? Tone(0.89, 0.22) : Tone(0.17, 0.14));
            // Dark: the pills on the bar only a little lighter than the bar, so they don't glare.
            Chip = Frozen(light ? Tone(0.89, 0.22) : Tone(0.15, 0.12));
            Text = Frozen(light ? Tone(0.11, 0.10) : Tone(0.91, 0.10));
            SubtleText = Frozen(light ? Tone(0.32, 0.10) : Tone(0.75, 0.10));
            Hover = Frozen(light ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
            Active = Frozen(light ? Color.FromArgb(0x10, 0, 0, 0) : Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            MenuBorder = Frozen(light ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));

            PanelRadius = new CornerRadius(28);
            ControlRadius = new CornerRadius(20);
            BarButtonRadius = new CornerRadius(20);
            TileRadius = new CornerRadius(22);
            SearchRadius = new CornerRadius(26);
            CardRadius = new CornerRadius(20);
            IndicatorWidth = 4;
            IndicatorActiveWidth = 14;
            IndicatorHeight = 4;
            TaskButtonWidth = 48;
            TaskIconSize = 28;
            PillHeight = 36;
            PillPadding = new Thickness(14, 0, 14, 0);
            return;
        }

        if (IsMac)
        {
            // A Mac with the glass look: neutral greys, the accent only where something is chosen,
            // large soft corners, and frosted see-through surfaces with a thin light rim.
            UseBackdrop = transparency;
            AccentColor = a;
            Accent = Frozen(a);
            OnAccent = Frozen(Colors.White);
            AccentSoft = Frozen(Color.FromArgb(light ? (byte)0x2E : (byte)0x44, a.R, a.G, a.B));
            OnAccentSoft = Frozen(light ? Rgb(0x1D, 0x1D, 0x1F) : Rgb(0xF5, 0xF5, 0xF7));
            Text = Frozen(light ? Rgb(0x1D, 0x1D, 0x1F) : Rgb(0xF5, 0xF5, 0xF7));
            SubtleText = Frozen(light ? Rgb(0x6E, 0x6E, 0x73) : Rgb(0xA1, 0xA1, 0xA6));
            Hover = Frozen(light ? Color.FromArgb(0x1A, 0, 0, 0) : Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
            Active = Brushes.Transparent; // the Mac marks running programs with a dot only
            MenuBorder = Frozen(light ? Color.FromArgb(0x22, 0, 0, 0) : Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
            GlassRim = Frozen(light ? Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF));
            GlassTint = Frozen(light ? Color.FromArgb(Tint(), 0xFA, 0xFA, 0xFC) : Color.FromArgb(Tint(), 0x1C, 0x1C, 0x1E));
            SolidMenu = Frozen(light ? Rgb(0xF5, 0xF5, 0xF7) : Rgb(0x2A, 0x2A, 0x2D));
            MenuBackground = Frozen(UseBackdrop
                ? (light ? Color.FromArgb(Panel(), 0xF5, 0xF5, 0xF7) : Color.FromArgb(Panel(), 0x26, 0x26, 0x29))
                : (light ? Rgb(0xF5, 0xF5, 0xF7) : Rgb(0x2A, 0x2A, 0x2D)));
            MenuFooter = Frozen(UseBackdrop
                ? (light ? Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x30, 0x10, 0x10, 0x10))
                : (light ? Rgb(0xEC, 0xEC, 0xEF) : Rgb(0x24, 0x24, 0x27)));
            Card = Frozen(UseBackdrop
                ? (light ? Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF))
                : (light ? Rgb(0xFF, 0xFF, 0xFF) : Rgb(0x36, 0x36, 0x3A)));
            TileOff = Frozen(UseBackdrop
                ? (light ? Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF))
                : (light ? Rgb(0xFF, 0xFF, 0xFF) : Rgb(0x3A, 0x3A, 0x3E)));
            // Solid (no glass): the top bar and the dock in the window colour.
            BarBackground = SolidBar = Frozen(light ? Rgb(0xEC, 0xEC, 0xEF) : Rgb(0x26, 0x26, 0x29));
            Dock = Frozen(light ? Rgb(0xE4, 0xE4, 0xE8) : Rgb(0x2E, 0x2E, 0x32));
            Chip = Frozen(light ? Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));

            PanelRadius = new CornerRadius(16);
            ControlRadius = new CornerRadius(8);
            BarButtonRadius = new CornerRadius(8);
            TileRadius = new CornerRadius(14);
            SearchRadius = new CornerRadius(10);
            CardRadius = new CornerRadius(14);
            IndicatorWidth = 4;
            IndicatorActiveWidth = 4;
            IndicatorHeight = 4;
            TaskButtonWidth = 56;
            TaskIconSize = 48;
            PillHeight = 24;
            PillPadding = new Thickness(8, 0, 8, 0);
            return;
        }

        // Windows 11.
        UseBackdrop = transparency;
        AccentColor = a;
        Accent = Frozen(a);
        OnAccent = Frozen(light ? Colors.White : Colors.Black);
        AccentSoft = Frozen(Color.FromArgb(light ? (byte)0x24 : (byte)0x38, a.R, a.G, a.B));
        OnAccentSoft = Frozen(light ? Rgb(0x1A, 0x1A, 0x1A) : Rgb(0xF0, 0xF0, 0xF0));
        var windowsBar = light ? Rgb(0xF3, 0xF3, 0xF3) : Rgb(0x20, 0x20, 0x20);
        SolidBar = Frozen(windowsBar);
        BarBackground = Frozen(SeeThrough(windowsBar, transparency, level));
        GlassTint = Frozen(Color.FromArgb(Tint(), windowsBar.R, windowsBar.G, windowsBar.B));
        Text = Frozen(light ? Rgb(0x1A, 0x1A, 0x1A) : Rgb(0xF0, 0xF0, 0xF0));
        SubtleText = Frozen(light ? Rgb(0x5F, 0x5F, 0x5F) : Rgb(0xC5, 0xC5, 0xC5));
        Hover = Frozen(light ? Color.FromArgb(0x16, 0, 0, 0) : Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        Active = Frozen(light ? Color.FromArgb(0x0C, 0, 0, 0) : Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));
        MenuBorder = Frozen(light ? Color.FromArgb(0x24, 0, 0, 0) : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
        SolidMenu = Frozen(light ? Rgb(0xF9, 0xF9, 0xF9) : Rgb(0x2B, 0x2B, 0x2B));
        // With the acrylic backdrop the surfaces are partly see-through, like Windows' own Start.
        MenuBackground = Frozen(UseBackdrop
            ? (light ? Color.FromArgb(Panel(), 0xF6, 0xF6, 0xF6) : Color.FromArgb(Panel(), 0x24, 0x24, 0x24))
            : (light ? Rgb(0xF9, 0xF9, 0xF9) : Rgb(0x2B, 0x2B, 0x2B)));
        MenuFooter = Frozen(UseBackdrop
            ? (light ? Color.FromArgb(0x50, 0xE6, 0xE6, 0xE6) : Color.FromArgb(0x50, 0x10, 0x10, 0x10))
            : (light ? Rgb(0xEE, 0xEE, 0xEE) : Rgb(0x24, 0x24, 0x24)));
        Card = Frozen(UseBackdrop
            ? (light ? Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF))
            : (light ? Rgb(0xFF, 0xFF, 0xFF) : Rgb(0x32, 0x32, 0x32)));
        TileOff = Card;
        Dock = Brushes.Transparent;
        Chip = Frozen(light ? Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));

        PanelRadius = new CornerRadius(8);
        ControlRadius = new CornerRadius(4);
        BarButtonRadius = new CornerRadius(5);
        TileRadius = new CornerRadius(6);
        SearchRadius = new CornerRadius(18);
        CardRadius = new CornerRadius(8);
        IndicatorWidth = 6;
        IndicatorActiveWidth = 16;
        IndicatorHeight = 3;
        TaskButtonWidth = 44;
        TaskIconSize = 24;
        PillHeight = 40;
        PillPadding = new Thickness(10, 0, 10, 0);
    }

    /// <summary>The Windows accent colour, in the shade Windows itself uses for light or dark.</summary>
    private static Color WindowsAccent(bool light, ShellStyle style)
    {
        try
        {
            if (style is ShellStyle.Material or ShellStyle.Mac) return SystemColors.AccentColor;
            return light ? SystemColors.AccentColorDark1 : SystemColors.AccentColorLight2;
        }
        catch
        {
            return Rgb(0x00, 0x67, 0xC0);
        }
    }

    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);

    /// <summary>How see-through glass is unless the user chooses otherwise, in percent.</summary>
    public const int DefaultTransparencyLevel = 50;

    /// <summary>The levels offered in settings.</summary>
    public static readonly int[] TransparencyLevels = [20, 35, 50, 65, 80];

    /// <summary>The bar's colour, partly see-through when transparency is on (a blur sits behind it).</summary>
    private static Color SeeThrough(Color c, bool transparent, int level) =>
        transparent ? Color.FromArgb((byte)Math.Round(255 * (1 - level / 100.0)), c.R, c.G, c.B) : c;

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static (double H, double S, double L) ToHsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2, h = 0, s = 0;
        if (max - min > 1e-6)
        {
            var d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            h /= 6;
        }
        return (h, s, l);
    }

    private static Color FromHsl(double h, double s, double l)
    {
        static double Channel(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }
        if (s < 1e-6)
        {
            var v = (byte)Math.Round(l * 255);
            return Color.FromRgb(v, v, v);
        }
        var q2 = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var p2 = 2 * l - q2;
        return Color.FromRgb(
            (byte)Math.Round(Channel(p2, q2, h + 1.0 / 3) * 255),
            (byte)Math.Round(Channel(p2, q2, h) * 255),
            (byte)Math.Round(Channel(p2, q2, h - 1.0 / 3) * 255));
    }
}

/// <summary>The look in use now, built from NewDesk's settings and Windows' light/dark setting (read only).</summary>
internal static class Theme
{
    private static ShellTheme? _current;

    public static ShellTheme Current => _current ??= Build();

    /// <summary>Raised after the look changed (NewDesk then rebuilds its windows).</summary>
    public static event Action? Changed;

    /// <summary>Re-reads the settings (after the user changed them, or Windows switched light/dark).</summary>
    public static void Reload()
    {
        _current = Build();
        ApplyToApplication();
        Changed?.Invoke();
    }

    /// <summary>For the self-check and screenshots: use exactly this look.</summary>
    public static void Use(ShellTheme theme)
    {
        _current = theme;
        ApplyToApplication();
    }

    /// <summary>WPF's own controls (text boxes, sliders, menus) follow the same light or dark.</summary>
    public static void ApplyToApplication()
    {
#pragma warning disable WPF0001
        if (Application.Current is { } app)
            app.ThemeMode = Current.IsLight ? ThemeMode.Light : ThemeMode.Dark;
#pragma warning restore WPF0001
    }

    private static ShellTheme Build()
    {
        var s = UiSettings.Current;
        var light = s.ColorMode switch
        {
            ColorMode.Light => true,
            ColorMode.Dark => false,
            _ => WindowsIsLight(),
        };
        // NewDesk's own switch decides (the user asked for it there), even when Windows' switch is off.
        if (s.Transparency && !WindowsTransparency())
            NewDesk.Platform.Log.Write("Look: transparency is on in NewDesk although Windows' transparency effects are off.");
        var glass = s.GlassOf(s.Style);
        return new ShellTheme(s.Style, light, ParseColor(s.Accent), glass.On, glass.Level);
    }

    public static Color? ParseColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        try
        {
            return ColorConverter.ConvertFromString(hex) is Color c ? c : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Windows' "app mode" light/dark setting.</summary>
    public static bool WindowsIsLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int value ? value != 0 : true;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>Windows' "Transparency effects" switch: when the user turned it off there, NewDesk is solid too.</summary>
    private static bool WindowsTransparency()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("EnableTransparency") is int value ? value != 0 : true;
        }
        catch
        {
            return true;
        }
    }
}
