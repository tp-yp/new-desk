using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Threading;
using System.Xml.Linq;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>The weather now, for the widgets button and board.</summary>
public sealed record WeatherNow(double Temperature, int Code, bool Day, string Place)
{
    /// <summary>"22°"</summary>
    public string Degrees => Math.Round(Temperature).ToString(CultureInfo.CurrentCulture) + "°";

    /// <summary>The sky in words, from the WMO weather code.</summary>
    public string Sky => Code switch
    {
        0 => Day ? Strings.SkyClear : Strings.SkyClearNight,
        1 or 2 => Strings.SkyPartly,
        3 => Strings.SkyCloudy,
        45 or 48 => Strings.SkyFog,
        >= 51 and <= 57 => Strings.SkyDrizzle,
        >= 61 and <= 67 or >= 80 and <= 82 => Strings.SkyRain,
        >= 71 and <= 77 or 85 or 86 => Strings.SkySnow,
        >= 95 => Strings.SkyStorm,
        _ => Strings.SkyCloudy,
    };

    /// <summary>A small picture of the sky (a character of Segoe UI Symbol, drawn in one colour).</summary>
    public string Glyph => Code switch
    {
        0 => Day ? "☀" : "☾",
        1 or 2 => "⛅",
        3 or 45 or 48 => "☁",
        >= 71 and <= 77 or 85 or 86 => "❄",
        >= 95 => "⚡",
        >= 51 => "☂",
        _ => "☁",
    };
}

/// <summary>One news headline and where it leads.</summary>
public sealed record Headline(string Title, string? Link);

/// <summary>
/// The weather and news headlines for the widgets button and board, fetched from the internet only
/// when the user turned this on in settings: the weather from Open-Meteo (free, no account; only the
/// place the user typed is sent), the headlines from the news feed (RSS) the user chose. Everything is
/// read again every quarter of an hour; a failure keeps what was there and is only logged.
/// </summary>
internal static class OnlineFeeds
{
    /// <summary>
    /// Haredi news sites offered in settings, by their home page; the user can also type any other site.
    /// The site's news feed is found from its home page (see <see cref="FindFeed"/>).
    /// </summary>
    public static readonly (string Name, string Url)[] NewsSites =
    [
        ("אמס (קול חי)", "https://www.emess.co.il/feed"),
        ("המחדש", "https://hm-news.co.il/feed/"),
    ];

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static DispatcherTimer? _timer;
    private static bool _busy;

    public static WeatherNow? Weather { get; private set; }
    public static IReadOnlyList<Headline> Headlines { get; private set; } = [];

    /// <summary>Raised on the UI thread when the weather or the headlines changed.</summary>
    public static event Action? Changed;

    /// <summary>Whether the user wants anything fetched at all.</summary>
    public static bool Enabled => UiSettings.Current.WidgetsOnline;

