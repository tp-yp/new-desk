using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// The browser NewDesk's widgets share (Edge's WebView2, part of Windows 11). One profile, kept in
/// %LOCALAPPDATA%\NewDesk\Web, so a site signed in to once (Gmail, Keep) stays signed in, in every
/// website widget and for the mail widget.
/// </summary>
internal static class WebHost
{
    public static readonly string Profile =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "Web");

    /// <summary>The address a phone's browser gives, for sites' phone layout in a small card.</summary>
    public const string PhoneAgent =
        "Mozilla/5.0 (Linux; Android 15; Pixel 9) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/142.0.0.0 Mobile Safari/537.36";

    private static Task<CoreWebView2Environment>? _environment;

    /// <summary>The shared browser environment (null when WebView2 is missing from this computer).</summary>
    public static async Task<CoreWebView2Environment?> Environment2()
    {
        try
        {
            _environment ??= CoreWebView2Environment.CreateAsync(null, Profile);
            return await _environment;
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or System.Runtime.InteropServices.COMException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"Web: no browser for widgets: {ex.Message}");
            _environment = null;
            return null;
        }
    }

    /// <summary>Opens an address in the user's own browser.</summary>
    public static void OpenOutside(string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        Popups.AllowAnyForeground();
        Shell.Open(uri.AbsoluteUri);
    }

    /// <summary>Makes a typed address whole ("gmail.com" becomes "https://gmail.com/"); null when it is no web address.</summary>
    public static string? Normalize(string? typed)
    {
        var text = (typed ?? "").Trim();
        if (text.Length == 0) return null;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Contains('.') ? uri.AbsoluteUri : null;
    }

    private static HwndSource? _helperWindow;
    private static CoreWebView2Controller? _helper;

    /// <summary>
    /// A browser kept out of sight, for reading the shared profile's cookies (the mail widget reads Gmail's
    /// feed with them, as the signed-in browser would).
    /// </summary>
    private static async Task<CoreWebView2?> Helper()
    {
        if (_helper is not null) return _helper.CoreWebView2;
        if (await Environment2() is not { } env) return null;
        _helperWindow ??= new HwndSource(new HwndSourceParameters("NewDesk web helper") { Width = 1, Height = 1, WindowStyle = 0 });
        try
        {
            _helper = await env.CreateCoreWebView2ControllerAsync(_helperWindow.Handle);
            _helper.IsVisible = false;
            return _helper.CoreWebView2;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            Log.Write($"Web: could not start the hidden browser: {ex.Message}");
            return null;
        }
    }

    /// <summary>The profile's cookies for an address, as a request's Cookie header ("" when none).</summary>
    public static async Task<string> CookiesFor(string url)
    {
        if (await Helper() is not { } web) return "";
        var cookies = await web.CookieManager.GetCookiesAsync(url);
        return string.Join("; ", cookies.Select(c => c.Name + "=" + c.Value));
    }

    /// <summary>Signs out of every site in the widgets' browser (its cookies are deleted).</summary>
    public static async Task SignOutAll()
    {
        if (await Helper() is { } web) web.CookieManager.DeleteAllCookies();
    }

    /// <summary>A window for signing in to a site in the widgets' browser; it closes by itself once <paramref name="done"/> says so.</summary>
    public static void SignIn(string title, string url, Func<Uri, bool> done, Action closed)
    {
        var window = new Window
        {
            Title = title, Width = 520, Height = 720, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        var view = new WebView2 { FlowDirection = FlowDirection.LeftToRight };
        window.Content = view;
        window.Loaded += async (_, _) =>
        {
            if (await Environment2() is not { } env)
            {
                window.Content = new TextBlock { Text = Strings.WebNoRuntime, Margin = new Thickness(20), TextWrapping = TextWrapping.Wrap };
                return;
            }
            await view.EnsureCoreWebView2Async(env);
            view.CoreWebView2.SourceChanged += (_, _) =>
            {
                if (Uri.TryCreate(view.CoreWebView2.Source, UriKind.Absolute, out var now) && done(now)) window.Close();
            };
            view.CoreWebView2.Navigate(url);
        };
        window.Closed += (_, _) => { view.Dispose(); closed(); };
        window.Show();
        window.Activate();
    }
}

internal static partial class WidgetViews
{
    // ---- A website, live in the card ----

