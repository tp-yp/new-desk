using System.Globalization;
using System.IO;
using System.Media;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// The widgets that can sit on the desktop or in the widgets board: what each one shows, in a small
/// and a large size. Each builds its own content and updates it only while it is on screen.
/// </summary>
internal static partial class WidgetViews
{
    /// <summary>The drag-and-drop format of a widget dragged from the board to the desktop (its kind's name).</summary>
    public const string DragFormat = "NewDesk.Widget";

    public const double SmallWidth = 172, MediumWidth = 258, LargeWidth = 344;

    public static double WidthOf(WidgetSize size) => size switch
    {
        WidgetSize.Small => SmallWidth,
        WidgetSize.Medium => MediumWidth,
        _ => LargeWidth,
    };

    /// <summary>The kinds offered in the desktop's "Add widget" menu, in that order.</summary>
    public static readonly WidgetKind[] Offered =
    [
        WidgetKind.Clock, WidgetKind.Today, WidgetKind.Zmanim, WidgetKind.Reminders, WidgetKind.Timer, WidgetKind.Weather,
        WidgetKind.Headlines, WidgetKind.Pictures, WidgetKind.Media, WidgetKind.Battery, WidgetKind.Computer,
        WidgetKind.Notifications, WidgetKind.Notes, WidgetKind.Currency, WidgetKind.Web, WidgetKind.Mail,
    ];

    public static string NameOf(WidgetKind kind) => kind switch
    {
        WidgetKind.Clock => Strings.WidgetClock,
        WidgetKind.Today => Strings.WidgetToday,
        WidgetKind.Weather => Strings.WidgetWeather,
        WidgetKind.Headlines => Strings.WidgetsHeadlines,
        WidgetKind.Computer => Strings.WidgetsComputer,
        WidgetKind.Notifications => Strings.WidgetsNotifications,
        WidgetKind.Notes => Strings.WidgetsNotes,
        WidgetKind.Reminders => Strings.WidgetReminders,
        WidgetKind.Timer => Strings.WidgetTimer,
        WidgetKind.Zmanim => Strings.WidgetZmanim,
        WidgetKind.Pictures => Strings.WidgetPictures,
        WidgetKind.Media => Strings.WidgetMedia,
        WidgetKind.Battery => Strings.WidgetBattery,
        WidgetKind.Web => Strings.WidgetWeb,
        WidgetKind.Mail => Strings.WidgetMail,
        WidgetKind.Currency => Strings.WidgetCurrency,
        _ => kind.ToString(),
    };

    public static string GlyphOf(WidgetKind kind) => kind switch
    {
        WidgetKind.Clock => "",
        WidgetKind.Today => "",
        WidgetKind.Weather => "",
        WidgetKind.Headlines => "",
        WidgetKind.Computer => "",
        WidgetKind.Notifications => "",
        WidgetKind.Notes => "",
        WidgetKind.Reminders => "",
        WidgetKind.Timer => "",
        WidgetKind.Zmanim => "\uE706",
        WidgetKind.Pictures => "\uE91B",
        WidgetKind.Media => "\uE8D6",
        WidgetKind.Battery => "\uE83F",
        WidgetKind.Web => "\uE774",
        WidgetKind.Mail => "\uE715",
        WidgetKind.Currency => "\uE8C7",
        _ => "",
    };

    /// <summary>The widget's content (no card around it). <paramref name="changed"/> is called when the widget's own data changed (a note).</summary>
    public static FrameworkElement Create(PlacedWidget widget, Action changed)
    {
        var size = VariantOf(widget);
        var small = size == WidgetSize.Small;
        return widget.Kind switch
        {
            WidgetKind.Clock => Clock(small),
            WidgetKind.Today => Today(small),
            WidgetKind.Weather => Weather(small),
            WidgetKind.Headlines => Headlines(small, size == WidgetSize.Medium),
            WidgetKind.Computer => Computer(small),
            WidgetKind.Notifications => Notifications(small),
            WidgetKind.Notes => Note(widget, small, changed),
            WidgetKind.Reminders => RemindersView(small),
            WidgetKind.Timer => new TimerView(small),
            WidgetKind.Zmanim => ZmanimView(small),
            WidgetKind.Pictures => new PicturesView(widget, small, changed),
            WidgetKind.Media => MediaView(small),
            WidgetKind.Battery => BatteryView(small),
            WidgetKind.Web => WebSiteView(widget, small, changed),
            WidgetKind.Mail => MailView(small),
            WidgetKind.Currency => CurrencyView(size),
            _ => new TextBlock { Text = widget.Kind.ToString() },
        };
    }

    /// <summary>The card's padding on each side (the content's width is the card's less twice this).</summary>
    public const double CardPadding = 14;

    /// <summary>
    /// Which of its three layouts a widget shows: the one chosen from its menu, or, for a card the user
    /// dragged to a width of its own, the one nearest that width.
    /// </summary>
    public static WidgetSize VariantOf(PlacedWidget widget)
    {
        if (widget.Width is not { } width) return widget.Size;
        var inner = width - 2 * CardPadding;
        return inner < (SmallWidth + MediumWidth) / 2 ? WidgetSize.Small
            : inner < (MediumWidth + LargeWidth) / 2 ? WidgetSize.Medium
            : WidgetSize.Large;
    }

    /// <summary>The widget's content in a holder that fits it to whatever size its card is.</summary>
    public static FrameworkElement Fitted(PlacedWidget widget, Action changed) => new WidgetFit
    {
        Child = Create(widget, changed),
        // A browser is a window of its own inside the card: it can't be shrunk by drawing, only cut.
        NoScale = widget.Kind is WidgetKind.Web,
        Center = widget.Kind is WidgetKind.Clock or WidgetKind.Timer or WidgetKind.Battery or WidgetKind.Weather or WidgetKind.Media,
    };

    // ---- Building blocks ----

    private static ShellTheme Look => Theme.Current;

