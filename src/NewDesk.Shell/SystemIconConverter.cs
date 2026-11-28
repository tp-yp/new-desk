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

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is NotifyIcon icon && Monochrome.Contains(icon.GUID);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