    private static FrameworkElement WebSiteView(PlacedWidget widget, bool small, Action changed)
    {
        var panel = new DockPanel { LastChildFill = true };
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(top, Dock.Top);
        var title = Text(widget.Url is { } u && Uri.TryCreate(u, UriKind.Absolute, out var uri) ? uri.Host : Strings.WidgetWeb, 12, subtle: true);
        title.VerticalAlignment = VerticalAlignment.Center;
        // A plain browser window inside the card. (The drawn-into-WPF kind, WebView2CompositionControl,
        // captures a hidden window instead; on the desktop it left a dead, white window over a large part
        // of the screen and Windows asked for permission to capture.)
        var view = new WebView2 { FlowDirection = FlowDirection.LeftToRight, DefaultBackgroundColor = System.Drawing.Color.White };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);

        // Locked to its site there is nowhere to go back from.
        if (!widget.LockToSite) buttons.Children.Add(FlatButton(Glyph("\uE72B", 12), () => { if (view.CanGoBack) view.GoBack(); }, Strings.WebBack));
        buttons.Children.Add(FlatButton(Glyph("", 12), () => view.CoreWebView2?.Reload(), Strings.WebReload));
        buttons.Children.Add(FlatButton(Glyph("", 12), () => WebHost.OpenOutside(view.CoreWebView2?.Source ?? widget.Url), Strings.WebOpenOutside));
        top.Children.Add(buttons);
        var icon = Glyph(GlyphOf(WidgetKind.Web), 13);
        icon.Margin = new Thickness(0, 0, 6, 0);
        icon.Foreground = Look.Accent;
        DockPanel.SetDock(icon, Dock.Left);
        top.Children.Add(icon);
        top.Children.Add(title);
        panel.Children.Add(top);

        if (widget.Url is null)
        {
            // No site chosen yet: a button that asks for one.
            var choose = FlatButton(Text(Strings.WebChoose, 13), () =>
            {
                if (!ChooseSite(widget)) return;
                changed();
                // The card shows the site at once.
                if (panel.Parent is WidgetFit fit) fit.Child = Create(widget, changed);
            });
            choose.Margin = new Thickness(0, 20, 0, 20);
            panel.Children.Add(choose);
            return panel;
        }