    private static TextBlock Text(string text, double size, bool subtle = false, FontWeight? weight = null) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = subtle ? Look.SubtleText : Look.Text,
        FontWeight = weight ?? FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    public static UIElement Heading(WidgetKind kind)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        row.Children.Add(new TextBlock
        {
            Text = GlyphOf(kind), FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14,
            Foreground = Look.Accent, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(Text(NameOf(kind), 13, weight: FontWeights.SemiBold));
        return row;
    }

    /// <summary>A flat button that fits the widget card (rounded like the look's controls).</summary>
    public static Button FlatButton(object content, Action click, string? tip = null)
    {
        var hover = Look.Hover;
        var radius = Look.IsMaterial ? 16 : 6;
        var border = new FrameworkElementFactory(typeof(Border));
        border.Name = "Bd";
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(Border.BackgroundProperty, hover, "Bd"));
        template.Triggers.Add(over);
        var button = new Button
        {
            Content = content, Template = template, Padding = new Thickness(8, 4, 8, 4), Foreground = Look.Text,
            HorizontalContentAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand, Focusable = false, ToolTip = tip,
        };
        button.Click += (_, _) => click();
        return button;
    }

    public static TextBlock Glyph(string glyph, double size = 14) => new()
    {
        Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size, Foreground = Look.Text,
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
    };

    /// <summary>Runs <paramref name="tick"/> now and every <paramref name="every"/> while the element is on screen.</summary>
    private static T Ticking<T>(T element, TimeSpan every, Action tick) where T : FrameworkElement
    {
        var timer = new DispatcherTimer { Interval = every };
        timer.Tick += (_, _) => tick();
        element.Loaded += (_, _) => { tick(); timer.Start(); };
        element.Unloaded += (_, _) => timer.Stop();
        return element;
    }

    /// <summary>Calls <paramref name="update"/> when NewDesk's data for it changes, while the element is on screen.</summary>
    private static void Follow(FrameworkElement element, Action<Action> subscribe, Action<Action> unsubscribe, Action update)
    {
        void OnChange() => element.Dispatcher.BeginInvoke(update);
        element.Loaded += (_, _) => { update(); subscribe(OnChange); };
        element.Unloaded += (_, _) => unsubscribe(OnChange);
    }

    // ---- Clock: a round clock face, with the time and date under it ----

