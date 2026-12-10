using NewDesk.Core;
using Xunit;

namespace NewDesk.Core.Tests;

public class PageHeadlinesTests
{
    private const string Page = """
        <html><head><title>חדשות הבוקר | האתר</title><script>var a = "<a href='/x/1'>not this one at all please</a>";</script></head>
        <body>
          <nav><a href="/category/news">חדשות</a><a href="/about">אודות האתר שלנו כאן</a></nav>
          <h2 class="title"><a href="/news/12345">ראש הממשלה נפגש היום עם נציגי הציבור</a></h2>
          <div><a href="https://www.example.co.il/news/12346"><img src="/img/a.jpg"> גשם כבד צפוי בסוף השבוע בכל הארץ</a></div>
          <a href="https://other.com/news/1">כותרת מאתר אחר שלא אמורה להופיע</a>
          <a href="/news/12345">ראש הממשלה נפגש היום עם נציגי הציבור</a>
          <a href="mailto:a@b.c">כתבו לנו מכתב ארוך מאוד כאן</a>
        </body></html>
        """;

    [Fact]
    public void Finds_article_links_on_the_same_site()
    {
        var found = PageHeadlines.Extract(Page, new Uri("https://example.co.il/"));
        Assert.Equal(2, found.Count);
        Assert.Equal("ראש הממשלה נפגש היום עם נציגי הציבור", found[0].Title);
        Assert.Equal("https://example.co.il/news/12345", found[0].Link);
        Assert.Equal("גשם כבד צפוי בסוף השבוע בכל הארץ", found[1].Title);
        Assert.Equal("https://example.co.il/img/a.jpg", found[1].Image);
    }

    [Fact]
    public void The_site_name_comes_from_the_title()
    {
        Assert.Equal("חדשות הבוקר", PageHeadlines.SiteName(Page));
    }

    [Fact]
    public void Reads_the_gmail_feed()
    {
        const string feed = """
            <?xml version="1.0" encoding="UTF-8"?>
            <feed version="0.3" xmlns="http://purl.org/atom/ns#">
              <title>Gmail - Inbox</title><fullcount>7</fullcount>
              <entry><title>שלום</title><summary>מה שלומך</summary><link rel="alternate" href="https://mail.google.com/mail?x=1" type="text/html" />
                <issued>2026-12-09T10:00:00Z</issued><author><name>דוד</name><email>d@example.com</email></author></entry>
            </feed>
            """;
        var parsed = MailFeed.Parse(feed);
        Assert.NotNull(parsed);
        Assert.Equal(7, parsed!.Value.Unread);
        var item = Assert.Single(parsed.Value.Items);
        Assert.Equal("דוד", item.From);
        Assert.Equal("שלום", item.Subject);
        Assert.Null(MailFeed.Parse("<html><body>sign in</body></html>"));
    }
}