        var host = new Border { CornerRadius = new CornerRadius(Look.IsMaterial ? 14 : 6), ClipToBounds = true, Height = small ? 260 : 380, Child = view };
        WidgetFit.SetGrow(host, true);
        panel.Children.Add(host);
        // In the board's scrolling list the browser window is cut to what is in view.
        HwndClip.Follow(view);
        var starting = false;
        var gone = false;
        view.Loaded += async (_, _) =>
        {
            if (view.CoreWebView2 is not null || starting || gone) return;
            starting = true;
            if (await WebHost.Environment2() is not { } env)
            {
                host.Child = new TextBlock { Text = Strings.WebNoRuntime, TextWrapping = TextWrapping.Wrap, Foreground = Look.Text, Margin = new Thickness(6) };
                return;
            }
            try
            {
                await view.EnsureCoreWebView2Async(env);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
            {
                // The card was taken away (or drawn again) while the browser was starting: nothing to do.
                if (!gone) Log.Write($"Web: the website widget could not start: {ex.Message}");
                return;
            }
            finally { starting = false; }
            if (gone) return;
            if (gone || view.CoreWebView2 is not { } web) return;
            if (widget.Mobile) web.Settings.UserAgent = WebHost.PhoneAgent;
            web.Settings.AreDefaultContextMenusEnabled = true;
            // A link that opens a window of its own goes to the user's browser, not a bare window.
            web.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                WebHost.OpenOutside(e.Uri);
            };
            web.SourceChanged += (_, _) =>
            {
                if (Uri.TryCreate(web.Source, UriKind.Absolute, out var now)) title.Text = now.Host;
            };
            // Locked to its site: the first page (and the site's own redirects) load; a link the user
            // clicks goes to their own browser, and the card stays on its page.
            var loaded = false;
            web.NavigationStarting += (_, e) =>
            {
                if (!widget.LockToSite || !loaded || e.IsRedirected || !e.IsUserInitiated) return;
                if (SamePage(e.Uri, web.Source)) return;
                e.Cancel = true;
                WebHost.OpenOutside(e.Uri);
            };
            // The zoom stays as the user left it, from the menu or with Ctrl and the wheel, for good
            // (sites that load again, or move to another address, don't reset it).
            var zoom = Math.Clamp(widget.Zoom, 0.25, 3);
            var applying = false;
            view.ZoomFactorChanged += (_, _) =>
            {
                if (applying || gone || Math.Abs(view.ZoomFactor - widget.Zoom) < 0.005) return;
                widget.Zoom = Math.Round(view.ZoomFactor, 2);
                changed();
            };
            web.NavigationCompleted += (_, _) =>
            {
                loaded = true;
                if (Math.Abs(view.ZoomFactor - widget.Zoom) < 0.005) return;
                applying = true;
                view.ZoomFactor = Math.Clamp(widget.Zoom, 0.25, 3);
                applying = false;
            };
            applying = true;
            view.ZoomFactor = zoom;
            applying = false;
            web.Navigate(widget.Url);
        };
        // Taken off the desktop for good (not only moved to another place in it): the browser closes. Checked
        // a moment later, as a card that is drawn again is unloaded and loaded in one go.
        view.Unloaded += (_, _) => view.Dispatcher.BeginInvoke(() =>
        {
            if (view.IsLoaded || gone) return;
            gone = true;
            if (!starting) view.Dispose();
        }, DispatcherPriority.ApplicationIdle);
        return panel;
    }

    /// <summary>Whether two addresses are the same page (a jump within the page does not count).</summary>
    private static bool SamePage(string a, string b) =>
        Uri.TryCreate(a, UriKind.Absolute, out var x) && Uri.TryCreate(b, UriKind.Absolute, out var y)
        && string.Equals(x.GetLeftPart(UriPartial.Query), y.GetLeftPart(UriPartial.Query), StringComparison.OrdinalIgnoreCase);

    /// <summary>Asks for the site a website widget shows. True when the user gave one.</summary>
    public static bool ChooseSite(PlacedWidget widget)
    {
        while (InputDialog.Ask(Strings.WebChooseTitle, Strings.WebChoosePrompt, widget.Url ?? "https://") is { } typed)
        {
            if (WebHost.Normalize(typed) is { } url)
            {
                widget.Url = url;
                return true;
            }
        }
        return false;
    }

    /// <summary>The zooms offered on a website widget's menu.</summary>
    public static readonly (double Zoom, string Text)[] WebZooms =
        [(0.5, "50%"), (0.67, "67%"), (0.8, "80%"), (0.9, "90%"), (1, "100%"), (1.25, "125%"), (1.5, "150%")];

    // ---- Gmail: the newest unread mail ----

    private static FrameworkElement MailView(bool small)
    {
        var panel = new DockPanel { LastChildFill = true };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(head, Dock.Top);
        var open = FlatButton(Glyph("", 12), () => WebHost.OpenOutside("https://mail.google.com/"), Strings.MailOpen);
        DockPanel.SetDock(open, Dock.Right);
        head.Children.Add(open);
        var heading = RefreshHeading(WidgetKind.Mail, () => _ = MailService.Refresh());
        head.Children.Add(heading);
        panel.Children.Add(head);
        var status = Text("", 11, subtle: true);
        status.Margin = new Thickness(0, -4, 0, 6);
        DockPanel.SetDock(status, Dock.Top);
        panel.Children.Add(status);
        var list = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = list, Height = small ? 220 : 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Wheel.ScrollGently(scroll);
        WidgetFit.SetGrow(scroll, true);
        panel.Children.Add(scroll);
        Follow(panel, h => MailService.Changed += h, h => MailService.Changed -= h, () =>
        {
            list.Children.Clear();
            switch (MailService.State)
            {
                case MailState.SignedOut:
                    status.Text = "";
                    var signIn = FlatButton(Text(Strings.MailSignIn, 13), MailService.SignIn);
                    signIn.Margin = new Thickness(0, 12, 0, 4);
                    list.Children.Add(signIn);
                    var why = Text(Strings.MailSignInHint, 11, subtle: true);
                    why.TextWrapping = TextWrapping.Wrap;
                    list.Children.Add(why);
                    return;
                case MailState.Unknown:
                    status.Text = Strings.MailReading;
                    return;
                case MailState.NoBrowser:
                    status.Text = Strings.WebNoRuntime;
                    status.TextWrapping = TextWrapping.Wrap;
                    return;
            }
            status.Text = string.Format(CultureInfo.CurrentCulture, Strings.MailUnread, MailService.Unread);
            if (MailService.Items.Count == 0)
            {
                list.Children.Add(Text(Strings.MailNone, 12, subtle: true));
                return;
            }
            foreach (var mail in MailService.Items)
            {
                var row = new StackPanel();
                var line = new DockPanel();
                var when = Text(mail.When is { } w ? (w.LocalDateTime.Date == DateTime.Today ? w.LocalDateTime.ToString("t", CultureInfo.CurrentCulture) : w.LocalDateTime.ToString("d MMM", CultureInfo.CurrentCulture)) : "", 10, subtle: true);
                DockPanel.SetDock(when, Dock.Right);
                line.Children.Add(when);
                line.Children.Add(Text(mail.From, 11, subtle: true));
                row.Children.Add(line);
                row.Children.Add(Text(mail.Subject.Length > 0 ? mail.Subject : Strings.MailNoSubject, 13, weight: FontWeights.SemiBold));
                if (!small && mail.Summary.Length > 0) row.Children.Add(Text(mail.Summary, 11, subtle: true));
                var link = mail.Link;
                var button = FlatButton(row, () => WebHost.OpenOutside(link ?? "https://mail.google.com/"), mail.Summary);
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.Padding = new Thickness(4);
                list.Children.Add(button);
            }
        });
        panel.Loaded += (_, _) => MailService.Start();
        return panel;
    }
}

