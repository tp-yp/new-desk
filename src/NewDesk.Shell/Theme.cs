using System.Windows.Media;
using Microsoft.Win32;

namespace NewDesk.Shell;

/// <summary>Follows the Windows light/dark app setting (read only).</summary>
internal static class Theme
{
    public static bool IsLight()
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

    public static Brush BarBackground(bool light) => Frozen(light ? Color.FromRgb(0xF3, 0xF3, 0xF3) : Color.FromRgb(0x20, 0x20, 0x20));
    public static Brush Text(bool light) => Frozen(light ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Color.FromRgb(0xF0, 0xF0, 0xF0));
    public static Brush Hover(bool light) => Frozen(light ? Color.FromArgb(0x16, 0, 0, 0) : Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
    public static Brush Active(bool light) => Frozen(light ? Color.FromArgb(0x0C, 0, 0, 0) : Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));
    public static Brush MenuBackground(bool light) => Frozen(light ? Color.FromRgb(0xF9, 0xF9, 0xF9) : Color.FromRgb(0x2B, 0x2B, 0x2B));
    public static Brush MenuFooter(bool light) => Frozen(light ? Color.FromRgb(0xEE, 0xEE, 0xEE) : Color.FromRgb(0x24, 0x24, 0x24));
    public static Brush MenuBorder(bool light) => Frozen(light ? Color.FromArgb(0x24, 0, 0, 0) : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
    public static Brush SubtleText(bool light) => Frozen(light ? Color.FromRgb(0x5F, 0x5F, 0x5F) : Color.FromRgb(0xC5, 0xC5, 0xC5));
    public static Brush Card(bool light) => Frozen(light ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x32, 0x32, 0x32));
    /// <summary>Battery colours: dark green while charging, orange when low, red when very low.</summary>
    public static Brush BatteryCharging(bool light) => Frozen(light ? Color.FromRgb(0x0E, 0x6B, 0x0E) : Color.FromRgb(0x6C, 0xCB, 0x5F));
    public static Brush BatteryLow(bool light) => Frozen(light ? Color.FromRgb(0xCA, 0x50, 0x10) : Color.FromRgb(0xF7, 0x93, 0x4C));
    public static Brush BatteryCritical(bool light) => Frozen(light ? Color.FromRgb(0xC4, 0x2B, 0x1C) : Color.FromRgb(0xFF, 0x6B, 0x6B));
    public static Brush Flashing => Frozen(Color.FromArgb(0x66, 0xE8, 0x8A, 0x1A));

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
