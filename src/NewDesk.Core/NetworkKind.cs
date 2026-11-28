namespace NewDesk.Core;

public enum NetworkKind
{
    None,
    Wired,
    Wireless,
}

/// <summary>What one network adapter looks like right now.</summary>
public sealed record AdapterInfo(string Name, bool IsUp, bool IsWireless, bool IsWired, bool HasGateway);

public static class NetworkClassifier
{
    /// <summary>
    /// Picks what the network icon should show. Only adapters that are up and have a gateway count
    /// (that leaves out virtual adapters for VMs and VPN tunnels without a route). Wired wins over
    /// wireless, as on Windows.
    /// </summary>
    public static (NetworkKind Kind, string? AdapterName) Classify(IEnumerable<AdapterInfo> adapters)
    {
        AdapterInfo? wireless = null;
        foreach (var a in adapters)
        {
            if (!a.IsUp || !a.HasGateway) continue;
            if (a.IsWired) return (NetworkKind.Wired, a.Name);
            if (a.IsWireless) wireless ??= a;
        }
        return wireless is null ? (NetworkKind.None, null) : (NetworkKind.Wireless, wireless.Name);
    }
}