    private static FrameworkElement Clock(bool small)
    {
        var size = small ? 116.0 : 150.0;
        var face = new Canvas { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center };
        var c = size / 2;
        face.Children.Add(new Ellipse { Width = size, Height = size, Fill = Look.Hover, Stroke = Look.MenuBorder, StrokeThickness = 1 });
        for (var i = 0; i < 12; i++)
        {
            var angle = i * Math.PI / 6;
            var (inner, outer) = i % 3 == 0 ? (c - 12, c - 5) : (c - 8, c - 5);
            face.Children.Add(new Line
            {
                X1 = c + inner * Math.Sin(angle), Y1 = c - inner * Math.Cos(angle),
                X2 = c + outer * Math.Sin(angle), Y2 = c - outer * Math.Cos(angle),
                Stroke = i % 3 == 0 ? Look.Text : Look.SubtleText, StrokeThickness = i % 3 == 0 ? 2.5 : 1.5,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            });
        }
        Line Hand(double length, double thickness, Brush brush)
        {
            var hand = new Line
            {
                X1 = c, Y1 = c + Math.Min(10, length * 0.2), X2 = c, Y2 = c - length, Stroke = brush, StrokeThickness = thickness,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                RenderTransform = new RotateTransform(0, c, c),
            };
            face.Children.Add(hand);
            return hand;
        }
        var hour = Hand(c * 0.5, 4, Look.Text);
        var minute = Hand(c * 0.75, 3, Look.Text);
        var second = Hand(c * 0.8, 1.5, Look.Accent);
        face.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = Look.Accent, Margin = new Thickness(c - 3.5, c - 3.5, 0, 0) });
        // A clock face reads clockwise whatever the language.
        face.FlowDirection = FlowDirection.LeftToRight;

        var time = Text("", small ? 15 : 20, weight: FontWeights.SemiBold);
        time.HorizontalAlignment = HorizontalAlignment.Center;
        time.Margin = new Thickness(0, 8, 0, 0);
        var date = Text("", 12, subtle: true);
        date.HorizontalAlignment = HorizontalAlignment.Center;
        var panel = new StackPanel();
        panel.Children.Add(face);
        panel.Children.Add(time);
        if (!small) panel.Children.Add(date);
        return Ticking(panel, TimeSpan.FromSeconds(1), () =>
        {
            var now = DateTime.Now;
            ((RotateTransform)hour.RenderTransform).Angle = (now.Hour % 12 + now.Minute / 60.0) * 30;
            ((RotateTransform)minute.RenderTransform).Angle = (now.Minute + now.Second / 60.0) * 6;
            ((RotateTransform)second.RenderTransform).Angle = now.Second * 6;
            time.Text = now.ToString("t", CultureInfo.CurrentCulture);
            date.Text = HebrewDate.Format(now) is { } hebrew ? $"{now.ToString("ddd d MMM", CultureInfo.CurrentCulture)} · {hebrew}" : now.ToString("D", CultureInfo.CurrentCulture);
        });
    }

    // ---- Today: greeting, time, both dates, the weather ----

    private static FrameworkElement Today(bool small)
    {
        var greeting = Text("", 12, subtle: true);
        var time = Text("", small ? 30 : 40, weight: FontWeights.Light);
        var date = Text("", small ? 12 : 14);
        var hebrew = Text("", small ? 12 : 13, subtle: true);
        var weather = Text("", 13);
        weather.FontFamily = new FontFamily("Segoe UI Symbol, Segoe UI");
        weather.Margin = new Thickness(0, 6, 0, 0);
        var panel = new StackPanel();
        panel.Children.Add(greeting);
        panel.Children.Add(time);
        panel.Children.Add(date);
        panel.Children.Add(hebrew);
        panel.Children.Add(weather);
        return Ticking(panel, TimeSpan.FromSeconds(5), () =>
        {
            var now = DateTime.Now;
            greeting.Text = now.Hour switch
            {
                >= 5 and < 12 => Strings.WidgetsMorning,
                >= 12 and < 17 => Strings.WidgetsAfternoon,
                >= 17 and < 21 => Strings.WidgetsEvening,
                _ => Strings.WidgetsNight,
            };
            time.Text = now.ToString("t", CultureInfo.CurrentCulture);
            date.Text = now.ToString(small ? "ddd d MMM" : "D", CultureInfo.CurrentCulture);
            hebrew.Text = HebrewDate.Format(now) ?? "";
            hebrew.Visibility = hebrew.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            var w = OnlineFeeds.Weather;
            weather.Text = w is null ? "" : small ? $"{w.Glyph} {w.Degrees}" : $"{w.Glyph}  {w.Degrees} {w.Sky} · {w.Place}";
            weather.Visibility = w is null ? Visibility.Collapsed : Visibility.Visible;
        });
    }

    // ---- Weather ----

    private static FrameworkElement Weather(bool small)
    {
        var glyph = Text("", small ? 34 : 44);
        glyph.FontFamily = new FontFamily("Segoe UI Emoji, Segoe UI Symbol");
        var degrees = Text("", small ? 26 : 34, weight: FontWeights.Light);
        degrees.VerticalAlignment = VerticalAlignment.Center;
        degrees.Margin = new Thickness(10, 0, 0, 0);
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        top.Children.Add(glyph);
        top.Children.Add(degrees);
        var sky = Text("", 13);
        var place = Text("", 12, subtle: true);
        var off = Text(Strings.WidgetWeatherOff, 12, subtle: true);
        off.TextWrapping = TextWrapping.Wrap;
        var panel = new StackPanel();
        panel.Children.Add(RefreshHeading(WidgetKind.Weather, RefreshOnline));
        panel.Children.Add(top);
        panel.Children.Add(sky);
        panel.Children.Add(place);
        panel.Children.Add(off);
        Follow(panel, h => OnlineFeeds.Changed += h, h => OnlineFeeds.Changed -= h, () =>
        {
            var w = OnlineFeeds.Weather;
            top.Visibility = sky.Visibility = place.Visibility = w is null ? Visibility.Collapsed : Visibility.Visible;
            off.Visibility = w is null ? Visibility.Visible : Visibility.Collapsed;
            if (w is null) return;
            glyph.Text = w.Glyph;
            degrees.Text = w.Degrees;
            sky.Text = w.Sky;
            place.Text = w.Place;
        });
        return panel;
    }

    // ---- Headlines ----

    /// <summary>"עודכן ב-10:42", or nothing before the first reading.</summary>
    public static string UpdatedText() =>
        OnlineFeeds.LastNews is { } at ? string.Format(CultureInfo.CurrentCulture, Strings.WidgetUpdatedAt, at.ToString("t", CultureInfo.CurrentCulture)) : "";

    private static FrameworkElement Headlines(bool small, bool medium = false)
    {
        var list = new StackPanel();
        // A dock, not a stack: in a card the user made taller or shorter, the list takes the height left.
        var panel = new DockPanel { LastChildFill = true };
        var heading = RefreshHeading(WidgetKind.Headlines, RefreshOnline);
        DockPanel.SetDock(heading, Dock.Top);
        panel.Children.Add(heading);
        var updated = Text("", 10, subtle: true);
        updated.Margin = new Thickness(0, -4, 0, 6);
        DockPanel.SetDock(updated, Dock.Top);
        panel.Children.Add(updated);
        // All the kept headlines, in a list of fixed height that scrolls (the widget does not grow).
        var scroll = new ScrollViewer
        {
            Content = list, Height = small ? 260 : medium ? 340 : 420,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Wheel.ScrollGently(scroll);
        WidgetFit.SetGrow(scroll, true);
        panel.Children.Add(scroll);
        Follow(panel, h => OnlineFeeds.Changed += h, h => OnlineFeeds.Changed -= h, () =>
        {
            updated.Text = UpdatedText();
            list.Children.Clear();
            if (OnlineFeeds.Headlines.Count == 0)
            {
                var none = Text(Strings.WidgetWeatherOff, 12, subtle: true);
                none.TextWrapping = TextWrapping.Wrap;
                list.Children.Add(none);
                return;
            }
            // Every kept headline, each with its picture, in both sizes.
            foreach (var headline in OnlineFeeds.Headlines)
                list.Children.Add(HeadlineButton(headline, picture: true, null));
        });
        return panel;
    }

    /// <summary>
    /// One headline: its picture (when the site gives one and <paramref name="picture"/>), the title, and the
    /// site's name. A click opens the article in the browser.
    /// </summary>
    public static Button HeadlineButton(Headline headline, bool picture, Action? opened)
    {
        var row = new DockPanel();
        if (picture && headline.Image is { } address && Uri.TryCreate(address, UriKind.Absolute, out var source))
        {
            // Downloaded off the UI thread by HeadlineImages (WPF's own download looked the site up on the UI
            // thread and froze the shell for ~12 s per picture without internet); shown once it is here.
            var image = new Border
            {
                Width = 72, Height = 48, CornerRadius = new CornerRadius(Look.IsMaterial ? 12 : 6), Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Top,
                // Not mirrored in a right-to-left (Hebrew) layout.
                FlowDirection = FlowDirection.LeftToRight,
            };
            DockPanel.SetDock(image, Dock.Left);
            row.Children.Add(image);
            void Show(ImageSource? picture)
            {
                if (picture is null) image.Visibility = Visibility.Collapsed;
                else image.Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
            }
            if (HeadlineImages.Find(source.AbsoluteUri) is { } ready) Show(ready);
            else
            {
                var pending = HeadlineImages.Get(source, decodeWidth: 144);
                if (pending.IsCompleted) Show(pending.Result);
                else pending.ContinueWith(t => Show(t.IsCompletedSuccessfully ? t.Result : null), TaskScheduler.FromCurrentSynchronizationContext());
            }
        }
        var words = new StackPanel();
        var title = Text(headline.Title, 12);
        title.TextWrapping = TextWrapping.Wrap;
        title.MaxHeight = 34;
        words.Children.Add(title);
        if (headline.Source is { } site) words.Children.Add(Text(site, 10, subtle: true));
        row.Children.Add(words);
        var link = headline.Link;
        var button = FlatButton(row, () =>
        {
            if (link is null || !Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
            opened?.Invoke();
            Popups.AllowAnyForeground();
            Shell.Open(uri.AbsoluteUri);
        }, link);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = new Thickness(4, 4, 4, 4);
        return button;
    }

    // ---- The times of the day (zmanim), for the user's town ----

    private static FrameworkElement ZmanimView(bool small)
    {
        var place = Text("", 11, subtle: true);
        place.Margin = new Thickness(0, -4, 0, 4);
        var list = new Grid();
        list.ColumnDefinitions.Add(new ColumnDefinition());
        list.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        list.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var note = Text(Strings.ZmanimNote, 10, subtle: true);
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 6, 0, 0);
        var panel = new StackPanel();
        panel.Children.Add(Heading(WidgetKind.Zmanim));
        panel.Children.Add(place);
        panel.Children.Add(list);
        if (!small) panel.Children.Add(note);
        var shownFor = "";
        void Update()
        {
            var where = OnlineFeeds.Location;
            var now = DateTime.Now;
            var times = Zmanim.Of(where, now.Date);
            // After the day's last time: tomorrow's.
            if (times.Count > 0 && times[^1].When < now) times = Zmanim.Of(where, now.Date.AddDays(1));
            if (times.Count == 0) return;
            var next = times.FindIndex(t => t.When >= now);
            // Small: the next five times. Large: the whole day.
            var from = small ? Math.Max(0, Math.Min(next < 0 ? 0 : next, times.Count - 5)) : 0;
            var shown = small ? times.Skip(from).Take(5).ToList() : times;
            place.Text = $"{where.Name} · {times[0].When.ToString("ddd d/M", CultureInfo.CurrentCulture)}";
            var key = $"{where.Name}|{times[0].When.Date:d}|{next}|{small}|{string.Join(",", ReminderService.All.Where(r => r.Daily).Select(r => r.Zman + r.MinutesBefore))}";
            if (key == shownFor) return;
            shownFor = key;
            list.Children.Clear();
            list.RowDefinitions.Clear();
            for (var i = 0; i < shown.Count; i++)
            {
                var (name, when) = shown[i];
                var isNext = from + i == next;
                list.RowDefinitions.Add(new RowDefinition());
                var label = Text(name, 12, weight: isNext ? FontWeights.SemiBold : null);
                var time = Text(when.ToString("HH:mm", CultureInfo.CurrentCulture), 12, weight: isNext ? FontWeights.SemiBold : null);
                if (isNext) label.Foreground = time.Foreground = Look.Accent;
                time.Margin = new Thickness(12, 2, 0, 2);
                label.Margin = new Thickness(0, 2, 0, 2);
                Grid.SetRow(label, i);
                Grid.SetRow(time, i);
                Grid.SetColumn(time, 1);
                list.Children.Add(label);
                list.Children.Add(time);
                var bell = ZmanBell(name);
                Grid.SetRow(bell, i);
                Grid.SetColumn(bell, 2);
                list.Children.Add(bell);
            }
        }
        // The bells follow the reminders at once (set here or removed in the reminders widget).
        Follow(panel, h => ReminderService.Changed += h, h => ReminderService.Changed -= h, Update);
        return Ticking(panel, TimeSpan.FromSeconds(30), Update);
    }

    private static readonly int[] ZmanReminderMinutes = [0, 5, 10, 15, 20, 30, 45, 60];

    /// <summary>
    /// A bell beside a time of the day: lit when a fixed daily reminder is set for it. A click offers
    /// reminders at that time or a few minutes before it, every day.
    /// </summary>
    private static Button ZmanBell(string zman)
    {
        var set = ReminderService.DailyFor(zman);
        var glyph = Glyph(set.Count > 0 ? "\uEA8F" : "\uE7ED", 11);
        glyph.Foreground = set.Count > 0 ? Look.Accent : Look.SubtleText;
        Button? bell = null;
        bell = FlatButton(glyph, () =>
        {
            var menu = new ContextMenu { PlacementTarget = bell, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            menu.Items.Add(new MenuItem { Header = $"{Strings.ZmanRemind} ({zman})", IsEnabled = false, FontWeight = FontWeights.SemiBold });
            menu.Items.Add(new Separator());
            var now = ReminderService.DailyFor(zman);
            foreach (var minutes in ZmanReminderMinutes)
            {
                var m = minutes;
                var item = new MenuItem
                {
                    Header = m == 0 ? Strings.ZmanRemindAt : string.Format(CultureInfo.CurrentCulture, Strings.ZmanRemindBefore, m),
                    IsCheckable = true, IsChecked = now.Contains(m),
                };
                item.Click += (_, _) => ReminderService.ToggleDaily(zman, m);
                menu.Items.Add(item);
            }
            if (now.Count > 0)
            {
                menu.Items.Add(new Separator());
                var none = new MenuItem { Header = Strings.ZmanRemindNone };
                none.Click += (_, _) => ReminderService.RemoveDaily(zman);
                menu.Items.Add(none);
            }
            menu.IsOpen = true;
        }, Strings.ZmanRemind);
        bell.Padding = new Thickness(5, 1, 5, 1);
        bell.Margin = new Thickness(4, 0, 0, 0);
        bell.VerticalAlignment = VerticalAlignment.Center;
        return bell;
    }

    // ---- The computer ----

    private static FrameworkElement Computer(bool small)
    {
        var load = new MachineLoad();
        var panel = new StackPanel();
        panel.Children.Add(Heading(WidgetKind.Computer));
        var cpu = Meter(panel, Strings.WidgetsProcessor);
        var memory = Meter(panel, Strings.WidgetsMemory);
        var disk = small ? default : Meter(panel, Strings.WidgetsDisk);
        return Ticking(panel, TimeSpan.FromSeconds(2), () =>
        {
            var percent = load.Processor();
            SetMeter(cpu, percent, $"{percent}%");
            var (mem, used, total) = MachineLoad.Memory();
            SetMeter(memory, mem, small || total == 0 ? $"{mem}%" : $"{Gigabytes(used)} / {Gigabytes(total)}");
            if (!small && MachineLoad.SystemDrive() is { } drive && drive.Total > 0)
            {
                var usedPercent = (int)Math.Round(100.0 * (drive.Total - drive.Free) / drive.Total);
                SetMeter(disk, usedPercent, string.Format(CultureInfo.CurrentCulture, Strings.WidgetsDiskFree, Gigabytes(drive.Free)));
            }
        });
    }

    private static string Gigabytes(ulong bytes) => (bytes / 1024.0 / 1024 / 1024).ToString("0.#", CultureInfo.CurrentCulture) + " GB";

    private static (TextBlock Value, Border Fill) Meter(Panel host, string name)
    {
        var top = new DockPanel { Margin = new Thickness(0, 2, 0, 3) };
        var value = Text("", 11, subtle: true);
        DockPanel.SetDock(value, Dock.Right);
        top.Children.Add(value);
        top.Children.Add(Text(name, 12));
        host.Children.Add(top);
        var track = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Background = Look.Hover, Margin = new Thickness(0, 0, 0, 5) };
        var fill = new Border { CornerRadius = new CornerRadius(2.5), Background = Look.Accent, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        track.Child = fill;
        track.SizeChanged += (_, _) => fill.Width = track.ActualWidth * ((fill.Tag as double?) ?? 0);
        host.Children.Add(track);
        return (value, fill);
    }

    private static void SetMeter((TextBlock Value, Border Fill) meter, int percent, string text)
    {
        if (meter.Value is null) return;
        meter.Value.Text = text;
        var share = Math.Clamp(percent, 0, 100) / 100.0;
        meter.Fill.Tag = share;
        if (meter.Fill.Parent is Border track && track.ActualWidth > 0) meter.Fill.Width = track.ActualWidth * share;
    }

    // ---- Notifications ----

    private static FrameworkElement Notifications(bool small)
    {
        var list = new StackPanel();
        var panel = new StackPanel();
        panel.Children.Add(Heading(WidgetKind.Notifications));
        panel.Children.Add(list);
        Follow(panel, h => NotificationCenter.Changed += h, h => NotificationCenter.Changed -= h, () =>
        {
            list.Children.Clear();
            var entries = NotificationCenter.Entries.Take(small ? 2 : 4).ToList();
            if (entries.Count == 0)
            {
                list.Children.Add(Text(Strings.WidgetsNoNotifications, 12, subtle: true));
                return;
            }
            foreach (var entry in entries)
            {
                var text = new StackPanel();
                text.Children.Add(Text(entry.App, 11, subtle: true));
                text.Children.Add(Text(string.IsNullOrWhiteSpace(entry.Title) ? entry.Text : entry.Title, 12, weight: FontWeights.SemiBold));
                var button = FlatButton(text, entry.Activate);
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.Padding = new Thickness(4, 3, 4, 3);
                list.Children.Add(button);
            }
        });
        return panel;
    }

    // ---- A note (each note widget keeps its own words) ----

    private static FrameworkElement Note(PlacedWidget widget, bool small, Action changed)
    {
        var box = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = small ? 90 : 130, MaxHeight = small ? 160 : 260,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.Transparent, Foreground = Look.Text,
            CaretBrush = Look.Text, BorderThickness = new Thickness(0), Padding = new Thickness(2), FontSize = 13, Text = widget.Text ?? "",
        };
        var hint = Text(Strings.WidgetsNotesHint, 12, subtle: true);
        hint.IsHitTestVisible = false;
        hint.Margin = new Thickness(4, 2, 0, 0);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var save = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        save.Tick += (_, _) => { save.Stop(); widget.Text = box.Text; changed(); };
        box.TextChanged += (_, _) =>
        {
            hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            save.Stop();
            save.Start();
        };
        box.Unloaded += (_, _) => { if (save.IsEnabled) { save.Stop(); widget.Text = box.Text; changed(); } };
        var grid = new Grid();
        grid.Children.Add(box);
        grid.Children.Add(hint);
        WidgetFit.SetGrow(grid, true);
        box.MinHeight = Math.Min(box.MinHeight, 40);
        grid.MinHeight = small ? 90 : 130;
        grid.MaxHeight = small ? 160 : 260;
        box.MaxHeight = double.PositiveInfinity;
        var panel = new DockPanel { LastChildFill = true };
        var heading = Heading(WidgetKind.Notes);
        DockPanel.SetDock(heading, Dock.Top);
        panel.Children.Add(heading);
        panel.Children.Add(grid);
        return panel;
    }

    // ---- Reminders ----

    private static FrameworkElement RemindersView(bool small)
    {
        var list = new StackPanel();
        var panel = new StackPanel();
        panel.Children.Add(Heading(WidgetKind.Reminders));
        panel.Children.Add(list);

        // Adding: what to remind, and when ("21:30", or minutes from now), with quick choices.
        var what = new TextBox { FontSize = 12, Padding = new Thickness(4, 3, 4, 3), Background = Look.Hover, Foreground = Look.Text, CaretBrush = Look.Text, BorderThickness = new Thickness(0) };
        var when = new TextBox { FontSize = 12, Padding = new Thickness(4, 3, 4, 3), Width = 64, Background = Look.Hover, Foreground = Look.Text, CaretBrush = Look.Text, BorderThickness = new Thickness(0), FlowDirection = FlowDirection.LeftToRight, Text = "+10" };
        var whatHint = Text(Strings.WidgetReminderWhat, 12, subtle: true);
        whatHint.IsHitTestVisible = false;
        whatHint.Margin = new Thickness(6, 3, 0, 0);
        what.TextChanged += (_, _) => whatHint.Visibility = what.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var whatHost = new Grid();
        whatHost.Children.Add(what);
        whatHost.Children.Add(whatHint);
        var error = Text("", 11);
        error.Foreground = Look.BatteryCritical;
        error.TextWrapping = TextWrapping.Wrap;
        error.Visibility = Visibility.Collapsed;
        void Add(string? at = null)
        {
            if (!ReminderTime.TryParse(at ?? when.Text, DateTime.Now, out var time))
            {
                error.Text = Strings.WidgetReminderBadTime;
                error.Visibility = Visibility.Visible;
                return;
            }
            error.Visibility = Visibility.Collapsed;
            ReminderService.Add(what.Text.Trim().Length == 0 ? Strings.WidgetReminders : what.Text.Trim(), time);
            what.Text = "";
        }
        what.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Add(); e.Handled = true; } };
        when.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Add(); e.Handled = true; } };
        var addRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var addButton = FlatButton(Glyph("", 12), () => Add(), Strings.WidgetReminderAdd);
        addButton.Padding = new Thickness(6, 4, 6, 4);
        DockPanel.SetDock(addButton, Dock.Right);
        DockPanel.SetDock(when, Dock.Right);
        when.Margin = new Thickness(6, 0, 4, 0);
        when.ToolTip = Strings.WidgetReminderWhenHint;
        addRow.Children.Add(addButton);
        addRow.Children.Add(when);
        if (small)
        {
            // Narrow: what to remind on a row of its own, when and the add button under it.
            whatHost.Margin = new Thickness(0, 8, 0, 0);
            panel.Children.Add(whatHost);
            addRow.Margin = new Thickness(0, 4, 0, 0);
            when.HorizontalAlignment = HorizontalAlignment.Stretch;
            when.Width = double.NaN;
            DockPanel.SetDock(when, Dock.Left);
            when.Margin = new Thickness(0, 0, 4, 0);
        }
        else addRow.Children.Add(whatHost);
        panel.Children.Add(addRow);
        if (!small)
        {
            var quick = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            foreach (var (label, at) in new[] { (Strings.WidgetIn10, "+10"), (Strings.WidgetIn30, "+30"), (Strings.WidgetIn60, "+60") })
            {
                var b = FlatButton(Text(label, 11, subtle: true), () => Add(at));
                b.Padding = new Thickness(6, 2, 6, 2);
                quick.Children.Add(b);
            }
            panel.Children.Add(quick);
        }
        panel.Children.Add(error);

        Follow(panel, h => ReminderService.Changed += h, h => ReminderService.Changed -= h, () =>
        {
            list.Children.Clear();
            var all = ReminderService.All.OrderBy(r => r.When).Take(small ? 3 : 6).ToList();
            if (all.Count == 0)
            {
                list.Children.Add(Text(Strings.WidgetNoReminders, 12, subtle: true));
                return;
            }
            foreach (var reminder in all)
            {
                var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
                var id = reminder.Id;
                var remove = FlatButton(Glyph("", 9), () => ReminderService.Remove(id), Strings.WidgetReminderRemove);
                remove.Padding = new Thickness(5);
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                var at = Text(reminder.Daily ? $"{Strings.WidgetEveryDay} {reminder.When.ToString("t", CultureInfo.CurrentCulture)}" : When(reminder.When), 11, subtle: true);
                at.Margin = new Thickness(8, 0, 4, 0);
                at.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(at, Dock.Right);
                row.Children.Add(at);
                var text = Text(reminder.Text, 12);
                text.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(text);
                list.Children.Add(row);
            }
        });
        return panel;
    }

    private static string When(DateTime time)
    {
        var culture = CultureInfo.CurrentCulture;
        if (time.Date == DateTime.Today) return time.ToString("t", culture);
        if (time.Date == DateTime.Today.AddDays(1)) return $"{Strings.WidgetTomorrow} {time.ToString("t", culture)}";
        return time.ToString("d/M HH:mm", culture);
    }

    // ---- Timer: counts down, rings when done ----

    private sealed class TimerView : StackPanel
    {
        private readonly TextBlock _time;
        private readonly Button _go;
        private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
        private TimeSpan _length = TimeSpan.FromMinutes(5);
        private TimeSpan _left = TimeSpan.FromMinutes(5);
        private DateTime? _endsAt;

        public TimerView(bool small)
        {
            Children.Add(Heading(WidgetKind.Timer));
            _time = Text("", small ? 32 : 42, weight: FontWeights.Light);
            _time.HorizontalAlignment = HorizontalAlignment.Center;
            _time.FlowDirection = FlowDirection.LeftToRight;
            Children.Add(_time);
            var presets = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 4) };
            foreach (var minutes in small ? new[] { 1, 5, 10 } : new[] { 1, 3, 5, 10, 15, 25, 60 })
            {
                var m = minutes;
                var b = FlatButton(Text(m.ToString(CultureInfo.CurrentCulture), 12, subtle: true), () => SetLength(TimeSpan.FromMinutes(m)),
                    string.Format(CultureInfo.CurrentCulture, Strings.WidgetTimerMinutes, m));
                b.Padding = new Thickness(7, 2, 7, 2);
                presets.Children.Add(b);
            }
            Children.Add(presets);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            _go = FlatButton(Glyph("", 16), StartOrPause, Strings.WidgetTimerStart);
            _go.Background = Look.AccentSoft;
            _go.Padding = new Thickness(14, 6, 14, 6);
            var reset = FlatButton(Glyph("", 14), () => SetLength(_length), Strings.WidgetTimerReset);
            reset.Padding = new Thickness(12, 6, 12, 6);
            reset.Margin = new Thickness(6, 0, 0, 0);
            buttons.Children.Add(_go);
            buttons.Children.Add(reset);
            Children.Add(buttons);
            _tick.Tick += (_, _) => Update();
            Unloaded += (_, _) => _tick.Stop();
            Loaded += (_, _) => { if (_endsAt is not null) _tick.Start(); };
            Show();
        }

        private void SetLength(TimeSpan length)
        {
            _length = _left = length;
            _endsAt = null;
            _tick.Stop();
            Show();
        }

        private void StartOrPause()
        {
            if (_endsAt is { } end)
            {
                _left = end - DateTime.Now;
                _endsAt = null;
                _tick.Stop();
            }
            else
            {
                if (_left <= TimeSpan.Zero) _left = _length;
                _endsAt = DateTime.Now + _left;
                _tick.Start();
            }
            Show();
        }

        private void Update()
        {
            if (_endsAt is not { } end) return;
            _left = end - DateTime.Now;
            if (_left <= TimeSpan.Zero)
            {
                _left = TimeSpan.Zero;
                _endsAt = null;
                _tick.Stop();
                ReminderService.Ring(Strings.WidgetTimerDone, timer: true);
            }
            Show();
        }

        private void Show()
        {
            var left = _left < TimeSpan.Zero ? TimeSpan.Zero : _left;
            var seconds = (int)Math.Ceiling(left.TotalSeconds);
            _time.Text = seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60:00}:{seconds % 60:00}";
            ((TextBlock)_go.Content).Text = _endsAt is null ? "" : "";
            _go.ToolTip = _endsAt is null ? Strings.WidgetTimerStart : Strings.WidgetTimerPause;
        }
    }
}

