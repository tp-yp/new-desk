using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

internal static partial class WidgetViews
{
    // ---- A refresh button beside a widget's heading ----

    /// <summary>Reads the weather and the headlines again now.</summary>
    public static void RefreshOnline() => OnlineFeeds.Refresh(onTime: true);

    /// <summary>
    /// The heading with a small refresh button at its far end. The button rests for a few seconds after a
    /// press (faded), so a reading is not started again and again.
    /// </summary>
    public static FrameworkElement WithRefresh(UIElement heading, Action refresh, string tip)
    {
        var row = new DockPanel { LastChildFill = true };
        var glyph = Glyph("", 12);
        glyph.Foreground = Look.SubtleText;
        Button? button = null;
        button = FlatButton(glyph, () =>
        {
            refresh();
            button!.IsEnabled = false;
            button.Opacity = 0.4;
            var rest = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            rest.Tick += (_, _) =>
            {
                rest.Stop();
                button.IsEnabled = true;
                button.Opacity = 1;
            };
            rest.Start();
        }, tip);
        button.Padding = new Thickness(6, 2, 6, 2);
        button.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        row.Children.Add(heading);
        return row;
    }

    private static FrameworkElement RefreshHeading(WidgetKind kind, Action refresh) => WithRefresh(Heading(kind), refresh, Strings.WidgetRefresh);

    // ---- Exchange rates ----

    private static string CurrencyName(string code) => code switch
    {
        "USD" => Strings.CurrencyUsd,
        "EUR" => Strings.CurrencyEur,
        "GBP" => Strings.CurrencyGbp,
        "CHF" => Strings.CurrencyChf,
        "JPY" => Strings.CurrencyJpy,
        "CAD" => Strings.CurrencyCad,
        "AUD" => Strings.CurrencyAud,
        _ => code,
    };

    private static string Symbol(string code) => code switch
    {
        "USD" => "$",
        "EUR" => "€",
        "GBP" => "£",
        "JPY" => "¥",
        "CHF" => "Fr",
        "CAD" => "C$",
        "AUD" => "A$",
        _ => code,
    };

    private static string Shekels(double value) =>
        value.ToString(value < 0.1 ? "0.0000" : "0.000", CultureInfo.CurrentCulture) + " ₪";

    /// <summary>A change since the day before: an arrow and the percent, green up and red down.</summary>
    private static TextBlock Change(double? percent, double size)
    {
        var text = Text("", size, subtle: true);
        text.FlowDirection = FlowDirection.LeftToRight;
        if (percent is not { } p) return text;
        text.Text = (p > 0 ? "▲ " : p < 0 ? "▼ " : "") + Math.Abs(p).ToString("0.00", CultureInfo.CurrentCulture) + "%";
        if (p != 0) text.Foreground = p > 0 ? new SolidColorBrush(Color.FromRgb(0x2E, 0xA0, 0x43)) : new SolidColorBrush(Color.FromRgb(0xD9, 0x3F, 0x3F));
        return text;
    }

    /// <summary>
    /// The shekel's exchange rates. Narrow: the dollar alone, large. Wider (a medium or large card, or a card
    /// dragged wider): the common currencies in a list.
    /// </summary>
    private static FrameworkElement CurrencyView(WidgetSize size)
    {
        var panel = new StackPanel();
        panel.Children.Add(RefreshHeading(WidgetKind.Currency, () => _ = CurrencyService.Refresh()));
        var dollar = new StackPanel();
        var list = new StackPanel();
        var status = Text("", 10, subtle: true);
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(dollar);
        panel.Children.Add(list);
        panel.Children.Add(status);
        var wide = size != WidgetSize.Small;
        void Show()
        {
            dollar.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
            list.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        }
        // The card's width decides (the board's columns, a card dragged wider or narrower).
        panel.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            var now = e.NewSize.Width >= 200;
            if (now == wide) return;
            wide = now;
            Show();
        };
        Follow(panel, h => CurrencyService.Changed += h, h => CurrencyService.Changed -= h, () =>
        {
            dollar.Children.Clear();
            list.Children.Clear();
            var rates = CurrencyService.Rates;
            status.Text = CurrencyService.LastRead is { } at
                ? string.Format(CultureInfo.CurrentCulture, Strings.CurrencyUpdated, at.ToString("t", CultureInfo.CurrentCulture), CurrencyService.Source)
                : CurrencyService.Failed ? Strings.CurrencyFailed : Strings.CurrencyReading;
            if (rates.FirstOrDefault(r => r.Code == "USD") is { } usd)
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                var value = Text(Shekels(usd.Shekels), 26, weight: FontWeights.Light);
                value.FlowDirection = FlowDirection.LeftToRight;
                line.Children.Add(value);
                dollar.Children.Add(Text("$1 · " + Strings.CurrencyUsd, 12, subtle: true));
                dollar.Children.Add(line);
                dollar.Children.Add(Change(usd.ChangePercent, 12));
            }
            foreach (var rate in rates)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var change = Change(rate.ChangePercent, 11);
                change.Width = 62;
                change.TextAlignment = TextAlignment.Right;
                DockPanel.SetDock(change, Dock.Right);
                row.Children.Add(change);
                var value = Text(Shekels(rate.Shekels), 13, weight: FontWeights.SemiBold);
                value.FlowDirection = FlowDirection.LeftToRight;
                value.Margin = new Thickness(8, 0, 8, 0);
                DockPanel.SetDock(value, Dock.Right);
                row.Children.Add(value);
                var symbol = Text(Symbol(rate.Code), 12, subtle: true);
                symbol.Width = 24;
                DockPanel.SetDock(symbol, Dock.Left);
                row.Children.Add(symbol);
                row.Children.Add(Text(CurrencyName(rate.Code), 13));
                list.Children.Add(row);
            }
            Show();
        });
        panel.Loaded += (_, _) => CurrencyService.Start();
        Show();
        return panel;
    }
}

