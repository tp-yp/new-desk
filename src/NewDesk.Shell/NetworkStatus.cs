using System.ComponentModel;
using System.Net.NetworkInformation;
using System.Windows.Threading;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Our own network tray icon. Recent Windows 11 builds no longer hand the network icon to other
/// taskbars through the tray, so NewDesk works out the connection itself.
/// </summary>
public sealed class NetworkStatus : INotifyPropertyChanged, IDisposable
{
    // Segoe Fluent Icons glyphs (Windows 11 system font).
    private const string WifiGlyph = "";
    private const string WiredGlyph = "";
    private const string NoneGlyph = "";

    private readonly Dispatcher _dispatcher;

    public NetworkStatus(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        NetworkChange.NetworkAddressChanged += OnChanged;
        NetworkChange.NetworkAvailabilityChanged += OnChanged;
        Refresh();
    }

    public string Glyph { get; private set; } = NoneGlyph;
    public string Tooltip { get; private set; } = Strings.NetworkNone;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnChanged(object? sender, EventArgs e) => _dispatcher.BeginInvoke(Refresh);

    private void Refresh()
    {
        try
        {
            var adapters = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .Select(n => new AdapterInfo(
                    n.Name,
                    n.OperationalStatus == OperationalStatus.Up,
                    IsWireless: n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211,
                    IsWired: n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx,
                    HasGateway: SafeHasGateway(n)));

            var (kind, name) = NetworkClassifier.Classify(adapters);
            (Glyph, Tooltip) = kind switch
            {
                NetworkKind.Wireless => (WifiGlyph, string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.NetworkConnected, name)),
                NetworkKind.Wired => (WiredGlyph, string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.NetworkConnected, name)),
                _ => (NoneGlyph, Strings.NetworkNone),
            };
        }
        catch (Exception ex)
        {
            Log.Write($"Reading network state failed: {ex.Message}");
            (Glyph, Tooltip) = (NoneGlyph, Strings.NetworkNone);
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Glyph)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Tooltip)));
    }

    private static bool SafeHasGateway(NetworkInterface n)
    {
        try { return n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.IPv6Any)); }
        catch (NetworkInformationException) { return false; }
    }

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnChanged;
    }
}
