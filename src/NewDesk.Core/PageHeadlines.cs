using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace NewDesk.Core;

/// <summary>A headline found on a page: its words, the article's address, and a picture when the link holds one.</summary>
public sealed record PageHeadline(string Title, string Link, string? Image);

/// <summary>
/// Finds the headlines on a news site's home page when the site has no RSS feed: links whose text reads
/// like a headline (a few words, not a menu item) and that lead to an article on the same site. Links in
/// headings, or to addresses with a number (an article's id), come first.
/// </summary>
public static partial class PageHeadlines
{
    [GeneratedRegex(@"<a\b([^>]*)>(.*?)</a\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Anchor();

    [GeneratedRegex(@"href\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex Href();

    [GeneratedRegex(@"<img\b[^>]*?(?:data-src|src)\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex Img();

    [GeneratedRegex(@"<(script|style|noscript|svg)\b.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Noise();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleTag();

    [GeneratedRegex(@"<h[1-6]\b", RegexOptions.IgnoreCase)]
    private static partial Regex HeadingOpen();

    [GeneratedRegex(@"</h[1-6]\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex HeadingClose();

    private static readonly string[] MenuWords =
    [
        "/tag/", "/tags/", "/category/", "/categories/", "/author/", "/page/", "/search", "login", "signin", "register",
        "contact", "about", "privacy", "terms", "/feed", "mailto:", "javascript:", "whatsapp:", "tel:",
    ];

    /// <summary>The site's name, from its page title (the part before " | " or " - " when there is one).</summary>
    public static string? SiteName(string html)
    {
        var m = TitleTag().Match(html);
        if (!m.Success) return null;
        var title = Clean(m.Groups[1].Value);
        var cut = title.IndexOfAny(['|', '–', '—']);
        if (cut > 0) title = title[..cut].Trim();
        return title.Length == 0 ? null : title;
    }

    /// <summary>The headlines on <paramref name="html"/>, read from <paramref name="page"/> (for relative links), best first, at most <paramref name="most"/>.</summary>
    public static List<PageHeadline> Extract(string html, Uri page, int most = 40)
    {
        html = Noise().Replace(html, " ");
        var found = new List<(PageHeadline Headline, int Score, int Order)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var host = Bare(page.Host);
        foreach (Match a in Anchor().Matches(html))
        {
            var href = Href().Match(a.Groups[1].Value);
            if (!href.Success) continue;
            var target = WebUtility.HtmlDecode(href.Groups[1].Value.Trim());
            if (target.StartsWith('#') || !Uri.TryCreate(page, target, out var link) || link.Scheme is not ("http" or "https")) continue;
            if (!string.Equals(Bare(link.Host), host, StringComparison.OrdinalIgnoreCase)) continue;
            var path = link.AbsolutePath.TrimEnd('/');
            if (path.Length <= 1) continue;
            var lower = link.AbsoluteUri.ToLowerInvariant();
            if (MenuWords.Any(lower.Contains)) continue;

            var inner = a.Groups[2].Value;
            var text = Clean(inner);
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            if (text.Length is < 15 or > 220 || words < 3) continue;
            var key = link.GetLeftPart(UriPartial.Path).TrimEnd('/');
            if (!seen.Add(key)) continue;

            var score = 0;
            if (path.Any(char.IsDigit)) score += 2;
            if (path.Count(c => c == '/') >= 2 || path.Length > 25) score += 1;
            if (InHeading(html, a.Index) || HeadingOpen().IsMatch(inner)) score += 3;
            if (Regex.IsMatch(a.Groups[1].Value, "title|headline|article|story|news", RegexOptions.IgnoreCase)) score += 1;
            var image = Img().Match(inner) is { Success: true } img && Uri.TryCreate(page, WebUtility.HtmlDecode(img.Groups[1].Value), out var pic)
                && pic.Scheme is "http" or "https" ? pic.AbsoluteUri : null;
            found.Add((new PageHeadline(text, link.AbsoluteUri, image), score, found.Count));
        }
        // Good candidates when there are enough of them; else whatever reads like a headline.
        var good = found.Where(f => f.Score >= 2).ToList();
        var chosen = good.Count >= 5 ? good : found;
        return chosen.OrderBy(f => f.Order).Take(most).Select(f => f.Headline).ToList();
    }

    /// <summary>Whether a link at <paramref name="at"/> sits inside a heading (an h1…h6 opened and not yet closed before it).</summary>
    private static bool InHeading(string html, int at)
    {
        var from = Math.Max(0, at - 400);
        var before = html[from..at];
        var open = HeadingOpen().Matches(before);
        if (open.Count == 0) return false;
        var last = open[^1].Index;
        return !HeadingClose().IsMatch(before[last..]);
    }

    private static string Bare(string host) => host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;

    private static string Clean(string html) =>
        Space().Replace(WebUtility.HtmlDecode(Tag().Replace(html, " ")), " ").Trim();
}

/// <summary>A message in the mail widget: who sent it, its subject, the start of its text, when, and its address in Gmail.</summary>
public sealed record MailItem(string From, string Subject, string Summary, DateTimeOffset? When, string? Link);

/// <summary>Reads Gmail's inbox feed (the Atom feed of unread mail at mail.google.com/mail/feed/atom).</summary>
public static class MailFeed
{
    /// <summary>The unread count the feed gives, and its messages; null when the text is not that feed (not signed in).</summary>
    public static (int Unread, List<MailItem> Items)? Parse(string text)
    {
        XDocument doc;
        try { doc = XDocument.Parse(text.TrimStart('﻿', ' ', '\r', '\n', '\t')); }
        catch (System.Xml.XmlException) { return null; }
        if (doc.Root is not { } root || root.Name.LocalName != "feed") return null;
        XElement? Child(XElement e, string name) => e.Elements().FirstOrDefault(c => c.Name.LocalName == name);
        _ = int.TryParse(Child(root, "fullcount")?.Value, out var unread);
        var items = root.Elements().Where(e => e.Name.LocalName == "entry").Select(e =>
        {
            var author = Child(e, "author");
            var from = (author is null ? null : Child(author, "name")?.Value) ?? (author is null ? null : Child(author, "email")?.Value) ?? "";
            DateTimeOffset? when = DateTimeOffset.TryParse(Child(e, "issued")?.Value ?? Child(e, "modified")?.Value, out var w) ? w : null;
            return new MailItem(from.Trim(), (Child(e, "title")?.Value ?? "").Trim(), (Child(e, "summary")?.Value ?? "").Trim(), when,
                Child(e, "link")?.Attribute("href")?.Value);
        }).ToList();
        return (Math.Max(unread, items.Count), items);
    }
}
