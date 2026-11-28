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
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _signal;

    public NetworkStatus(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        NetworkChange.NetworkAddressChanged += OnChanged;
        NetworkChange.NetworkAvailabilityChanged += OnChanged;
        // Signal strength changes without any network event, so look again now and then.
        _signal = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(10) };
        _signal.Tick += (_, _) => Refresh();
        _signal.Start();
        Refresh();
    }

    public StatusIconKind IconKind { get; private set; } = StatusIconKind.NoNetwork;
    /// <summary>Wi-Fi arcs lit (1-4).</summary>
    public int Level { get; private set; } = 4;
    public string Tooltip { get; private set; } = Strings.NetworkNone;
    /// <summary>The Wi-Fi network's name, when connected over Wi-Fi.</summary>
    public string? WifiName { get; private set; }
    public bool IsConnected => IconKind != StatusIconKind.NoNetwork;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnChanged(object? sender, EventArgs e) => _dispatcher.BeginInvoke(Refresh);

    public void Refresh()
    {
        string? name = null;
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
            NetworkKind kind;
            (kind, name) = NetworkClassifier.Classify(adapters);
            IconKind = kind switch
            {
                NetworkKind.Wireless => StatusIconKind.Wifi,
                NetworkKind.Wired => StatusIconKind.Wired,
                _ => StatusIconKind.NoNetwork,
            };
        }
        catch (Exception ex)
        {
            Log.Write($"Reading network state failed: {ex.Message}");
            IconKind = StatusIconKind.NoNetwork;
        }

        WifiName = null;
        Level = 4;
        if (IconKind == StatusIconKind.Wifi)
        {
            // Windows' own connection information: signal bars and the network's name.
            try
            {
                var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
                if (profile is { IsWlanConnectionProfile: true })
                {
                    if (profile.GetSignalBars() is { } bars) Level = StatusLevels.WifiArcs(bars);
                    WifiName = profile.WlanConnectionProfileDetails?.GetConnectedSsid() is { Length: > 0 } ssid ? ssid : profile.ProfileName;
                }
            }
            catch (Exception ex)
            {
                Log.Write($"Reading Wi-Fi signal failed: {ex.Message}");
            }
        }

        Tooltip = IconKind == StatusIconKind.NoNetwork
            ? Strings.NetworkNone
            : string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.NetworkConnected, WifiName ?? name);
        foreach (var p in new[] { nameof(IconKind), nameof(Level), nameof(Tooltip), nameof(WifiName), nameof(IsConnected) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    }

    private static bool SafeHasGateway(NetworkInterface n)
    {
        try { return n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.IPv6Any)); }
        catch (NetworkInformationException) { return false; }
    }

    public void Dispose()
    {
        _signal.Stop();
        NetworkChange.NetworkAddressChanged -= OnChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnChanged;
    }
}