    /// <summary>Starts the quarter-hourly reading (and reads once now). Safe to call again after a settings change.</summary>
    public static void Start(Dispatcher ui)
    {
        if (_timer is null)
        {
            // Like a browser: some news sites turn away requests that don't look like one.
            Http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) NewDesk/1.0");
            _timer = new DispatcherTimer(UiSettings.Current.NewsInterval, DispatcherPriority.Background, (_, _) => Refresh(), ui);
            UiSettings.Changed += () => ui.BeginInvoke(() =>
            {
                // The user may have changed how often: the timer follows.
                if (_timer.Interval != UiSettings.Current.NewsInterval) _timer.Interval = UiSettings.Current.NewsInterval;
                Refresh();
            });
        }
        Refresh();
    }

    private static string _lastKey = "";

    public static void Refresh()
    {
        var settings = UiSettings.Current;
        if (!settings.WidgetsOnline)
        {
            if (Weather is not null || Headlines.Count > 0)
            {
                Weather = null;
                Headlines = [];
                _lastKey = "";
                Changed?.Invoke();
            }
            return;
        }
        // A settings change that touches something else (the clock, the bar) does not read again.
        var key = $"{settings.WeatherPlace}|{settings.NewsFeed}";
        var due = key != _lastKey || DateTime.UtcNow - _lastRead >= settings.NewsInterval * 0.9;
        if (_busy || !due) return;
        _busy = true;
        _lastKey = key;
        _lastRead = DateTime.UtcNow;
        var ui = Dispatcher.CurrentDispatcher;
        var place = settings.WeatherPlace;
        var feed = settings.NewsFeed;
        Task.Run(async () =>
        {
            var weather = string.IsNullOrWhiteSpace(place) ? null : await ReadWeather(place.Trim());
            var news = string.IsNullOrWhiteSpace(feed) ? [] : await ReadNews(feed.Trim());
            return (weather, news);
        }).ContinueWith(t =>
        {
            ui.BeginInvoke(() =>
            {
                _busy = false;
                if (!t.IsCompletedSuccessfully) return;
                var (weather, news) = t.Result;
                if (weather is not null || string.IsNullOrWhiteSpace(place)) Weather = weather;
                if (news.Count > 0 || string.IsNullOrWhiteSpace(feed)) Headlines = news;
                Changed?.Invoke();
            });
        }, TaskScheduler.Default);
    }

    private static DateTime _lastRead;

    private static async Task<WeatherNow?> ReadWeather(string place)
    {
        try
        {
            var where = await Http.GetStringAsync(
                $"https://geocoding-api.open-meteo.com/v1/search?count=1&language=he&name={Uri.EscapeDataString(place)}");
            using var found = JsonDocument.Parse(where);
            if (!found.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
            {
                Log.Write($"Widgets: no place named \"{place}\" for the weather.");
                return null;
            }
            var first = results[0];
            var lat = first.GetProperty("latitude").GetDouble().ToString(CultureInfo.InvariantCulture);
            var lon = first.GetProperty("longitude").GetDouble().ToString(CultureInfo.InvariantCulture);
            var name = first.TryGetProperty("name", out var n) ? n.GetString() ?? place : place;
            var now = await Http.GetStringAsync(
                $"https://api.open-meteo.com/v1/forecast?latitude={lat}&longitude={lon}&current=temperature_2m,weather_code,is_day");
            using var doc = JsonDocument.Parse(now);
            var current = doc.RootElement.GetProperty("current");
            return new WeatherNow(
                current.GetProperty("temperature_2m").GetDouble(),
                current.GetProperty("weather_code").GetInt32(),
                current.GetProperty("is_day").GetInt32() == 1,
                name);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Log.Write($"Widgets: could not read the weather: {ex.Message}");
            return null;
        }
    }

    /// <summary>Feeds already found for a site's address, so the home page is read only once.</summary>
    private static readonly Dictionary<string, string> Found = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The news feed for an address: the address itself when it is a feed; else the feed the home page
    /// names (&lt;link rel="alternate" type="application/rss+xml"&gt;); else the usual "/feed/" of
    /// WordPress sites, which most Hebrew news sites are.
    /// </summary>
    private static async Task<XDocument?> FindFeed(string address)
    {
        if (!address.Contains("://", StringComparison.Ordinal)) address = "https://" + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var start) || start.Scheme is not ("http" or "https")) return null;
        if (Found.TryGetValue(start.AbsoluteUri, out var known) && await TryFeed(known) is { } again) return again;

        var text = await Http.GetStringAsync(start);
        if (AsFeed(text) is { } direct) { Found[start.AbsoluteUri] = start.AbsoluteUri; return direct; }
        var candidates = new List<string>();
        foreach (System.Text.RegularExpressions.Match tag in System.Text.RegularExpressions.Regex.Matches(text, "<link[^>]+>", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            if (!tag.Value.Contains("alternate", StringComparison.OrdinalIgnoreCase)
                || !(tag.Value.Contains("rss+xml", StringComparison.OrdinalIgnoreCase) || tag.Value.Contains("atom+xml", StringComparison.OrdinalIgnoreCase))) continue;
            var href = System.Text.RegularExpressions.Regex.Match(tag.Value, "href\\s*=\\s*[\"']([^\"']+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (href.Success && Uri.TryCreate(start, System.Net.WebUtility.HtmlDecode(href.Groups[1].Value), out var link)) candidates.Add(link.AbsoluteUri);
        }
        // Comment feeds are listed too; the site's own feed first.
        candidates = candidates.OrderBy(c => c.Contains("comments", StringComparison.OrdinalIgnoreCase)).ToList();
        candidates.Add(new Uri(start, "/feed/").AbsoluteUri);
        foreach (var candidate in candidates.Distinct())
            if (await TryFeed(candidate) is { } feed)
            {
                Found[start.AbsoluteUri] = candidate;
                return feed;
            }
        Log.Write($"Widgets: no news feed found at {start}.");
        return null;
    }

    private static async Task<XDocument?> TryFeed(string url)
    {
        try { return AsFeed(await Http.GetStringAsync(url)); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return null; }
    }

    private static XDocument? AsFeed(string text)
    {
        var head = text.TrimStart();
        if (!head.StartsWith('<') || head.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase) || head.StartsWith("<html", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var doc = XDocument.Parse(text);
            return doc.Root?.Name.LocalName is "rss" or "feed" or "RDF" ? doc : null;
        }
        catch (System.Xml.XmlException) { return null; }
    }

    private static async Task<List<Headline>> ReadNews(string url)
    {
        try
        {
            if (await FindFeed(url) is not { } doc) return [];
            return doc.Descendants().Where(e => e.Name.LocalName is "item" or "entry")
                .Select(e => new Headline(
                    Clean(e.Elements().FirstOrDefault(c => c.Name.LocalName == "title")?.Value),
                    e.Elements().FirstOrDefault(c => c.Name.LocalName == "link") is { } link
                        ? (string.IsNullOrWhiteSpace(link.Value) ? link.Attribute("href")?.Value : link.Value.Trim())
                        : null))
                .Where(h => h.Title.Length > 0)
                .Take(10)
                .ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Xml.XmlException or InvalidOperationException)
        {
            Log.Write($"Widgets: could not read the news feed: {ex.Message}");
            return [];
        }
    }

    private static string Clean(string? text) =>
        System.Net.WebUtility.HtmlDecode(text ?? "").ReplaceLineEndings(" ").Trim();

    /// <summary>For the screenshot check in CI: made-up weather and headlines (nothing is fetched there).</summary>
    internal static void UseSamplesForScreenshot(bool on)
    {
        Weather = on ? new WeatherNow(22, 2, true, "ירושלים") : null;
        Headlines = on ? [new Headline(Strings.SampleHeadline1, null), new Headline(Strings.SampleHeadline2, null)] : [];
        Changed?.Invoke();
    }
}
