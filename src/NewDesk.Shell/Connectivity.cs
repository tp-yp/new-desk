using System.Management;
using Windows.Devices.Radios;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Wi-Fi and Bluetooth on/off, through Windows' Radio API (the same switch as in Windows' quick
/// settings; no admin needed). Every call is guarded: if Windows refuses, the tile falls back to
/// opening the matching Windows settings page.
/// </summary>
internal static class RadioSwitch
{
    private static Radio? _wifi, _bluetooth;
    private static bool _loaded;

    public static event Action? Changed;

    public static async Task LoadAsync()
    {
        if (_loaded) return;
        try
        {
            if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed)
            {
                Log.Write("Radios: Windows did not allow access to Wi-Fi/Bluetooth switches.");
                return;
            }
            foreach (var radio in await Radio.GetRadiosAsync())
            {
                if (radio.Kind == RadioKind.WiFi && _wifi is null) _wifi = radio;
                else if (radio.Kind == RadioKind.Bluetooth && _bluetooth is null) _bluetooth = radio;
                else continue;
                radio.StateChanged += (_, _) => Changed?.Invoke();
            }
            _loaded = true;
        }
        catch (Exception ex)
        {
            Log.Write($"Radios: could not read ({ex.GetType().Name}: {ex.Message}).");
        }
    }

    public static bool HasWifi => _wifi is not null;
    public static bool HasBluetooth => _bluetooth is not null;
    public static bool WifiOn => _wifi?.State == RadioState.On;
    public static bool BluetoothOn => _bluetooth?.State == RadioState.On;

    public static Task<bool> SetWifiAsync(bool on) => SetAsync(_wifi, on);
    public static Task<bool> SetBluetoothAsync(bool on) => SetAsync(_bluetooth, on);

    private static async Task<bool> SetAsync(Radio? radio, bool on)
    {
        if (radio is null) return false;
        try
        {
            var result = await radio.SetStateAsync(on ? RadioState.On : RadioState.Off);
            if (result != RadioAccessStatus.Allowed) Log.Write($"Radios: switching {radio.Kind} {(on ? "on" : "off")} returned {result}.");
            return result == RadioAccessStatus.Allowed;
        }
        catch (Exception ex)
        {
            Log.Write($"Radios: switching {radio.Kind} failed: {ex.Message}");
            return false;
        }
    }
}

/// <summary>One Wi-Fi network in the list.</summary>
public sealed class WifiNetworkItem
{
    internal WifiNetworkItem(WiFiAvailableNetwork network, bool connected)
    {
        Network = network;
        IsConnected = connected;
    }

    internal WiFiAvailableNetwork Network { get; }
    public string Name => string.IsNullOrEmpty(Network.Ssid) ? Strings.WifiHidden : Network.Ssid;
    public bool IsConnected { get; }
    public bool IsSecured => Network.SecuritySettings.NetworkAuthenticationType is not (NetworkAuthenticationType.Open80211 or NetworkAuthenticationType.None);
    /// <summary>Wi-Fi arcs lit (1-4).</summary>
    public int Arcs => NewDesk.Core.StatusLevels.WifiArcs(Network.SignalBars);
    public string Status => IsConnected ? Strings.WifiConnected : IsSecured ? Strings.WifiSecured : Strings.WifiOpen;
}

/// <summary>
/// Lists and joins Wi-Fi networks through Windows' WiFi API. Joining a new secured network with a
/// password saves it the way Windows does when you join from its own list.
/// </summary>
internal static class WifiNetworks
{
    private static WiFiAdapter? _adapter;

    public enum ConnectResult { Connected, NeedsPassword, Failed }

    private static async Task<WiFiAdapter?> AdapterAsync()
    {
        if (_adapter is not null) return _adapter;
        if (await WiFiAdapter.RequestAccessAsync() != WiFiAccessStatus.Allowed)
        {
            Log.Write("Wi-Fi: Windows did not allow access to the Wi-Fi adapter (location permission?).");
            return null;
        }
        var adapters = await WiFiAdapter.FindAllAdaptersAsync();
        return _adapter = adapters.Count > 0 ? adapters[0] : null;
    }