/// <summary>
/// The user's reminders: kept in a file, checked every few seconds, and shown with a sound when their
/// time comes (also when NewDesk was closed at that time: they show once it starts again).
/// </summary>
internal static class ReminderService
{
    private static readonly string File =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "reminders.json");

    private static List<Reminder> _all = [];
    private static DispatcherTimer? _timer;
    private static ReminderPopup? _popup;

    public static IReadOnlyList<Reminder> All => _all;

    public static event Action? Changed;

    public static void Start()
    {
        if (_timer is not null) return;
        _all = Load();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += (_, _) => Check();
        _timer.Start();
        Check();
    }

    public static void Add(string text, DateTime when)
    {
        _all.Add(new Reminder { Text = text, When = when });
        Save();
    }

    public static void Remove(string id)
    {
        if (_all.RemoveAll(r => r.Id == id) > 0) Save();
    }

    /// <summary>The fixed daily reminders set for this time of the day (their minutes before it).</summary>
    public static IReadOnlyList<int> DailyFor(string zman) =>
        _all.Where(r => r.Zman == zman).Select(r => r.MinutesBefore).Order().ToList();

    /// <summary>Turns a fixed daily reminder <paramref name="minutesBefore"/> minutes before <paramref name="zman"/> on or off.</summary>
    public static void ToggleDaily(string zman, int minutesBefore)
    {
        if (_all.RemoveAll(r => r.Zman == zman && r.MinutesBefore == minutesBefore) == 0)
        {
            var text = minutesBefore == 0 ? zman : string.Format(CultureInfo.CurrentCulture, Strings.ZmanRemindText, minutesBefore, zman);
            _all.Add(new Reminder { Text = text, Zman = zman, MinutesBefore = minutesBefore, When = NextDaily(zman, minutesBefore, DateTime.Now) });
            Log.Write($"Reminders: daily reminder {minutesBefore} min before {zman}.");
        }
        Save();
    }

    public static void RemoveDaily(string zman)
    {
        if (_all.RemoveAll(r => r.Zman == zman) > 0) Save();
    }

    /// <summary>The next time after <paramref name="after"/> that is <paramref name="minutesBefore"/> minutes before the day's <paramref name="zman"/>, in the user's town.</summary>
    private static DateTime NextDaily(string zman, int minutesBefore, DateTime after)
    {
        for (var day = 0; day < 4; day++)
        {
            var times = Zmanim.Of(OnlineFeeds.Location, after.Date.AddDays(day));
            var match = times.FindIndex(t => t.Name == zman);
            if (match < 0) continue;
            var at = times[match].When.AddMinutes(-minutesBefore);
            if (at > after) return at;
        }
        return after.AddDays(1);
    }

    private static void Check()
    {
        var now = DateTime.Now;
        var due = ReminderTime.Due(_all, now);
        if (due.Count == 0) return;
        foreach (var reminder in due)
        {
            if (reminder.Daily)
            {
                // Rings only when it is on time (a computer that was off does not ring old ones), then
                // waits for tomorrow's.
                if (now - reminder.When < TimeSpan.FromMinutes(10)) Ring(reminder.Text, reminder);
                reminder.When = NextDaily(reminder.Zman!, reminder.MinutesBefore, now.AddMinutes(1));
                continue;
            }
            _all.Remove(reminder);
            Ring(reminder.Text, reminder);
        }
        Save();
    }

    /// <summary>Shows the pop-up with a sound. A reminder can be put off for five minutes from it.</summary>
    public static void Ring(string text, Reminder? reminder = null, bool timer = false)
    {
        AlarmSound.Play(timer ? UiSettings.Current.TimerSound : UiSettings.Current.ReminderSound);
        _popup ??= new ReminderPopup();
        _popup.ShowReminder(text, reminder is null ? null : () => Add(reminder.Text, DateTime.Now.AddMinutes(5)));
        Log.Write("Reminders: one came due.");
    }

    private static List<Reminder> Load()
    {
        try
        {
            if (System.IO.File.Exists(File)) return JsonSerializer.Deserialize<List<Reminder>>(System.IO.File.ReadAllText(File)) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"Reminders: could not read ({ex.Message}).");
        }
        return [];
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(_all));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Reminders: could not save: {ex.Message}");
        }
        Changed?.Invoke();
    }
}

