using System.Globalization;
using System.Windows.Data;
using ManagedShell.WindowsTray;

namespace NewDesk.Shell;

/// <summary>True for Windows' own monochrome tray icons (volume, battery, network, microphone, location).</summary>
public sealed class SystemIconConverter : IValueConverter
{
    private static readonly HashSet<Guid> Monochrome =
    [
        Guid.Parse(NotificationArea.VOLUME_GUID),
        Guid.Parse(NotificationArea.POWER_GUID),
        Guid.Parse(NotificationArea.NETWORK_GUID),
        Guid.Parse(NotificationArea.MICROPHONE_GUID),
        Guid.Parse(NotificationArea.LOCATION_GUID),
    ];

    public static bool IsSystemIcon(NotifyIcon icon) => Monochrome.Contains(icon.GUID);

    /// <summary>The Windows settings page a right-click on a system icon opens.</summary>
    public static string SettingsPage(NotifyIcon icon) =>
        icon.GUID == Guid.Parse(NotificationArea.VOLUME_GUID) ? "ms-settings:sound"
        : icon.GUID == Guid.Parse(NotificationArea.POWER_GUID) ? "ms-settings:batterysaver"
        : icon.GUID == Guid.Parse(NotificationArea.MICROPHONE_GUID) ? "ms-settings:privacy-microphone"
        : icon.GUID == Guid.Parse(NotificationArea.LOCATION_GUID) ? "ms-settings:privacy-location"
        : "ms-settings:network-status";

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is NotifyIcon icon && IsSystemIcon(icon);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