    /// <summary>Scans and returns the networks, strongest first, the connected one on top. Null when Windows refuses.</summary>
    public static async Task<List<WifiNetworkItem>?> ScanAsync()
    {
        try
        {
            if (await AdapterAsync() is not { } adapter) return null;
            await adapter.ScanAsync();
            string? connected = null;
            try
            {
                var profile = await adapter.NetworkAdapter.GetConnectedProfileAsync();
                connected = profile?.WlanConnectionProfileDetails?.GetConnectedSsid();
            }
            catch (Exception ex)
            {
                Log.Write($"Wi-Fi: could not read the connected network: {ex.Message}");
            }
            return adapter.NetworkReport.AvailableNetworks
                .GroupBy(n => n.Ssid)
                .Select(g => g.OrderByDescending(n => n.NetworkRssiInDecibelMilliwatts).First())
                .Where(n => !string.IsNullOrEmpty(n.Ssid))
                .Select(n => new WifiNetworkItem(n, connected is not null && n.Ssid == connected))
                .OrderByDescending(n => n.IsConnected)
                .ThenByDescending(n => n.Network.SignalBars)
                .ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Write($"Wi-Fi: scan failed ({ex.GetType().Name}: {ex.Message}).");
            return null;
        }
    }

    public static async Task<ConnectResult> ConnectAsync(WifiNetworkItem item, string? password)
    {
        try
        {
            if (await AdapterAsync() is not { } adapter) return ConnectResult.Failed;
            var result = password is null
                ? await adapter.ConnectAsync(item.Network, WiFiReconnectionKind.Automatic)
                : await adapter.ConnectAsync(item.Network, WiFiReconnectionKind.Automatic, new PasswordCredential { Password = password });
            Log.Write($"Wi-Fi: connect to {item.Name}: {result.ConnectionStatus}.");
            return result.ConnectionStatus switch
            {
                WiFiConnectionStatus.Success => ConnectResult.Connected,
                WiFiConnectionStatus.InvalidCredential when item.IsSecured => ConnectResult.NeedsPassword,
                WiFiConnectionStatus.UnspecifiedFailure when item.IsSecured && password is null => ConnectResult.NeedsPassword,
                _ => ConnectResult.Failed,
            };
        }
        catch (Exception ex)
        {
            Log.Write($"Wi-Fi: connect to {item.Name} failed ({ex.GetType().Name}: {ex.Message}).");
            return item.IsSecured && password is null ? ConnectResult.NeedsPassword : ConnectResult.Failed;
        }
    }

    public static async Task DisconnectAsync()
    {
        try
        {
            if (await AdapterAsync() is { } adapter) adapter.Disconnect();
        }
        catch (Exception ex)
        {
            Log.Write($"Wi-Fi: disconnect failed: {ex.Message}");
        }
    }
}

/// <summary>
/// Screen brightness of a laptop's built-in screen, through WMI (no admin needed). External monitors
/// usually don't support it; then there is no brightness slider, as in Windows.
/// </summary>
internal static class Brightness
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static int? _pending;

    public static Task<int?> ReadAsync() => Task.Run(() =>
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\WMI"), new SelectQuery("WmiMonitorBrightness"));
            foreach (ManagementObject o in searcher.Get())
                using (o)
                    if (o["Active"] is true && o["CurrentBrightness"] is byte b) return (int?)b;
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            // No built-in screen (desktop PC) or WMI unavailable: no slider.
        }
        return null;
    });

    /// <summary>Sets brightness in the background; while one change is running, only the newest value waits.</summary>
    public static void Set(int percent)
    {
        _pending = Math.Clamp(percent, 0, 100);
        if (Gate.CurrentCount == 0) return;
        _ = Task.Run(async () =>
        {
            await Gate.WaitAsync();
            try
            {
                while (_pending is { } value)
                {
                    _pending = null;
                    Apply(value);
                }
            }
            finally { Gate.Release(); }
        });
    }

    private static void Apply(int percent)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\WMI"), new SelectQuery("WmiMonitorBrightnessMethods"));
            foreach (ManagementObject o in searcher.Get())
                using (o)
                    o.InvokeMethod("WmiSetBrightness", [(uint)1, (byte)percent]);
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            Log.Write($"Brightness: could not set ({ex.Message}).");
        }
    }
}