/// <summary>
/// Reads the shekel's exchange rates: the Bank of Israel's representative rates (updated once a working day),
/// or, when that list can't be read, an open list of rates. Read when a currency widget first shows, then every hour.
/// </summary>
internal static class CurrencyService
{
    private static readonly HttpClient Http = CreateClient();

    private static DispatcherTimer? _timer;
    private static bool _reading;

    public static IReadOnlyList<CurrencyRate> Rates { get; private set; } = [];

    public static DateTime? LastRead { get; private set; }

    /// <summary>Where the rates came from ("בנק ישראל" or the open list).</summary>
    public static string Source { get; private set; } = "";

    public static bool Failed { get; private set; }

    public static event Action? Changed;

    private static HttpClient CreateClient()
    {
        var client = Net.Client(TimeSpan.FromSeconds(15));
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json, */*;q=0.5");
        return client;
    }

    public static void Start()
    {
        if (_timer is not null) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
        _timer.Tick += (_, _) => _ = Refresh();
        _timer.Start();
        NetworkStatus.InternetBack += () => { if (Failed || LastRead is null) _ = Refresh(); };
        _ = Refresh();
    }

    public static async Task Refresh()
    {
        if (_reading) return;
        if (!Net.Online) { Log.Write("Widgets: no internet; exchange rates read later."); return; }
        _reading = true;
        try
        {
            var rates = CurrencyRates.CommonOf(CurrencyRates.ParseBankOfIsrael(await Read(CurrencyRates.BankOfIsraelUrl)));
            var source = Strings.CurrencyBankOfIsrael;
            if (rates.Count == 0)
            {
                rates = CurrencyRates.CommonOf(CurrencyRates.ParseAgainstDollar(await Read(CurrencyRates.FallbackUrl)));
                source = Strings.CurrencyOpenSource;
            }
            if (rates.Count > 0)
            {
                Rates = rates;
                LastRead = DateTime.Now;
                Source = source;
                Failed = false;
                Log.Write($"Widgets: read {rates.Count} exchange rate(s) from {source}.");
            }
            else
            {
                Failed = true;
                Log.Write("Widgets: could not read exchange rates.");
            }
            Changed?.Invoke();
        }
        finally { _reading = false; }
    }

    private static async Task<string> Read(string url)
    {
        try
        {
            // On a worker thread: see Net.
            return await Net.Off(async () =>
            {
                using var answer = await Http.GetAsync(url);
                return answer.IsSuccessStatusCode ? await answer.Content.ReadAsStringAsync() : "";
            });
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            Log.Write($"Widgets: exchange rates from {new Uri(url).Host}: {ex.Message}");
            return "";
        }
    }
}

/// <summary>The options of a widget that has some of its own (a website, the mail, pictures), for its right-click menu on the desktop and in the board.</summary>
internal static class WidgetMenus
{
    /// <summary>
    /// The widget's own menu items. <paramref name="rebuild"/> saves and draws the widget again after a
    /// change; <paramref name="item"/> makes a menu item in the place's style (text, icon, click).
    /// </summary>
    public static List<Control> Options(PlacedWidget widget, Action rebuild, Func<string, string, Action?, MenuItem> item)
    {
        var options = new List<Control>();
        switch (widget.Kind)
        {
            case WidgetKind.Web:
                options.Add(item(Strings.WebChangeSite, "", () => { if (WidgetViews.ChooseSite(widget)) rebuild(); }));
                var locked = item(Strings.WebLockToSite, "", () =>
                {
                    widget.LockToSite = !widget.LockToSite;
                    rebuild();
                });
                locked.IsChecked = widget.LockToSite;
                locked.ToolTip = Strings.WebLockToSiteHint;
                options.Add(locked);
                var phone = item(Strings.WebPhoneLayout, "", () =>
                {
                    widget.Mobile = !widget.Mobile;
                    rebuild();
                });
                phone.IsChecked = widget.Mobile;
                options.Add(phone);
                var zoom = item(Strings.WebZoom, "", null);
                foreach (var (factor, text) in WidgetViews.WebZooms)
                {
                    var chosen = factor;
                    var z = item(text, "", () =>
                    {
                        widget.Zoom = chosen;
                        rebuild();
                    });
                    z.IsChecked = Math.Abs(widget.Zoom - factor) < 0.01;
                    zoom.Items.Add(z);
                }
                options.Add(zoom);
                break;
            case WidgetKind.Mail:
                options.Add(item(Strings.MailRefresh, "", () => _ = MailService.Refresh()));
                options.Add(item(Strings.MailSignIn, "", MailService.SignIn));
                options.Add(item(Strings.MailSignOut, "", () => _ = SignOutAndRefresh()));
                break;
            case WidgetKind.Pictures:
                options.Add(item(Strings.WidgetPicturesChoose, "", () => { if (WidgetViews.ChoosePictureFolder(widget)) rebuild(); }));
                var every = item(Strings.WidgetPicturesEvery, "", null);
                foreach (var (seconds, text) in WidgetViews.PictureTimes)
                {
                    var chosen = seconds;
                    var time = item(text, "", () =>
                    {
                        if (widget.Seconds == chosen) return;
                        widget.Seconds = chosen;
                        rebuild();
                    });
                    time.IsChecked = widget.Seconds == seconds;
                    every.Items.Add(time);
                }
                options.Add(every);
                break;
            case WidgetKind.Currency:
                options.Add(item(Strings.WidgetRefresh, "", () => _ = CurrencyService.Refresh()));
                break;
            case WidgetKind.Headlines or WidgetKind.Weather:
                options.Add(item(Strings.WidgetRefresh, "", WidgetViews.RefreshOnline));
                break;
        }
        return options;

        static async Task SignOutAndRefresh()
        {
            await WebHost.SignOutAll();
            await MailService.Refresh();
        }
    }
}

/// <summary>
/// A browser window inside a card is a window of its own: WPF can't cut it where a list scrolls it out of
/// sight, so it would cover the board's other parts. This cuts the window itself to the part of it that is
/// inside every scrolling list around it.
/// </summary>
internal static class HwndClip
{
    public static void Follow(HwndHost host)
    {
        Int32Rect? last = null;
        var ready = false;
        void Update()
        {
            if (!ready || host.Handle == 0 || PresentationSource.FromVisual(host) is null || !host.IsVisible) return;
            var visible = ScreenRect(host);
            if (visible.IsEmpty) return;
            var whole = visible;
            for (var parent = VisualTreeHelper.GetParent(host); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            {
                if (parent is not ScrollContentPresenter presenter) continue;
                visible.Intersect(ScreenRect(presenter));
                if (visible.IsEmpty) break;
            }
            Int32Rect? region = visible.IsEmpty
                ? new Int32Rect(0, 0, 0, 0)
                : Math.Abs(visible.Width - whole.Width) < 1 && Math.Abs(visible.Height - whole.Height) < 1
                    ? null
                    : new Int32Rect((int)Math.Round(visible.X - whole.X), (int)Math.Round(visible.Y - whole.Y), (int)Math.Round(visible.Width), (int)Math.Round(visible.Height));
            if (region == last) return;
            last = region;
            if (region is not { } r) SetWindowRgn(host.Handle, 0, true);
            else SetWindowRgn(host.Handle, CreateRectRgn(r.X, r.Y, r.X + r.Width, r.Y + r.Height), true); // the window owns the region from now on
        }
        host.Loaded += (_, _) => { ready = true; Update(); };
        host.Unloaded += (_, _) => ready = false;
        host.LayoutUpdated += (_, _) => Update();
        host.IsVisibleChanged += (_, _) => Update();
    }

    /// <summary>An element's rectangle on the screen, in pixels (either corner may come first in a right-to-left layout).</summary>
    private static Rect ScreenRect(FrameworkElement element)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0) return Rect.Empty;
        var a = element.PointToScreen(new Point(0, 0));
        var b = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
        return new Rect(a, b);
    }

    [DllImport("gdi32.dll")]
    private static extern nint CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);
}