/// <summary>A reminder or a finished timer: stays a while at the bottom corner, with "later" and "close".</summary>
internal sealed class ReminderPopup : ShellPopup
{
    private readonly TextBlock _text = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxWidth = 300 };
    private readonly Button _later;
    private Action? _snooze;

    public ReminderPopup() : base(TimeSpan.FromSeconds(30))
    {
        var theme = Theme.Current;
        _text.Foreground = theme.Text;
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        header.Children.Add(new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Foreground = theme.Accent, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(new TextBlock { Text = Strings.WidgetReminders, Foreground = theme.SubtleText, FontSize = 12, Margin = new Thickness(8, 0, 0, 0) });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        _later = WidgetViews.FlatButton(new TextBlock { Text = Strings.WidgetReminderLater, Foreground = theme.Text }, () => { _snooze?.Invoke(); Hide(); });
        var close = WidgetViews.FlatButton(new TextBlock { Text = Strings.WidgetReminderClose, Foreground = theme.Text }, Hide);
        // The alarm keeps ringing until the pop-up is answered or goes away by itself.
        IsVisibleChanged += (_, _) => { if (!IsVisible) AlarmSound.Stop(); };
        close.Margin = new Thickness(6, 0, 0, 0);
        buttons.Children.Add(_later);
        buttons.Children.Add(close);
        var body = new StackPanel { Width = 300 };
        body.Children.Add(header);
        body.Children.Add(_text);
        body.Children.Add(buttons);
        Content = Card(body);
    }

    public void ShowReminder(string text, Action? snooze)
    {
        _text.Text = text;
        _snooze = snooze;
        _later.Visibility = snooze is null ? Visibility.Collapsed : Visibility.Visible;
        ShowFor((area, size) => new Point(area.Right - size.Width - 4, area.Bottom - size.Height - 4));
    }
}

