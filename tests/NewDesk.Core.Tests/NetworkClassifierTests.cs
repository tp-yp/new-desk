using NewDesk.Core;
using Xunit;

namespace NewDesk.Core.Tests;

public class NetworkClassifierTests
{
    private static AdapterInfo Wifi(bool up = true, bool gw = true) => new("Wi-Fi", up, IsWireless: true, IsWired: false, gw);
    private static AdapterInfo Cable(bool up = true, bool gw = true) => new("Ethernet", up, IsWireless: false, IsWired: true, gw);

    [Fact]
    public void No_adapters_means_no_network() =>
        Assert.Equal(NetworkKind.None, NetworkClassifier.Classify([]).Kind);

    [Fact]
    public void Wifi_with_gateway_is_wireless() =>
        Assert.Equal((NetworkKind.Wireless, "Wi-Fi"), NetworkClassifier.Classify([Wifi()]));

    [Fact]
    public void Cable_wins_over_wifi() =>
        Assert.Equal(NetworkKind.Wired, NetworkClassifier.Classify([Wifi(), Cable()]).Kind);

    [Fact]
    public void Adapters_without_gateway_or_down_are_ignored() =>
        Assert.Equal(NetworkKind.Wireless, NetworkClassifier.Classify([Cable(gw: false), Cable(up: false), Wifi()]).Kind);
}
