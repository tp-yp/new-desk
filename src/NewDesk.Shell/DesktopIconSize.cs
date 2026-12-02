namespace NewDesk.Shell;

/// <summary>
/// The desktop icons' size, as chosen in settings: the picture, and the cell each icon takes (room for two
/// lines of name under it). Read when the desktop window is made; settings open the desktop again after a change.
/// </summary>
public static class DesktopIconSize
{
    public static double Picture => UiSettings.Current.DesktopIconSizeValid;

    /// <summary>Above 48 px the 256 px picture is used, so big icons are sharp.</summary>
    public static bool Big => Picture > 48;

    public static double CellWidth => Picture switch
    {
        <= 32 => 72,
        <= 40 => 78,
        <= 48 => 84,
        <= 64 => 100,
        <= 80 => 116,
        _ => 132,
    };

    public static double CellHeight => Picture + 54;

    public static double ItemWidth => CellWidth - 8;
}