/// <summary>
/// The day's halachic times for a place, from the Zmanim library (a port of KosherJava's). Sea-level
/// sunrise and sunset are not used: the town's height is taken into account, as in most Israeli calendars.
/// </summary>
internal static class Zmanim
{
    /// <summary>The day's sunrise and sunset; null when they cannot be worked out.</summary>
    public static (DateTime Sunrise, DateTime Sunset)? SunOf(NewDesk.Core.Place place, DateTime day)
    {
        var times = Of(place, day);
        var rise = times.FirstOrDefault(t => t.Name == Strings.ZmanSunrise).When;
        var set = times.FirstOrDefault(t => t.Name == Strings.ZmanSunset).When;
        return rise == default || set == default ? null : (rise, set);
    }

    public static List<(string Name, DateTime When)> Of(NewDesk.Core.Place place, DateTime day)
    {
        try
        {
            var location = new global::Zmanim.Utilities.GeoLocation(place.Name, place.Latitude, place.Longitude, Math.Max(0, place.Elevation),
                new global::Zmanim.TimeZone.WindowsTimeZone(TimeZoneInfo.Local));
            var calendar = new global::Zmanim.ComplexZmanimCalendar(day, location);
            var list = new List<(string, DateTime?)>
            {
                (Strings.ZmanAlos, calendar.GetAlosHashachar()),
                (Strings.ZmanMisheyakir, calendar.GetMisheyakir11Point5Degrees()),
                (Strings.ZmanSunrise, calendar.GetSunrise()),
                (Strings.ZmanShmaMga, calendar.GetSofZmanShmaMGA()),
                (Strings.ZmanShmaGra, calendar.GetSofZmanShmaGRA()),
                (Strings.ZmanTfilaGra, calendar.GetSofZmanTfilaGRA()),
                (Strings.ZmanChatzos, calendar.GetChatzos()),
                (Strings.ZmanMinchaGedola, calendar.GetMinchaGedola()),
                (Strings.ZmanPlag, calendar.GetPlagHamincha()),
                (Strings.ZmanSunset, calendar.GetSunset()),
                (Strings.ZmanTzais, calendar.GetTzais()),
                (Strings.ZmanTzaisRt, calendar.GetTzais72()),
            };
            return list.Where(z => z.Item2 is not null).Select(z => (z.Item1, z.Item2!.Value)).ToList();
        }
        catch (Exception ex)
        {
            Log.Write($"Zmanim: could not work out the times: {ex.Message}");
            return [];
        }
    }
}

