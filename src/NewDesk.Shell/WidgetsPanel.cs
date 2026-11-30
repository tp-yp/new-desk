using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// NewDesk's widgets board, opened from its button on the bar: a greeting with the time and both
/// dates, the computer's state (processor, memory, drive, battery), the newest notifications, and a
/// note of the user's own that is kept between sessions. Everything is read on this computer; nothing
/// is fetched from the internet.
/// </summary>
internal sealed class WidgetsPanel : PanelWindow
{
    private static readonly string NotesFile =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "notes.txt");

    private readonly SystemStatus _status;
    private readonly MachineLoad _load = new();
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _saveNotes;

    private readonly TextBlock _greeting = new() { FontSize = 13 };
    private readonly TextBlock _time = new() { FontSize = 40, FontWeight = FontWeights.Light };
    private readonly TextBlock _date = new() { FontSize = 14 };
    private readonly TextBlock _hebrewDate = new() { FontSize = 13 };
    private readonly (TextBlock Value, Border Fill) _cpu, _memory, _disk, _battery;
    private readonly FrameworkElement _batteryRow;
    private readonly StackPanel _notifications = new();
    private readonly TextBlock _weather = new() { FontSize = 14, Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _headlines = new();
    private readonly Border _headlinesCard;
    private readonly TextBox _notes;

    public WidgetsPanel(SystemStatus status)
    {
        Kind = PanelKind.Widgets;
        Title = "NewDesk widgets";
        Width = 400;
        _status = status;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/NewDesk.Shell;component/PanelStyles.xaml") });

        var page = new StackPanel { Margin = new Thickness(12) };

        // ---- Time and date ----
        var today = Card();
        var todayPanel = new StackPanel { Margin = new Thickness(4, 2, 4, 4) };
        _greeting.SetResourceReference(StyleProperty, "Subtle");
        _hebrewDate.SetResourceReference(StyleProperty, "Subtle");
        todayPanel.Children.Add(_greeting);
        todayPanel.Children.Add(_time);
        todayPanel.Children.Add(_date);
        todayPanel.Children.Add(_hebrewDate);
        todayPanel.Children.Add(_weather);
        today.Child = todayPanel;
        page.Children.Add(today);

        // ---- News headlines (when the user turned on weather and headlines) ----
        var headlines = new StackPanel();
        headlines.Children.Add(Heading(Strings.WidgetsHeadlines, "\uE789"));
        headlines.Children.Add(_headlines);
        _headlinesCard = Card();
        _headlinesCard.Child = headlines;
        page.Children.Add(_headlinesCard);

        // ---- The computer ----
        var machine = new StackPanel();
        machine.Children.Add(Heading(Strings.WidgetsComputer, ""));
        _cpu = Meter(machine, Strings.WidgetsProcessor);
        _memory = Meter(machine, Strings.WidgetsMemory);
        _disk = Meter(machine, Strings.WidgetsDisk);
        var batteryHost = new StackPanel();
        _battery = Meter(batteryHost, Strings.WidgetsBattery);
        _batteryRow = batteryHost;
        machine.Children.Add(batteryHost);
        var machineCard = Card();
        machineCard.Child = machine;
        page.Children.Add(machineCard);

        // ---- Newest notifications ----
        var news = new StackPanel();
        news.Children.Add(Heading(Strings.WidgetsNotifications, "\uEA8F"));
        news.Children.Add(_notifications);
        var newsCard = Card();
        newsCard.Child = news;
        page.Children.Add(newsCard);

        // ---- A note of the user's own ----
        var note = new StackPanel();
        note.Children.Add(Heading(Strings.WidgetsNotes, ""));
        _notes = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 84,
            MaxHeight = 180,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.Transparent,
            Foreground = TextBrush,
            CaretBrush = TextBrush,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2),
            FontSize = 13,
            Text = ReadNotes(),
        };
        var hint = new TextBlock { Text = Strings.WidgetsNotesHint, IsHitTestVisible = false, Margin = new Thickness(4, 2, 0, 0) };
        hint.SetResourceReference(StyleProperty, "Subtle");
        _notes.TextChanged += (_, _) =>
        {
            hint.Visibility = _notes.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _saveNotes!.Stop();
            _saveNotes.Start();
        };
        hint.Visibility = _notes.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var noteBox = new Grid();
        noteBox.Children.Add(_notes);
        noteBox.Children.Add(hint);
        note.Children.Add(noteBox);
        var noteCard = Card();
        noteCard.Child = note;
        page.Children.Add(noteCard);

        Content = page;

        _saveNotes = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _saveNotes.Tick += (_, _) => { _saveNotes.Stop(); SaveNotes(); };
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => UpdateAll();
        NotificationCenter.Changed += UpdateNotifications;
        OnlineFeeds.Changed += UpdateOnline;
        Closed += (_, _) =>
        {
            NotificationCenter.Changed -= UpdateNotifications;
            OnlineFeeds.Changed -= UpdateOnline;
        };
        UpdateOnline();
    }

    protected override void OnOpening()
    {
        _load.Processor(); // the first reading starts the count
        UpdateAll();
        UpdateNotifications();
        _timer.Start();
    }

    protected override void OnHidden()
    {
        _timer.Stop();
        if (_saveNotes.IsEnabled)
        {
            _saveNotes.Stop();
            SaveNotes();
        }
    }

    private void UpdateAll()
    {
        var now = DateTime.Now;
        var culture = CultureInfo.CurrentCulture;
        _greeting.Text = now.Hour switch
        {
            >= 5 and < 12 => Strings.WidgetsMorning,
            >= 12 and < 17 => Strings.WidgetsAfternoon,
            >= 17 and < 21 => Strings.WidgetsEvening,
            _ => Strings.WidgetsNight,
        };
        _time.Text = now.ToString("t", culture);
        _date.Text = now.ToString("D", culture);
        var hebrew = HebrewDate.Format(now);
        _hebrewDate.Text = hebrew ?? "";
        _hebrewDate.Visibility = hebrew is null ? Visibility.Collapsed : Visibility.Visible;

        var cpu = _load.Processor();
        Show(_cpu, cpu, $"{cpu}%");
        var (memory, used, total) = MachineLoad.Memory();
        Show(_memory, memory, total == 0 ? "" : $"{Gigabytes(used)} / {Gigabytes(total)}");
        if (MachineLoad.SystemDrive() is { } drive && drive.Total > 0)
        {
            var usedPercent = (int)Math.Round(100.0 * (drive.Total - drive.Free) / drive.Total);
            Show(_disk, usedPercent, string.Format(culture, Strings.WidgetsDiskFree, Gigabytes(drive.Free)));
        }
        _batteryRow.Visibility = _status.HasBattery ? Visibility.Visible : Visibility.Collapsed;
        if (_status.HasBattery) Show(_battery, _status.BatteryPercent, _status.BatteryText);
    }

    private void UpdateOnline()
    {
        var weather = OnlineFeeds.Weather;
        _weather.Text = weather is null ? "" : $"{weather.Glyph}  {weather.Degrees} {weather.Sky} · {weather.Place}";
        _weather.FontFamily = new FontFamily("Segoe UI Symbol, Segoe UI");
        _weather.Visibility = weather is null ? Visibility.Collapsed : Visibility.Visible;
        _headlines.Children.Clear();
        foreach (var headline in OnlineFeeds.Headlines.Take(5))
        {
            var button = new Button
            {
                Content = new TextBlock { Text = headline.Title, TextWrapping = TextWrapping.Wrap, FontSize = 13 },
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(6, 4, 6, 4),
                ToolTip = headline.Link,
            };
            button.SetResourceReference(StyleProperty, "FlatButton");
            var link = headline.Link;
            button.Click += (_, _) =>
            {
                if (link is null || !Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
                HidePanel(fromDeactivate: false);
                Popups.AllowAnyForeground();
                Shell.Open(uri.AbsoluteUri);
            };
            _headlines.Children.Add(button);
        }
        _headlinesCard.Visibility = _headlines.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Gigabytes(ulong bytes) => (bytes / 1024.0 / 1024 / 1024).ToString("0.#", CultureInfo.CurrentCulture) + " GB";

    private void UpdateNotifications()
    {
        _notifications.Children.Clear();
        var entries = NotificationCenter.Entries.Take(3).ToList();
        if (entries.Count == 0)
        {
            var none = new TextBlock { Text = Strings.WidgetsNoNotifications, Margin = new Thickness(4, 2, 4, 2) };
            none.SetResourceReference(StyleProperty, "Subtle");
            _notifications.Children.Add(none);
            return;
        }
        foreach (var entry in entries)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            if (entry.AppIcon is { } icon)
            {
                var image = new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
                DockPanel.SetDock(image, Dock.Left);
                row.Children.Add(image);
            }
            var time = new TextBlock { Text = entry.Time, FontSize = 11, Margin = new Thickness(8, 0, 0, 0), Foreground = SubtleBrush };
            DockPanel.SetDock(time, Dock.Right);
            row.Children.Add(time);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = entry.App, FontSize = 11, Foreground = SubtleBrush, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(entry.Title) ? entry.Text : entry.Title,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            row.Children.Add(text);
            var button = new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6, 4, 6, 4) };
            button.SetResourceReference(StyleProperty, "FlatButton");
            button.Click += (_, _) =>
            {
                HidePanel(fromDeactivate: false);
                entry.Activate();
            };
            _notifications.Children.Add(button);
        }
    }

    // ---- Building blocks ----

    private Border Card()
    {
        var card = new Border { Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(14, 12, 14, 12) };
        card.SetResourceReference(StyleProperty, "Card");
        return card;
    }

    private UIElement Heading(string text, string glyph)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var icon = new TextBlock { Text = glyph, FontSize = 14, Margin = new Thickness(0, 0, 8, 0), Foreground = AccentBrush };
        icon.SetResourceReference(StyleProperty, "Glyph");
        row.Children.Add(icon);
        var title = new TextBlock { Text = text };
        title.SetResourceReference(StyleProperty, "Title");
        row.Children.Add(title);
        return row;
    }

    /// <summary>A labelled bar: the name, the value at the other end, a thin bar filled to the percent.</summary>
    private (TextBlock Value, Border Fill) Meter(Panel host, string name)
    {
        var top = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var value = new TextBlock { FontSize = 12, Foreground = SubtleBrush };
        DockPanel.SetDock(value, Dock.Right);
        top.Children.Add(value);
        top.Children.Add(new TextBlock { Text = name, FontSize = 13 });
        host.Children.Add(top);
        var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = HoverBrush, Margin = new Thickness(0, 0, 0, 6) };
        var fill = new Border { CornerRadius = new CornerRadius(3), Background = AccentBrush, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        track.Child = fill;
        track.SizeChanged += (_, _) => fill.Width = track.ActualWidth * ((fill.Tag as double?) ?? 0);
        host.Children.Add(track);
        return (value, fill);
    }

    private static void Show((TextBlock Value, Border Fill) meter, int percent, string text)
    {
        meter.Value.Text = text;
        var share = Math.Clamp(percent, 0, 100) / 100.0;
        meter.Fill.Tag = share;
        if (meter.Fill.Parent is Border track && track.ActualWidth > 0) meter.Fill.Width = track.ActualWidth * share;
    }

    private static string ReadNotes()
    {
        try { return File.Exists(NotesFile) ? File.ReadAllText(NotesFile) : ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Widgets: could not read the note: {ex.Message}");
            return "";
        }
    }

    private void SaveNotes()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(NotesFile)!);
            File.WriteAllText(NotesFile, _notes.Text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Widgets: could not save the note: {ex.Message}");
        }
    }
}
