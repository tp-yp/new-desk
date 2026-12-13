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
        // Windows tells when a network gains or loses its way to the internet.
        try { Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged += OnWindowsStatusChanged; }
        catch (Exception ex) { Log.Write($"Network: no status events ({ex.Message})."); }
        // Signal strength changes without any network event, so look again now and then.
        _signal = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(10) };
        _signal.Tick += (_, _) => Refresh();
        _signal.Start();
        Refresh();
    }

    private int _reading;
    private string? _loggedNoInternet;

    public StatusIconKind IconKind { get; private set; } = StatusIconKind.NoNetwork;
    /// <summary>Wi-Fi arcs lit (1-4).</summary>
    public int Level { get; private set; } = 4;
    public string Tooltip { get; private set; } = Strings.NetworkNone;
    /// <summary>The Wi-Fi network's name, when connected over Wi-Fi.</summary>
    public string? WifiName { get; private set; }
    public bool IsConnected => IconKind != StatusIconKind.NoNetwork;
    /// <summary>Connected to a network that has no way to the internet (or only a sign-in page).</summary>
    public bool NoInternet { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    private static volatile bool _internetLikely = true;

    /// <summary>
    /// False while Windows reports no network, or a network without internet: then NewDesk does not try to
    /// reach websites (each attempt would only wait for its timeout). True until the first reading.
    /// </summary>
    public static bool InternetLikely => _internetLikely;

    /// <summary>Raised on the UI thread when the internet came back after being gone.</summary>
    public static event Action? InternetBack;

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    private void OnWindowsStatusChanged(object? sender) => Refresh();

    private sealed record Reading(StatusIconKind IconKind, int Level, bool NoInternet, string? WifiName, string? Name, string Best);

    /// <summary>
    /// Reads the network state on a worker thread and shows it on the UI thread. Windows' connection
    /// calls can take a long time (right after waking, or on a network without internet): read on the
    /// UI thread they froze the taskbar and the desktop. One reading at a time; a request while one runs
    /// is dropped (the next timer tick reads again).
    /// </summary>
    public void Refresh()
    {
        if (Interlocked.Exchange(ref _reading, 1) == 1) return;
        Task.Run(() =>
        {
            Reading? r = null;
            try { r = Read(); }
            catch (Exception ex) { Log.Write($"Reading network state failed: {ex.Message}"); }
            finally { Volatile.Write(ref _reading, 0); }
            if (r is not null) _dispatcher.BeginInvoke(() => Apply(r), DispatcherPriority.Background);
        });
    }

    private void Apply(Reading r)
    {
        // Logged only when it changes (it used to fill the log every 10 seconds).
        var note = r.Name is not null && r.NoInternet ? $"{r.Name}/{r.Best}" : null;
        if (note != _loggedNoInternet)
        {
            if (note is not null) Log.Write($"Network: connected without internet (best level {r.Best}).");
            else if (_loggedNoInternet is not null) Log.Write("Network: internet is back (or no network).");
            _loggedNoInternet = note;
        }
        var internet = r.IconKind != StatusIconKind.NoNetwork && !r.NoInternet;
        var wasOffline = !_internetLikely;
        _internetLikely = internet;
        if (internet && wasOffline) InternetBack?.Invoke();
        var oldTooltip = Tooltip;
        var same = r.IconKind == IconKind && r.Level == Level && r.NoInternet == NoInternet && r.WifiName == WifiName;
        IconKind = r.IconKind;
        Level = r.Level;
        NoInternet = r.NoInternet;
        WifiName = r.WifiName;
        Tooltip = IconKind == StatusIconKind.NoNetwork
            ? Strings.NetworkNone
            : string.Format(System.Globalization.CultureInfo.CurrentCulture, NoInternet ? Strings.NetworkNoInternet : Strings.NetworkConnected, WifiName ?? r.Name);
        if (same && Tooltip == oldTooltip) return;
        foreach (var p in new[] { nameof(IconKind), nameof(Level), nameof(Tooltip), nameof(WifiName), nameof(IsConnected), nameof(NoInternet) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    }

    private static Reading Read()
    {
        string? name = null;
        StatusIconKind iconKind;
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
            iconKind = kind switch
            {
                NetworkKind.Wireless => StatusIconKind.Wifi,
                NetworkKind.Wired => StatusIconKind.Wired,
                _ => StatusIconKind.NoNetwork,
            };
        }
        catch (Exception ex)
        {
            Log.Write($"Reading network state failed: {ex.Message}");
            iconKind = StatusIconKind.NoNetwork;
        }

        string? wifiName = null;
        var level = 4;
        var noInternet = false;
        var bestText = "";
        if (iconKind != StatusIconKind.NoNetwork)
        {
            // Like Windows: a network without internet shows "No internet", not "Connected".
            try
            {
                var best = Windows.Networking.Connectivity.NetworkInformation.GetConnectionProfiles()
                    .Select(p => SafeLevel(p))
                    .DefaultIfEmpty(Windows.Networking.Connectivity.NetworkConnectivityLevel.None)
                    .Max();
                noInternet = best != Windows.Networking.Connectivity.NetworkConnectivityLevel.InternetAccess;
                bestText = best.ToString();
            }
            catch (Exception ex)
            {
                Log.Write($"Reading internet access failed: {ex.Message}");
            }
        }
        if (iconKind == StatusIconKind.Wifi)
        {
            // Windows' own connection information: signal bars and the network's name.
            try
            {
                var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
                if (profile is { IsWlanConnectionProfile: true })
                {
                    if (profile.GetSignalBars() is { } bars) level = StatusLevels.WifiArcs(bars);
                    wifiName = profile.WlanConnectionProfileDetails?.GetConnectedSsid() is { Length: > 0 } ssid ? ssid : profile.ProfileName;
                }
            }
            catch (Exception ex)
            {
                Log.Write($"Reading Wi-Fi signal failed: {ex.Message}");
            }
        }

        return new Reading(iconKind, level, noInternet, wifiName, name, bestText);
    }

    private static Windows.Networking.Connectivity.NetworkConnectivityLevel SafeLevel(Windows.Networking.Connectivity.ConnectionProfile profile)
    {
        try { return profile.GetNetworkConnectivityLevel(); }
        catch (Exception) { return Windows.Networking.Connectivity.NetworkConnectivityLevel.None; }
    }

    private static bool SafeHasGateway(NetworkInterface n)
    {
        try { return n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.IPv6Any)); }
        catch (NetworkInformationException) { return false; }
    }

    public void Dispose()
    {
        _signal.Stop();
        try { Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged -= OnWindowsStatusChanged; }
        catch (Exception) { }
        NetworkChange.NetworkAddressChanged -= OnChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnChanged;
    }
}