internal enum MailState { Unknown, SignedOut, SignedIn, NoBrowser }

/// <summary>
/// Reads Gmail's feed of unread mail every two minutes, with the widgets' browser's sign-in (no password is
/// kept by NewDesk, and no Google app registration is needed). Gmail lists the newest 20 unread messages.
/// </summary>
internal static class MailService
{
    private const string Feed = "https://mail.google.com/mail/feed/atom";

    private static readonly HttpClient Http = Net.Client(TimeSpan.FromSeconds(20), cookies: false, redirects: false);

    private static DispatcherTimer? _timer;
    private static bool _reading;

    public static MailState State { get; private set; }
    public static int Unread { get; private set; }
    public static IReadOnlyList<MailItem> Items { get; private set; } = [];

    public static event Action? Changed;

    public static void Start()
    {
        if (_timer is not null) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        _timer.Tick += (_, _) => _ = Refresh();
        _timer.Start();
        _ = Refresh();
    }

    public static async Task Refresh()
    {
        if (_reading) return;
        // No internet: keep what is shown; the next two-minute look tries again.
        if (!Net.Online) return;
        _reading = true;
        try
        {
            var cookies = await WebHost.CookiesFor(Feed);
            if (await WebHost.Environment2() is null) { Set(MailState.NoBrowser, 0, []); return; }
            if (cookies.Length == 0) { Set(MailState.SignedOut, 0, []); return; }
            // On a worker thread: see Net.
            var (status, text) = await Net.Off(async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, Feed);
                request.Headers.TryAddWithoutValidation("Cookie", cookies);
                using var answer = await Http.SendAsync(request);
                return ((int)answer.StatusCode, answer.IsSuccessStatusCode ? await answer.Content.ReadAsStringAsync() : "");
            });
            if (MailFeed.Parse(text) is { } feed) Set(MailState.SignedIn, feed.Unread, feed.Items);
            else
            {
                Log.Write($"Mail: Gmail's feed answered {status}; not signed in.");
                Set(MailState.SignedOut, 0, []);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Log.Write($"Mail: could not read Gmail: {ex.Message}");
        }
        finally { _reading = false; }
    }

    private static void Set(MailState state, int unread, IReadOnlyList<MailItem> items)
    {
        State = state;
        Unread = unread;
        Items = items;
        Changed?.Invoke();
    }

    /// <summary>Signing in to Google in the widgets' browser; the window closes once Gmail opens.</summary>
    public static void SignIn() =>
        WebHost.SignIn(Strings.MailSignInTitle, "https://accounts.google.com/ServiceLogin?service=mail&continue=https://mail.google.com/mail/",
            now => now.Host.Equals("mail.google.com", StringComparison.OrdinalIgnoreCase),
            () => _ = Refresh());
}