/// <summary>
/// The sounds a reminder or the timer can ring with: Windows' own alarm and ring sounds (in its Media
/// folder), repeated for up to half a minute, or none.
/// </summary>
internal static class AlarmSound
{
    private static System.Media.SoundPlayer? _player;
    private static DispatcherTimer? _stop;

    /// <summary>The choices for settings: (file name, shown name). An empty name is "no sound".</summary>
    public static List<(string File, string Name)> Choices()
    {
        var list = new List<(string, string)> { ("", Strings.AlarmNone), ("*", Strings.SoundSystem) };
        try
        {
            var media = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media");
            foreach (var (prefix, name) in new[] { ("Alarm", Strings.SoundAlarm), ("Ring", Strings.SoundRing) })
                foreach (var file in Directory.EnumerateFiles(media, prefix + "*.wav").Order(StringComparer.OrdinalIgnoreCase))
                {
                    var number = System.IO.Path.GetFileNameWithoutExtension(file)[prefix.Length..].TrimStart('0');
                    list.Add((System.IO.Path.GetFileName(file), $"{name} {number}"));
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return list;
    }

    /// <summary>Plays the sound ("" none, "*" Windows' notification sound, else a file of Windows' Media folder).</summary>
    public static void Play(string? sound, bool once = false)
    {
        Stop();
        try
        {
            if (string.IsNullOrEmpty(sound)) return;
            var file = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", sound);
            if (sound == "*" || !File.Exists(file))
            {
                SystemSounds.Exclamation.Play();
                return;
            }
            _player = new System.Media.SoundPlayer(file);
            if (once)
            {
                _player.Play();
                return;
            }
            _player.PlayLooping();
            _stop ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _stop.Tick -= OnStop;
            _stop.Tick += OnStop;
            _stop.Start();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            Log.Write($"Alarm: could not play {sound}: {ex.Message}");
        }
    }

    private static void OnStop(object? sender, EventArgs e) => Stop();

    public static void Stop()
    {
        _stop?.Stop();
        if (_player is null) return;
        try { _player.Stop(); _player.Dispose(); }
        catch (InvalidOperationException) { }
        _player = null;
    }
}
