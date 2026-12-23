using NewDesk.Core;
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

/// <summary>One news headline: where it leads, its picture, which site, and when it was published.</summary>
public sealed record Headline(string Title, string? Link, string? Image = null, string? Source = null, DateTimeOffset? Published = null);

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
        ("המחדש", "https://hm-news.co.il/feed"),
    ];

    // Compressed answers are unpacked: some sites send them to anything that looks like a browser.
    private static readonly HttpClient Http = Net.Client(TimeSpan.FromSeconds(15), decompress: true);
    private static DispatcherTimer? _timer;
    private static bool _busy;

    public static WeatherNow? Weather { get; private set; }

    /// <summary>
    /// Where the user is, for the times of the day: a town from the list (known without the internet),
    /// else the place the weather lookup found; Jerusalem until then.
    /// </summary>
    public static NewDesk.Core.Place Location =>
        NewDesk.Core.Places.Find(UiSettings.Current.WeatherPlace) ?? _foundPlace ?? NewDesk.Core.Places.Israel[0];

    private static NewDesk.Core.Place? _foundPlace;
    public static IReadOnlyList<Headline> Headlines { get; private set; } = [];

    /// <summary>Raised on the UI thread when the weather or the headlines changed.</summary>
    public static event Action? Changed;

    /// <summary>What the widgets button shows (each can be turned off on its own).</summary>
    public static WeatherNow? ButtonWeather => UiSettings.Current.ButtonWeather ? Weather : null;
    public static IReadOnlyList<Headline> ButtonHeadlines => UiSettings.Current.ButtonNews ? Headlines : [];

    /// <summary>What the widgets board shows.</summary>
    public static WeatherNow? BoardWeather => UiSettings.Current.BoardWeather ? Weather : null;
    public static IReadOnlyList<Headline> BoardHeadlines => UiSettings.Current.BoardNews ? Headlines : [];

    /// <summary>Whether the user wants anything fetched at all.</summary>
    public static bool Enabled => UiSettings.Current.WidgetsOnline;

    /// <summary>Starts the quarter-hourly reading (and reads once now). Safe to call again after a settings change.</summary>
    public static void Start(Dispatcher ui)
    {
        if (_timer is null)
        {
            // Hebrew sites may still send windows-1255.
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            // Like a browser: some news sites turn away requests that don't look like one.
            Http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
            Http.DefaultRequestHeaders.Accept.ParseAdd("application/rss+xml, application/atom+xml, application/xml;q=0.9, text/xml;q=0.9, text/html;q=0.8, */*;q=0.5");
            Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("he-IL, he;q=0.9, en;q=0.5");
            // Always the site's newest list, not a copy a cache on the way kept from earlier.
            Http.DefaultRequestHeaders.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
            Http.DefaultRequestHeaders.Pragma.ParseAdd("no-cache");
            // Normal priority: a background one can wait behind a busy screen; the timer's own reading is always due.
            _timer = new DispatcherTimer(UiSettings.Current.NewsInterval, DispatcherPriority.Normal, (_, _) => Refresh(onTime: true), ui);
            // Back online: read now if a reading is due (one missed while offline).
            NetworkStatus.InternetBack += () => Refresh();
            UiSettings.Changed += () => ui.BeginInvoke(() =>
            {
                // The user may have changed how often: the timer follows.
                if (_timer.Interval != UiSettings.Current.NewsInterval) _timer.Interval = UiSettings.Current.NewsInterval;
                // Fewer headlines to keep: the oldest drop off now, not at the next reading.
                if (Headlines.Count > UiSettings.Current.NewsKeepCount)
                {
                    Headlines = Headlines.Take(UiSettings.Current.NewsKeepCount).ToList();
                    Changed?.Invoke();
                }
                Refresh();
            });
        }
        Refresh();
    }

    private static string _lastKey = "";

    public static void Refresh(bool onTime = false)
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
        var feeds = settings.AllNewsFeeds;
        var key = $"{settings.WeatherPlace}|{string.Join("|", feeds)}";
        var due = onTime || key != _lastKey || DateTime.UtcNow - _lastRead >= settings.NewsInterval * 0.9;
        if (!due) return;
        // No internet: every site would only wait for its timeout. Read when it is back (InternetBack).
        if (!Net.Online) return;
        if (_busy)
        {
            // A reading that never came back (it cannot take longer than the 15 s timeout) does not block the next.
            if (DateTime.UtcNow - _lastRead < TimeSpan.FromMinutes(2)) return;
            Log.Write("Widgets: the last reading did not finish; reading again.");
        }
        _busy = true;
        // Other sites than last time: their headlines start a new list instead of joining the old one.
        var otherSites = key != _lastKey;
        _lastKey = key;
        _lastRead = DateTime.UtcNow;
        var ui = Dispatcher.CurrentDispatcher;
        var place = settings.WeatherPlace;
        Task.Run(async () =>
        {
            var weather = string.IsNullOrWhiteSpace(place) ? null : await ReadWeather(place.Trim());
            // Every site at once; the newest headlines of all of them first.
            var lists = await Task.WhenAll(feeds.Select(ReadNews));
            var news = Merge(lists);
            return (weather, news);
        }).ContinueWith(t =>
        {
            ui.BeginInvoke(() =>
            {
                _busy = false;
                if (!t.IsCompletedSuccessfully) return;
                var (weather, news) = t.Result;
                if (weather is not null || string.IsNullOrWhiteSpace(place)) Weather = weather;
                if (news.Count > 0 || feeds.Count == 0)
                {
                    IReadOnlyList<Headline> before = otherSites ? [] : Headlines;
                    var kept = Keep(news, before, UiSettings.Current.NewsKeepCount);
                    var added = kept.Count(h => !before.Any(b => SameStory(b, h)));
                    Headlines = kept;
                    LastNews = DateTime.Now;
                    Log.Write($"Widgets: read {news.Count} headline(s), {added} new; keeping {kept.Count}.");
                }
                Changed?.Invoke();
            });
        }, TaskScheduler.Default);
    }

    private static DateTime _lastRead;

    /// <summary>When the headlines were last read successfully (shown in the headlines widget).</summary>
    public static DateTime? LastNews { get; private set; }

    private static bool SameStory(Headline a, Headline b) =>
        string.Equals(a.Link ?? a.Title, b.Link ?? b.Title, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The newest <paramref name="count"/> headlines of what was just read and what was kept before (a story
    /// the site already dropped stays until newer ones push it out). Newest first; without dates, the
    /// fresh reading comes first.
    /// </summary>
    private static List<Headline> Keep(IReadOnlyList<Headline> fresh, IReadOnlyList<Headline> before, int count) =>
        fresh.Concat(before).Select((h, i) => (h, i))
            .DistinctBy(t => (t.h.Link ?? t.h.Title).ToLowerInvariant())
            .OrderByDescending(t => t.h.Published ?? DateTimeOffset.MinValue).ThenBy(t => t.i)
            .Select(t => t.h).Take(Math.Max(1, count)).ToList();

    private static async Task<WeatherNow?> ReadWeather(string place)
    {
        try
        {
            // A town from the list is known: only the forecast is asked for.
            if (NewDesk.Core.Places.Find(place) is { } known)
            {
                var latKnown = known.Latitude.ToString(CultureInfo.InvariantCulture);
                var lonKnown = known.Longitude.ToString(CultureInfo.InvariantCulture);
                return await Forecast(latKnown, lonKnown, known.Name);
            }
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
            _foundPlace = new NewDesk.Core.Place(name, first.GetProperty("latitude").GetDouble(), first.GetProperty("longitude").GetDouble(),
                first.TryGetProperty("elevation", out var height) && height.ValueKind == JsonValueKind.Number ? height.GetDouble() : 0);
            return await Forecast(lat, lon, name);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Log.Write($"Widgets: could not read the weather: {ex.Message}");
            return null;
        }
    }

    private static async Task<WeatherNow?> Forecast(string lat, string lon, string name)
    {
        try
        {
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

        var text = await GetText(start.AbsoluteUri);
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
        try
        {
            var text = await GetText(url);
            var feed = AsFeed(text);
            if (feed is null) Log.Write($"Widgets: {url} is not a feed (starts with \"{Start(text)}\").");
            return feed;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Log.Write($"Widgets: could not read {url}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// The text as a feed, or null when it is a web page. Forgiving, because many WordPress feeds are not
    /// clean XML: blank lines or a stray character before "&lt;?xml" (a theme or plugin prints them),
    /// HTML entities such as &amp;nbsp; that XML does not know, or a broken item. Such a feed is first
    /// cleaned and parsed again; if it still fails, its items are picked out of the text one by one.
    /// </summary>
    internal static XDocument? AsFeed(string text)
    {
        var start = text.IndexOf('<');
        if (start < 0) return null;
        var head = text[start..];
        if (head.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase) || head.StartsWith("<html", StringComparison.OrdinalIgnoreCase)) return null;
        // Everything before the XML declaration (or the root, when there is none) is dropped.
        var decl = head.IndexOf("<?xml", StringComparison.OrdinalIgnoreCase);
        if (decl > 0) head = head[decl..];
        if (Parse(head) is { } doc) return doc;
        if (Parse(FixEntities(head)) is { } fixedDoc) return fixedDoc;
        return Salvage(head);
    }

    private static XDocument? Parse(string text)
    {
        try
        {
            var doc = XDocument.Parse(text);
            return doc.Root?.Name.LocalName is "rss" or "feed" or "RDF" ? doc : null;
        }
        catch (System.Xml.XmlException) { return null; }
    }

    /// <summary>HTML-only named entities (&amp;nbsp;, &amp;rsquo;…) become the characters they stand for.</summary>
    private static string FixEntities(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, "&([a-zA-Z][a-zA-Z0-9]*);", m =>
            m.Groups[1].Value is "amp" or "lt" or "gt" or "quot" or "apos"
                ? m.Value
                : System.Net.WebUtility.HtmlDecode(m.Value) is var c && c != m.Value ? System.Security.SecurityElement.Escape(c) : "");

    /// <summary>Last resort for a feed XML refuses: each &lt;item&gt; or &lt;entry&gt; with its title and link.</summary>
    private static XDocument? Salvage(string text)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(text, "<(rss|feed|rdf:RDF)[\\s>]", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return null;
        var opts = System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline;
        var channel = new XElement("channel");
        foreach (System.Text.RegularExpressions.Match item in System.Text.RegularExpressions.Regex.Matches(text, "<(item|entry)[\\s>](.*?)</\\1>", opts))
        {
            var body = item.Groups[2].Value;
            var title = Inner(System.Text.RegularExpressions.Regex.Match(body, "<title[^>]*>(.*?)</title>", opts));
            if (title.Length == 0) continue;
            var link = Inner(System.Text.RegularExpressions.Regex.Match(body, "<link[^>]*>(.*?)</link>", opts));
            if (link.Length == 0 && System.Text.RegularExpressions.Regex.Match(body, "<link[^>]*href\\s*=\\s*[\"']([^\"']+)", opts) is { Success: true } href)
                link = System.Net.WebUtility.HtmlDecode(href.Groups[1].Value);
            channel.Add(new XElement("item", new XElement("title", title), new XElement("link", link)));
        }
        return channel.HasElements ? new XDocument(new XElement("rss", channel)) : null;
    }

    private static string Inner(System.Text.RegularExpressions.Match m)
    {
        if (!m.Success) return "";
        var v = m.Groups[1].Value.Trim();
        if (v.StartsWith("<![CDATA[", StringComparison.Ordinal) && v.EndsWith("]]>", StringComparison.Ordinal)) v = v[9..^3];
        return System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(v, "<[^>]+>", "")).Trim();
    }

    /// <summary>
    /// A page's text. Decoded here rather than by HttpClient, which gives up on a charset it does not know
    /// or one written in quotes: the server's charset, else the one the XML declaration names, else UTF-8.
    /// </summary>
    private static async Task<string> GetText(string url)
    {
        using var answer = await Http.GetAsync(url);
        answer.EnsureSuccessStatusCode();
        var bytes = await answer.Content.ReadAsByteArrayAsync();
        var name = answer.Content.Headers.ContentType?.CharSet?.Trim('"', '\'', ' ');
        if (string.IsNullOrEmpty(name))
        {
            var head = System.Text.Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 200));
            var m = System.Text.RegularExpressions.Regex.Match(head, "encoding\\s*=\\s*[\"']([^\"']+)");
            if (m.Success) name = m.Groups[1].Value;
        }
        System.Text.Encoding encoding;
        try { encoding = string.IsNullOrEmpty(name) ? System.Text.Encoding.UTF8 : System.Text.Encoding.GetEncoding(name); }
        catch (ArgumentException) { encoding = System.Text.Encoding.UTF8; }
        var text = encoding.GetString(bytes);
        return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
    }

    private static string Start(string text) =>
        new string(text.TrimStart().Take(60).Select(c => char.IsControl(c) ? ' ' : c).ToArray());

    private static async Task<List<Headline>> ReadNews(string url)
    {
        try
        {
            if (await FindFeed(url) is not { } doc) return await ReadPage(url);
            var site = Clean(doc.Root?.Descendants().FirstOrDefault(e => e.Name.LocalName == "title")?.Value);
            return doc.Descendants().Where(e => e.Name.LocalName is "item" or "entry")
                .Select(e => new Headline(
                    Clean(e.Elements().FirstOrDefault(c => c.Name.LocalName == "title")?.Value),
                    e.Elements().FirstOrDefault(c => c.Name.LocalName == "link") is { } link
                        ? (string.IsNullOrWhiteSpace(link.Value) ? link.Attribute("href")?.Value : link.Value.Trim())
                        : null,
                    PictureOf(e),
                    site.Length > 0 ? site : null,
                    DateOf(e)))
                .Where(h => h.Title.Length > 0)
                .Take(50)
                .ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Xml.XmlException or InvalidOperationException)
        {
            Log.Write($"Widgets: could not read the news feed: {ex.Message}");
            return [];
        }
    }

    /// <summary>
    /// A site with no feed: the headlines are read off its home page (links that read like headlines and
    /// lead to its articles). Pages that build themselves with script after loading show none this way.
    /// </summary>
    private static async Task<List<Headline>> ReadPage(string url)
    {
        if (!url.Contains("://", StringComparison.Ordinal)) url = "https://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var page)) return [];
        var html = await GetText(page.AbsoluteUri);
        var site = PageHeadlines.SiteName(html) ?? page.Host;
        var found = PageHeadlines.Extract(html, page, 50);
        Log.Write($"Widgets: {page.Host} has no feed; {found.Count} headlines read off its page.");
        return found.Select(h => new Headline(h.Title, h.Link, h.Image, site)).ToList();
    }

    /// <summary>Several sites' headlines in one list: newest first, sites taking turns when the dates are missing.</summary>
    private static List<Headline> Merge(IReadOnlyList<List<Headline>> lists)
    {
        if (lists.Count == 1) return lists[0];
        var turns = lists.SelectMany(l => l.Select((h, i) => (h, i))).ToList();
        return turns.OrderByDescending(t => t.h.Published ?? DateTimeOffset.MinValue).ThenBy(t => t.i)
            .Select(t => t.h).DistinctBy(h => h.Link ?? h.Title).ToList();
    }

    /// <summary>
    /// The article's picture: from the feed's picture fields (media:content, media:thumbnail, an image
    /// enclosure), else the first picture in the article's text.
    /// </summary>
    private static string? PictureOf(XElement item)
    {
        foreach (var e in item.Elements())
        {
            var name = e.Name.LocalName;
            var url = e.Attribute("url")?.Value;
            if (url is null) continue;
            if (name is "thumbnail") return Usable(url);
            if (name is "content" && (e.Attribute("medium")?.Value == "image" || (e.Attribute("type")?.Value ?? "").StartsWith("image", StringComparison.OrdinalIgnoreCase) || e.Attribute("type") is null))
                return Usable(url);
            if (name is "enclosure" && (e.Attribute("type")?.Value ?? "").StartsWith("image", StringComparison.OrdinalIgnoreCase)) return Usable(url);
        }
        foreach (var e in item.Descendants())
        {
            // media:group > media:content
            if (e.Name.LocalName is "content" or "thumbnail" && e.Attribute("url")?.Value is { } inner && e.Name.NamespaceName.Contains("media", StringComparison.OrdinalIgnoreCase))
                return Usable(inner);
        }
        foreach (var e in item.Elements().Where(c => c.Name.LocalName is "encoded" or "description" or "content" or "summary"))
        {
            var match = System.Text.RegularExpressions.Regex.Match(e.Value, "<img[^>]+src\\s*=\\s*[\"']([^\"']+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (match.Success) return Usable(System.Net.WebUtility.HtmlDecode(match.Groups[1].Value));
        }
        return null;
    }

    private static string? Usable(string url) =>
        Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : null;

    private static DateTimeOffset? DateOf(XElement item)
    {
        var text = item.Elements().FirstOrDefault(c => c.Name.LocalName is "pubDate" or "published" or "updated" or "date")?.Value;
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date)) return date;
        // RFC 822 with a zone name ("GMT", "IST") that .NET does not read: without the zone.
        var cut = System.Text.RegularExpressions.Regex.Replace(text.Trim(), "\\s+[A-Z]{2,4}$", "");
        return DateTimeOffset.TryParse(cut, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out date) ? date : null;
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
