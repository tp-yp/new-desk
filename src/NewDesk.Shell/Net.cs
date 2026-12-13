using System.Net;
using System.Net.Http;

namespace NewDesk.Shell;

/// <summary>
/// NewDesk's way out to the internet (weather, headlines, exchange rates, mail, the translation pack).
/// <para>
/// Every request is started on a worker thread: before HttpClient's first await it asks Windows for the
/// proxy settings synchronously (WinHTTP, which may look for a proxy on the network), and with no network or
/// a network without internet that can take 10-20 seconds. Started from the UI thread, that froze the taskbar.
/// </para>
/// A short connect timeout makes an unreachable site give up early; nothing is fetched while Windows says
/// there is no internet (see <see cref="NetworkStatus.InternetLikely"/>).
/// </summary>
internal static class Net
{
    /// <summary>How long a connection may take to open before the site counts as unreachable.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(6);

    public static HttpClient Client(TimeSpan timeout, bool decompress = false, bool cookies = true, bool redirects = true) =>
        new(new SocketsHttpHandler
        {
            ConnectTimeout = ConnectTimeout,
            AutomaticDecompression = decompress ? DecompressionMethods.All : DecompressionMethods.None,
            UseCookies = cookies,
            AllowAutoRedirect = redirects,
            // A new address after a network change (DNS answers change) without restarting NewDesk.
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        { Timeout = timeout };

    /// <summary>Runs <paramref name="work"/> on a worker thread, so nothing of it (proxy lookup, DNS, reading) runs on the UI thread.</summary>
    public static Task<T> Off<T>(Func<Task<T>> work) => Task.Run(work);

    /// <summary>Whether it is worth trying the internet now (false when Windows reports no network or no internet).</summary>
    public static bool Online => NetworkStatus.InternetLikely;
}
