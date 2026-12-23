using System.Diagnostics;

using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// NewDesk's own settings: the look (Windows 11 / Material, light or dark, accent colour,
/// transparency) and the small choices made elsewhere until now. Every change applies at once.
/// </summary>
public sealed class SettingsWindow : Window
{
    /// <summary>Accent colours to choose from (besides Windows' own).</summary>
    private static readonly string[] Swatches =
        ["#0067C0", "#6750A4", "#B3261E", "#E8710A", "#2E7D32", "#00796B", "#C2185B", "#5D6B7A"];

    private readonly ShellTheme _theme = Theme.Current;
    private readonly StackPanel _page = new() { Margin = new Thickness(28, 20, 28, 12) };

    public SettingsWindow()
    {
        Title = Strings.NewDeskSettings;
        // Never bigger than the screen's free area (a small or scaled screen had the bottom cut off).
        var area = SystemParameters.WorkArea;
        Width = Math.Min(940, Math.Max(560, area.Width - 40));
        Height = Math.Min(780, Math.Max(420, area.Height - 40));
        MinWidth = 560;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = _theme.SolidMenu;
        Foreground = _theme.Text;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        if (_theme.IsMaterial) UseMaterialButtons();
        Build();
        Content = Compose();
    }

    private void Build()
    {
        var s = UiSettings.Current;
        // The title, and the guide's button at its end.
        var guide = new Button
        {
            Padding = new Thickness(14, 6, 14, 6), VerticalAlignment = VerticalAlignment.Center,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Text = "\uE82D", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) },
                    new TextBlock { Text = Strings.GuideButton, VerticalAlignment = VerticalAlignment.Center },
                },
            },
            ToolTip = Strings.GuideButtonHint,
        };
        guide.Click += (_, _) => new GuideWindow { Owner = this }.Show();
        DockPanel.SetDock(guide, Dock.Right);
        _page.Children.Add(new DockPanel
        {
            Margin = new Thickness(0, 0, 0, 16),
            Children =
            {
                guide,
                new TextBlock
                {
                    Text = Strings.NewDeskSettings,
                    FontSize = 28,
                    FontWeight = FontWeights.SemiBold,
                    FontFamily = _theme.HeadingFont,
                },
            },
        });

        // ---- Style ----
        var styles = new UniformGrid { Columns = 3, Margin = new Thickness(-6, 0, -6, 0) };
        styles.Children.Add(StyleCard(ShellStyle.Windows11, Strings.SetStyleWindows, Strings.SetStyleWindowsHint, s.Style == ShellStyle.Windows11, enabled: true));
        styles.Children.Add(StyleCard(ShellStyle.Material, Strings.SetStyleMaterial, Strings.SetStyleMaterialHint, s.Style == ShellStyle.Material, enabled: true));
        styles.Children.Add(StyleCard(ShellStyle.Mac, Strings.SetStyleMac, Strings.SetStyleMacHint, s.Style == ShellStyle.Mac, enabled: true));
        Section(Strings.SetStyle, styles, "\uE771");

        // ---- Colours ----
        var modes = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (mode, text) in new[] { (ColorMode.System, Strings.SetModeSystem), (ColorMode.Light, Strings.SetModeLight), (ColorMode.Dark, Strings.SetModeDark) })
            modes.Children.Add(Segment(text, s.ColorMode == mode, () => { UiSettings.Current.ColorMode = mode; SaveLook(); }));

        var swatches = new WrapPanel();
        swatches.Children.Add(Swatch(null, s.Accent is null));
        foreach (var hex in Swatches)
            swatches.Children.Add(Swatch(hex, string.Equals(s.Accent, hex, StringComparison.OrdinalIgnoreCase)));

        var colors = new StackPanel();
        colors.Children.Add(Label(Strings.SetMode));
        colors.Children.Add(modes);
        colors.Children.Add(Label(Strings.SetAutoDark, top: 16));
        colors.Children.Add(AutoDarkChoice());
        colors.Children.Add(Label(Strings.SetAccent, top: 16));
        colors.Children.Add(swatches);
        // Each look keeps its own transparency: switching looks brings back what was chosen for it.
        var glass = s.GlassOf(s.Style);
        colors.Children.Add(Toggle(Strings.SetTransparency,
            (s.Style switch
            {
                ShellStyle.Material => Strings.SetTransparencyHintMaterial,
                ShellStyle.Mac => Strings.SetTransparencyHintMac,
                _ => Strings.SetTransparencyHint,
            }) + " " + Strings.SetTransparencyPerLook, glass.On,
            on => { UiSettings.Current.SetGlass(UiSettings.Current.Style, on: on); SaveLook(); }, top: 16));
        colors.Children.Add(Label(Strings.SetTransparencyLevel, top: 12));
        colors.Children.Add(Choice(
            ShellTheme.TransparencyLevels.Select(l => (l, l == ShellTheme.DefaultTransparencyLevel ? $"{l}% ({Strings.SetHeightNormal})" : $"{l}%")).ToArray(),
            ShellTheme.TransparencyLevels.Contains(glass.Level) ? glass.Level : ShellTheme.DefaultTransparencyLevel,
            value => { UiSettings.Current.SetGlass(UiSettings.Current.Style, level: value); SaveLook(); }));
        Section(Strings.SetColors, Card(colors), "\uE790");

        // ---- Taskbar (the Mac look: the dock and the top bar) ----
        var bar = new StackPanel();
        // Where the bar sits, and whether it hides itself (the bars are made again for either).
        bar.Children.Add(Label(s.Style == ShellStyle.Mac ? Strings.SetDockEdge : Strings.SetBarEdge));
        if (s.Style == ShellStyle.Mac)
            bar.Children.Add(Choice(
                [(NewDesk.Core.BarEdge.Bottom, Strings.SetBarEdgeBottom), (NewDesk.Core.BarEdge.Left, Strings.SetBarEdgeLeft), (NewDesk.Core.BarEdge.Right, Strings.SetBarEdgeRight)],
                s.MainEdge, value => { UiSettings.Current.DockEdge = value; SaveLook(); }));
        else
            bar.Children.Add(Choice(
                [(NewDesk.Core.BarEdge.Bottom, Strings.SetBarEdgeBottom), (NewDesk.Core.BarEdge.Top, Strings.SetBarEdgeTop),
                 (NewDesk.Core.BarEdge.Left, Strings.SetBarEdgeLeft), (NewDesk.Core.BarEdge.Right, Strings.SetBarEdgeRight)],
                s.TaskbarEdge, value => { UiSettings.Current.TaskbarEdge = value; SaveLook(); }));
        bar.Children.Add(Toggle(Strings.SetAutoHide, Strings.SetAutoHideHint, s.BarAutoHide,
            on => { UiSettings.Current.BarAutoHide = on; SaveLook(); }, top: 12));
        bar.Children.Add(new TextBlock
        {
            Text = App.IsOnlyShell ? Strings.SetBarEdgeHintShell : Strings.SetBarEdgeHint,
            FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 16),
        });
        string Size(int h, int usual) => h == usual ? $"{h} ({Strings.SetHeightNormal})" : h.ToString(CultureInfo.CurrentCulture);
        if (s.Style == ShellStyle.Mac)
        {
            bar.Children.Add(Label(Strings.SetDockHeight));
            bar.Children.Add(Choice(
                NewDesk.Core.TaskbarLayout.DockHeights.Select(h => (h, Size(h, NewDesk.Core.TaskbarLayout.DefaultDockHeight))).ToArray(),
                NewDesk.Core.TaskbarLayout.ClampDockHeight(s.DockHeight), value => { UiSettings.Current.DockHeight = value; UiSettings.Save(); }));
            bar.Children.Add(Label(Strings.SetTopBarHeight, top: 16));
            bar.Children.Add(Choice(
                NewDesk.Core.TaskbarLayout.TopBarHeights.Select(h => (h, Size(h, NewDesk.Core.TaskbarLayout.DefaultTopBarHeight))).ToArray(),
                NewDesk.Core.TaskbarLayout.ClampTopBarHeight(s.TopBarHeight), value => { UiSettings.Current.TopBarHeight = value; UiSettings.Save(); }));
        }
        else
        {
            bar.Children.Add(Label(Strings.SetAlignment));
            bar.Children.Add(Choice(
                [(NewDesk.Core.AppsAlignment.Center, Strings.SetAlignCenter), (NewDesk.Core.AppsAlignment.Start, Strings.SetAlignStart)],
                s.AppsAlignment, value => { UiSettings.Current.AppsAlignment = value; UiSettings.Save(); }));
            bar.Children.Add(Label(Strings.SetHeight, top: 16));
            bar.Children.Add(Choice(
                NewDesk.Core.TaskbarLayout.Heights.Select(h => (h, Size(h, 48))).ToArray(),
                NewDesk.Core.TaskbarLayout.ClampHeight(s.TaskbarHeight), value => { UiSettings.Current.TaskbarHeight = value; UiSettings.Save(); }));
            bar.Children.Add(new TextBlock { Text = Strings.SetHeightHint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 0) });
        }
        bar.Children.Add(Label(Strings.SetCompact, top: 16));
        bar.Children.Add(Choice(
            [(0, Strings.SetSpacingNormal), (1, Strings.SetSpacingMedium), (2, Strings.SetSpacingTight)],
            Math.Clamp(s.TaskbarSpacing, 0, 2), value => { UiSettings.Current.TaskbarSpacing = value; UiSettings.Save(); }));
        bar.Children.Add(new TextBlock { Text = Strings.SetCompactHint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap });
        _tickerBox = (CheckBox)Toggle(Strings.SetTicker, Strings.SetTickerHint,
            s.Layout.Any(slot => slot.Item == NewDesk.Core.BarItem.Notifications && slot.Visible),
            on => SaveLayout(NewDesk.Core.TaskbarLayout.SetVisible(UiSettings.Current.Layout, NewDesk.Core.BarItem.Notifications, on)), top: 12);
        bar.Children.Add(_tickerBox);
        bar.Children.Add(Label(Strings.SetTaskbarText, top: 16));
        bar.Children.Add(OwnTextEditor());
        bar.Children.Add(new TextBlock { Text = Strings.SetTaskbarTextHint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        // The Start button's picture: the look's own, or one of the user's.
        bar.Children.Add(Label(Strings.SetStartIcon, top: 16));
        var startIcon = new WrapPanel();
        startIcon.Children.Add(PlainButton(Strings.SetStartIconChoose, () => { if (CustomIcons.ChooseStart()) Rebuild(); }));
        if (s.StartIcon is not null) startIcon.Children.Add(PlainButton(Strings.SetStartIconReset, () => { CustomIcons.ResetStart(); Rebuild(); }));
        bar.Children.Add(startIcon);
        bar.Children.Add(Label(Strings.SetBarDate, top: 16));
        bar.Children.Add(Choice(
            [(NewDesk.Core.BarDateMode.FollowCalendar, Strings.SetDateFollow), (NewDesk.Core.BarDateMode.Gregorian, Strings.SetDateGregorian),
             (NewDesk.Core.BarDateMode.Hebrew, Strings.SetDateHebrew), (NewDesk.Core.BarDateMode.Both, Strings.SetDateBoth)],
            s.TaskbarDate, value => { UiSettings.Current.TaskbarDate = value; UiSettings.Save(); }));
        bar.Children.Add(new TextBlock { Text = Strings.SetDateHint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        bar.Children.Add(Toggle(Strings.SetHebrewCalendar, null, s.HebrewCalendar,
            on => { UiSettings.Current.HebrewCalendar = on; UiSettings.Save(); }, top: 14));
        bar.Children.Add(Toggle(Strings.SetOnlyOwnPopups, Strings.SetOnlyOwnPopupsHint, s.OnlyOwnPopups,
            on => { UiSettings.Current.OnlyOwnPopups = on; UiSettings.Save(); App.ApplyPopupChoice(); }, top: 14));
        bar.Children.Add(Toggle(Strings.SetDndFullScreen, Strings.SetDndFullScreenHint, s.DndFullScreen,
            on => { UiSettings.Current.DndFullScreen = on; UiSettings.Save(); }, top: 12));
        bar.Children.Add(Label(Strings.SetPopupSeconds, top: 14));
        bar.Children.Add(Choice(
            new[] { 1, 3, 5, 6, 10, 15, 30, 60, 90, 120 }.Select(n => (n, n < 60 ? string.Format(CultureInfo.CurrentCulture, Strings.SetSecondsN, n)
                : n == 60 ? Strings.SetOneMinute : n == 90 ? Strings.SetMinuteHalf : Strings.SetTwoMinutes)).ToArray(),
            new[] { 1, 3, 5, 6, 10, 15, 30, 60, 90, 120 }.Contains(s.PopupSeconds) ? s.PopupSeconds : 6,
            value => { UiSettings.Current.PopupSeconds = value; UiSettings.Save(); }));
        bar.Children.Add(Toggle(Strings.SetCloseAllAsk, null, s.CloseAllAsk,
            on => { UiSettings.Current.CloseAllAsk = on; UiSettings.Save(); }, top: 14));
        bar.Children.Add(Toggle(Strings.SetBatteryPercent, null, s.BatteryPercent,
            on => { UiSettings.Current.BatteryPercent = on; UiSettings.Save(); }, top: 12));
        Section(s.Style == ShellStyle.Mac ? Strings.SetDock : Strings.SetTaskbar, Card(bar), "\uE7C4");

        // ---- The widgets button ----
        var widgets = new StackPanel();
        widgets.Children.Add(Toggle(Strings.SetWidgetsWindows, Strings.SetWidgetsWindowsHint, s.WidgetsWindowsBoard,
            on => { UiSettings.Current.WidgetsWindowsBoard = on; UiSettings.Save(); }));
        widgets.Children.Add(Toggle(Strings.SetWidgetsOnline, Strings.SetWidgetsOnlineHint, s.WidgetsOnline,
            on => { UiSettings.Current.WidgetsOnline = on; UiSettings.Save(); }, top: 12));
        // Each place on its own: the button, the board.
        widgets.Children.Add(Toggle(Strings.SetButtonWeather, null, s.ButtonWeather, on => { UiSettings.Current.ButtonWeather = on; UiSettings.Save(); }, top: 10));
        widgets.Children.Add(Toggle(Strings.SetButtonNews, null, s.ButtonNews, on => { UiSettings.Current.ButtonNews = on; UiSettings.Save(); }, top: 6));
        widgets.Children.Add(Toggle(Strings.SetBoardWeather, null, s.BoardWeather, on => { UiSettings.Current.BoardWeather = on; UiSettings.Save(); }, top: 6));
        widgets.Children.Add(Toggle(Strings.SetBoardNews, null, s.BoardNews, on => { UiSettings.Current.BoardNews = on; UiSettings.Save(); }, top: 6));
        widgets.Children.Add(Label(Strings.SetWeatherPlace, top: 16));
        // A town from the list, or any other place typed in.
        var town = new ComboBox
        {
            IsEditable = true, IsTextSearchEnabled = true, MinWidth = 300, HorizontalAlignment = HorizontalAlignment.Left,
            ItemsSource = NewDesk.Core.Places.Israel.Select(p => p.Name).ToList(), Text = s.WeatherPlace ?? "",
        };
        var townTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        townTimer.Tick += (_, _) =>
        {
            townTimer.Stop();
            var value = town.Text.Trim();
            if ((UiSettings.Current.WeatherPlace ?? "") == value) return;
            UiSettings.Current.WeatherPlace = value.Length == 0 ? null : value;
            UiSettings.Save();
        };
        town.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => { townTimer.Stop(); townTimer.Start(); }));
        town.SelectionChanged += (_, _) => { townTimer.Stop(); townTimer.Start(); };
        widgets.Children.Add(town);
        widgets.Children.Add(new TextBlock { Text = Strings.SetWeatherPlaceHint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        widgets.Children.Add(Label(Strings.SetNewsSite, top: 16));
        // Several sites at once: the known ones as check boxes, any others one address on each line.
        var known = OnlineFeeds.NewsSites;
        bool IsKnown(string feed) => known.Any(k => string.Equals(k.Url, feed, StringComparison.OrdinalIgnoreCase));
        var siteBoxes = new List<(CheckBox Box, string Url)>();
        var moreFeeds = new TextBox
        {
            Text = string.Join(Environment.NewLine, s.AllNewsFeeds.Where(f => !IsKnown(f))), AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            MinHeight = 64, MaxHeight = 140, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(6, 4, 6, 4),
            MinWidth = 300, HorizontalAlignment = HorizontalAlignment.Left, FlowDirection = FlowDirection.LeftToRight,
        };
        void SaveFeeds()
        {
            var own = moreFeeds.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            UiSettings.Current.SetNewsFeeds(siteBoxes.Where(b => b.Box.IsChecked == true).Select(b => b.Url).Concat(own));
            UiSettings.Save();
        }
        foreach (var (name, url) in known)
        {
            var box = (CheckBox)Toggle(name, null, s.AllNewsFeeds.Any(f => string.Equals(f, url, StringComparison.OrdinalIgnoreCase)), _ => SaveFeeds(), top: 4);
            siteBoxes.Add((box, url));
            widgets.Children.Add(box);
        }
        widgets.Children.Add(Label(Strings.SetNewsMore, top: 12));
        var moreTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        moreTimer.Tick += (_, _) => { moreTimer.Stop(); SaveFeeds(); };
        moreFeeds.TextChanged += (_, _) => { moreTimer.Stop(); moreTimer.Start(); };
        widgets.Children.Add(moreFeeds);
        widgets.Children.Add(new TextBlock { Text = Strings.SetNewsMoreHint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        widgets.Children.Add(Label(Strings.SetNewsMinutes, top: 16));
        var minutes = new TextBox
        {
            Text = s.NewsMinutes.ToString(CultureInfo.CurrentCulture),
            MaxLength = 8, Padding = new Thickness(6, 4, 6, 4), Width = 90, HorizontalAlignment = HorizontalAlignment.Left,
            FlowDirection = FlowDirection.LeftToRight,
        };
        var minutesTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        minutesTimer.Tick += (_, _) =>
        {
            minutesTimer.Stop();
            var text = minutes.Text.Trim().Replace(',', '.');
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value <= 0 || !double.IsFinite(value)) return;
            UiSettings.Current.NewsMinutes = value;
            UiSettings.Save();
        };
        minutes.TextChanged += (_, _) => { minutesTimer.Stop(); minutesTimer.Start(); };
        widgets.Children.Add(minutes);
        widgets.Children.Add(new TextBlock { Text = Strings.SetNewsMinutesHint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        widgets.Children.Add(Label(Strings.SetNewsKeep, top: 16));
        var keep = new TextBox
        {
            Text = s.NewsKeepCount.ToString(CultureInfo.CurrentCulture),
            MaxLength = 3, Padding = new Thickness(6, 4, 6, 4), Width = 90, HorizontalAlignment = HorizontalAlignment.Left,
            FlowDirection = FlowDirection.LeftToRight,
        };
        var keepTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        keepTimer.Tick += (_, _) =>
        {
            keepTimer.Stop();
            if (!int.TryParse(keep.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) || count <= 0) return;
            UiSettings.Current.NewsKeep = Math.Clamp(count, 3, 200);
            UiSettings.Save();
        };
        keep.TextChanged += (_, _) => { keepTimer.Stop(); keepTimer.Start(); };
        widgets.Children.Add(keep);
        widgets.Children.Add(new TextBlock { Text = Strings.SetNewsKeepHint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        // The reminders' and the timer's sounds, each with a button to hear it.
        foreach (var (label, chosenSound, save) in new (string, string, Action<string>)[]
                 {
                     (Strings.SetReminderSound, s.ReminderSound, v => UiSettings.Current.ReminderSound = v),
                     (Strings.SetTimerSound, s.TimerSound, v => UiSettings.Current.TimerSound = v),
                 })
        {
            widgets.Children.Add(Label(label, top: 16));
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var choices = AlarmSound.Choices();
            var box = new ComboBox { MinWidth = 220, ItemsSource = choices.Select(c => c.Name).ToList() };
            box.SelectedIndex = Math.Max(0, choices.FindIndex(c => string.Equals(c.File, chosenSound, StringComparison.OrdinalIgnoreCase)));
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedIndex < 0) return;
                save(choices[box.SelectedIndex].File);
                UiSettings.Save();
            };
            var listen = new Button { Content = Strings.SetSoundTry, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0) };
            listen.Click += (_, _) => AlarmSound.Play(box.SelectedIndex >= 0 ? choices[box.SelectedIndex].File : "", once: true);
            row.Children.Add(box);
            row.Children.Add(listen);
            widgets.Children.Add(row);
        }
        widgets.Children.Add(new TextBlock { Text = Strings.SetSoundHint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        Section(Strings.SetWidgets, Card(widgets), "\uE909");

        var items = new StackPanel();
        items.Children.Add(new TextBlock { Text = s.Style == ShellStyle.Mac ? Strings.SetItemsHintMac : Strings.SetItemsHint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        items.Children.Add(_itemRows);
        items.Children.Add(PlainButton(Strings.SetResetLayout, () => SaveLayout(null)));
        BuildItemRows();
        Section(Strings.SetItems, Card(items), "\uE8FD");

        // ---- Desktop ----
        var desk = new StackPanel();
        var desktopToggle = Toggle(Strings.SetDesktop, App.IsOnlyShell ? Strings.DesktopNeededMessage : Strings.SetDesktopHint,
            ((App)Application.Current).IsDesktopEnabled, ((App)Application.Current).SetDesktopEnabled);
        desktopToggle.IsEnabled = !App.IsOnlyShell;
        desk.Children.Add(desktopToggle);
        desk.Children.Add(new Border { Height = 12 });
        desk.Children.Add(Toggle(Strings.SetCheckBoxes, Strings.SetCheckBoxesHint, s.DesktopCheckBoxes,
            on => { UiSettings.Current.DesktopCheckBoxes = on; UiSettings.Save(); }));
        desk.Children.Add(Toggle(Strings.SetAlignGrid, Strings.SetAlignGridHint, s.DesktopAlignToGrid,
            on => { UiSettings.Current.DesktopAlignToGrid = on; UiSettings.Save(); }, top: 12));
        desk.Children.Add(Toggle(Strings.SetWidgetsGrid, Strings.SetWidgetsGridHint, s.WidgetsDesktopGrid,
            on => { UiSettings.Current.WidgetsDesktopGrid = on; UiSettings.Save(); }, top: 12));
        desk.Children.Add(Label(Strings.SetDesktopIconSize, top: 16));
        desk.Children.Add(Choice(
            UiSettings.DesktopIconSizes.Select(size => (size, size == 48 ? $"{size} ({Strings.SetHeightNormal})" : size.ToString(CultureInfo.CurrentCulture))).ToArray(),
            s.DesktopIconSizeValid,
            value => { UiSettings.Current.DesktopIconSize = value; UiSettings.Save(); ((App)Application.Current).ReopenDesktop(); }));
        desk.Children.Add(Label(Strings.SetPageBarSize, top: 16));
        desk.Children.Add(Choice(
            UiSettings.PageBarSizes.Select(p => (p, p == 100 ? $"{p}% ({Strings.SetHeightNormal})" : $"{p}%")).ToArray(),
            UiSettings.PageBarSizes.Contains(s.PageBarSize) ? s.PageBarSize : 100,
            value => { UiSettings.Current.PageBarSize = value; UiSettings.Save(); }));
        Section(Strings.SetDesktopSection, Card(desk), "\uE7F4");

        // ---- Launch groups ----
        Section(Strings.LgTitle, Card(LaunchGroupList()), "\uE768");

        // ---- The Android look's app drawer ----
        var drawer = new StackPanel();
        drawer.Children.Add(new TextBlock { Text = Strings.SetDrawerHint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        drawer.Children.Add(Label(Strings.SetDrawerColumns));
        drawer.Children.Add(Choice(
            UiSettings.DrawerColumnChoices.Select(c => (c, c == 5 ? $"{c} ({Strings.SetHeightNormal})" : c.ToString(CultureInfo.CurrentCulture))).ToArray(),
            s.DrawerColumnsValid, value => { UiSettings.Current.DrawerColumns = value; UiSettings.Save(); }));
        drawer.Children.Add(Label(Strings.SetDrawerIconSize, top: 16));
        drawer.Children.Add(Choice(
            UiSettings.DrawerIconSizes.Select(size => (size, size switch
            {
                28 => $"{size} ({Strings.SetIconSmall})",
                52 => $"{size} ({Strings.SetHeightNormal})",
                68 => $"{size} ({Strings.SetIconLarge})",
                _ => size.ToString(CultureInfo.CurrentCulture),
            })).ToArray(),
            s.DrawerIconSizeValid, value => { UiSettings.Current.DrawerIconSize = value; UiSettings.Save(); }));
        drawer.Children.Add(Toggle(Strings.SetDrawerLabels, null, s.DrawerLabels,
            on => { UiSettings.Current.DrawerLabels = on; UiSettings.Save(); }, top: 16));
        drawer.Children.Add(Toggle(Strings.SetAllAppsGrid, Strings.SetAllAppsGridHint, s.StartAllAppsGrid,
            on => { UiSettings.Current.StartAllAppsGrid = on; SaveLook(); }, top: 12));
        // Android calls it the app drawer; in the other looks it is Start.
        Section(s.Style == ShellStyle.Material ? Strings.SetDrawer : Strings.ItemStart, Card(drawer), "\uE71D");

        // ---- Programs hidden from Start ----
        var hidden = new StackPanel();
        hidden.Children.Add(new TextBlock { Text = Strings.SetHiddenAppsHint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var hiddenList = new StackPanel();
        hidden.Children.Add(hiddenList);
        void FillHidden()
        {
            hiddenList.Children.Clear();
            var apps = UiSettings.Current.StartHiddenApps.OrderBy(a => a.Value, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (apps.Count == 0)
            {
                hiddenList.Children.Add(new TextBlock { Text = Strings.SetHiddenAppsNone, Foreground = _theme.SubtleText });
                return;
            }
            foreach (var (id, name) in apps)
            {
                var show = PlainButton(Strings.SetHiddenAppsShow, () =>
                {
                    UiSettings.Current.StartHiddenApps.Remove(id);
                    UiSettings.Save();
                    FillHidden();
                });
                DockPanel.SetDock(show, Dock.Right);
                hiddenList.Children.Add(new DockPanel
                {
                    Margin = new Thickness(0, 0, 0, 6),
                    Children = { show, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis } },
                });
            }
            if (apps.Count > 1)
                hiddenList.Children.Add(PlainButton(Strings.SetHiddenAppsShowAll, () =>
                {
                    UiSettings.Current.StartHiddenApps.Clear();
                    UiSettings.Save();
                    FillHidden();
                }));
        }
        FillHidden();
        Section(Strings.SetHiddenApps, Card(hidden), "\uED1A");

        // ---- A password on these settings ----
        var lockPanel = new StackPanel();
        lockPanel.Children.Add(new TextBlock { Text = Strings.SetLockHint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var lockState = new TextBlock { Margin = new Thickness(0, 0, 0, 10), FontWeight = FontWeights.SemiBold };
        lockPanel.Children.Add(lockState);
        var lockButtons = new WrapPanel();
        lockPanel.Children.Add(lockButtons);
        void FillLock()
        {
            lockState.Text = SettingsLock.HasPassword ? Strings.SetLockOn : Strings.SetLockOff;
            lockButtons.Children.Clear();
            lockButtons.Children.Add(PlainButton(SettingsLock.HasPassword ? Strings.SetLockChange : Strings.SetLockSet, () =>
            {
                SettingsLock.AskNew(this);
                FillLock();
            }));
            if (SettingsLock.HasPassword)
                lockButtons.Children.Add(PlainButton(Strings.SetLockRemove, () =>
                {
                    if (MessageBox.Show(this, Strings.SetLockRemoveConfirm, Strings.AppName, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                    SettingsLock.Remove();
                    FillLock();
                }));
        }
        FillLock();
        Section(Strings.SetLock, Card(lockPanel), "\uE72E");

        var app = (App)Application.Current;

        // ---- NewDesk as Windows' shell, and Files ----
        var shell = new StackPanel();
        var current = ShellRegistry.UserValue();
        var set = NewDesk.Core.LogonShell.IsNewDesk(current);
        var status = App.IsOnlyShell
            ? (set ? Strings.SetShellNow : Strings.SetShellNowBackNext)
            : set ? Strings.SetShellNext
            : NewDesk.Core.LogonShell.IsExplorer(current) ? Strings.SetShellNowExplorer
            : Strings.SetShellOther + current;
        shell.Children.Add(new TextBlock { Text = status, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        shell.Children.Add(Label(Strings.SetShellTools, top: 14));
        shell.Children.Add(Label(Strings.SetShellClipboard, top: 6));
        shell.Children.Add(Choice([(true, Strings.SetShellToolNewDesk), (false, Strings.SetShellToolWindows)], s.ShellOwnClipboard,
            own => { UiSettings.Current.ShellOwnClipboard = own; UiSettings.Save(); }));
        shell.Children.Add(Label(Strings.SetShellSnip, top: 6));
        shell.Children.Add(Choice([(true, Strings.SetShellToolNewDesk), (false, Strings.SetShellToolWindows)], s.ShellOwnSnip,
            own => { UiSettings.Current.ShellOwnSnip = own; UiSettings.Save(); }));
        shell.Children.Add(new TextBlock { Text = Strings.SetShellHint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10) });
        var shellButtons = new WrapPanel();
        if (!set) shellButtons.Children.Add(PlainButton(Strings.SetShellMake, MakeShell));
        if (set || App.IsOnlyShell) shellButtons.Children.Add(PlainButton(Strings.SetShellBack, BackToExplorer));
        shell.Children.Add(shellButtons);
        var files = FilesApp.IsInstalled;
        var filesToggle = Toggle(Strings.SetFiles, files ? Strings.SetFilesHint : Strings.SetFilesMissing, s.OpenFoldersInFiles,
            on => { UiSettings.Current.OpenFoldersInFiles = on; UiSettings.Save(); FilesApp.Enabled = on; }, top: 16);
        filesToggle.IsEnabled = files;
        shell.Children.Add(filesToggle);
        Section(Strings.SetShell, Card(shell), "\uE756");

        // ---- Clipboard history ----
        var clip = new StackPanel();
        clip.Children.Add(Toggle(Strings.SetClipboardOn, Strings.SetClipboardOnHint, s.ClipboardHistory,
            on => { UiSettings.Current.ClipboardHistory = on; UiSettings.Save(); }));
        clip.Children.Add(Label(Strings.SetClipboardDays, top: 14));
        clip.Children.Add(Choice(
            [(1, Strings.SetClipboardDay), (7, Strings.SetClipboardWeek), (30, Strings.SetClipboardMonth), (90, Strings.SetClipboard3Months),
             (365, Strings.SetClipboardYear), (0, Strings.SetClipboardForever)],
            UiSettings.ClipboardKeepChoices.Contains(s.ClipboardKeepDays) ? s.ClipboardKeepDays : 30,
            value => { UiSettings.Current.ClipboardKeepDays = value; UiSettings.Save(); ClipboardService.Current?.CleanUp(); }));
        clip.Children.Add(Toggle(Strings.SetClipboardImages, null, s.ClipboardImages,
            on => { UiSettings.Current.ClipboardImages = on; UiSettings.Save(); }, top: 10));
        clip.Children.Add(Toggle(Strings.SetClipboardScreenshots, Strings.SetClipboardScreenshotsHint, s.ClipboardScreenshotsFolder,
            on => { UiSettings.Current.ClipboardScreenshotsFolder = on; UiSettings.Save(); }, top: 12));
        clip.Children.Add(Toggle(Strings.SetClipboardWinV, Strings.SetClipboardWinVHint, s.ClipboardWinV,
            on => { UiSettings.Current.ClipboardWinV = on; UiSettings.Save(); }, top: 12));
        var clipButtons = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        clipButtons.Children.Add(PlainButton(Strings.SetClipboardOpen, () => app.ToggleClipboard()));
        clipButtons.Children.Add(PlainButton(Strings.SetClipboardClear, () => ClipboardService.Current?.ClearUnpinned()));
        clip.Children.Add(clipButtons);
        Section(Strings.SetClipboard, Card(clip), "\uE77F");

        var snip = new StackPanel();
        snip.Children.Add(Toggle(Strings.SetSnipOn, Strings.SetSnipOnHint, s.OwnSnip,
            on => { UiSettings.Current.OwnSnip = on; UiSettings.Save(); }));
        var snipButtons = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        snipButtons.Children.Add(PlainButton(Strings.SnipTitle, () => SnipWindow.Start()));
        snip.Children.Add(snipButtons);
        snip.Children.Add(Label(Strings.TrSection, top: 16));
        snip.Children.Add(new TranslationPackPanel());
        snip.Children.Add(Toggle(Strings.TrOnScreenSetting, Strings.TrOnScreenSettingHint, s.SnipTranslateOnScreen,
            on => { UiSettings.Current.SnipTranslateOnScreen = on; UiSettings.Save(); }, top: 10));
        Section(Strings.SetSnip, Card(snip), "\uE7C5");

        // ---- File search (the name index) ----
        var search = new StackPanel();
        var indexCount = new TextBlock { FontSize = 12, Foreground = _theme.SubtleText, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        void ShowCount() => indexCount.Text = FileIndexService.Index is { } ix
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.FsIndexed, ix.Count)
              + (FileIndexService.Scanning ? "  ·  " + string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.FsScanning, FileIndexService.ScanCount) : "")
            : FileIndexService.Scanning ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.FsScanningFirst, FileIndexService.ScanCount) : "";
        search.Children.Add(Toggle(Strings.SetFileIndexOn, Strings.SetFileIndexOnHint, s.FileIndex, on =>
        {
            UiSettings.Current.FileIndex = on;
            UiSettings.Save();
            if (on) FileIndexService.Start(); else FileIndexService.Stop();
            ShowCount();
        }));
        search.Children.Add(indexCount);
        ShowCount();
        void OnIndex() => Dispatcher.BeginInvoke(ShowCount, System.Windows.Threading.DispatcherPriority.Background);
        FileIndexService.Changed += OnIndex;
        Closed += (_, _) => FileIndexService.Changed -= OnIndex;

        search.Children.Add(Label(Strings.SetFileSearchKey, top: 14));
        var keyRow = new WrapPanel();
        var keyButton = new Button { Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), MinWidth = 140, FlowDirection = FlowDirection.LeftToRight };
        var keyNote = new TextBlock { FontSize = 12, Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        var recording = false;
        void ShowKey() => keyButton.Content = FileSearchWindow.KeyText(UiSettings.Current.FileSearchModifiers, UiSettings.Current.FileSearchKey);
        void SetKey(uint modifiers, uint key)
        {
            UiSettings.Current.FileSearchModifiers = modifiers;
            UiSettings.Current.FileSearchKey = key;
            UiSettings.Save();
            var ok = app.ApplyFileSearchKey();
            keyNote.Text = Strings.SetFileSearchKeyTaken;
            keyNote.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
            ShowKey();
        }
        ShowKey();
        keyButton.Click += (_, _) =>
        {
            recording = true;
            keyButton.Content = Strings.SetFileSearchKeyPress;
            keyButton.Focus();
        };
        keyButton.LostKeyboardFocus += (_, _) => { if (recording) { recording = false; ShowKey(); } };
        keyButton.PreviewKeyDown += (_, e) =>
        {
            if (!recording) return;
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape) { recording = false; ShowKey(); return; }
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
            uint modifiers = 0;
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) modifiers |= GlobalHotkey.Control;
            if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) modifiers |= GlobalHotkey.Alt;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) modifiers |= GlobalHotkey.Shift;
            if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) modifiers |= GlobalHotkey.Win;
            // A plain letter alone would be taken from every program: only F-keys may go without Ctrl/Alt/Win.
            if ((modifiers & ~GlobalHotkey.Shift) == 0 && key is not (>= Key.F1 and <= Key.F24)) return;
            recording = false;
            SetKey(modifiers, (uint)KeyInterop.VirtualKeyFromKey(key));
        };
        keyRow.Children.Add(keyButton);
        keyRow.Children.Add(PlainButton(Strings.SetFileSearchKeyClear, () => SetKey(0, 0)));
        search.Children.Add(keyRow);
        search.Children.Add(keyNote);
        search.Children.Add(Toggle(Strings.SetFsFoldersFirst, null, s.FileSearchFoldersFirst,
            on => { UiSettings.Current.FileSearchFoldersFirst = on; UiSettings.Save(); }, top: 14));
        search.Children.Add(Toggle(Strings.SetFsSkipHidden, null, s.FileSearchSkipHidden,
            on => { UiSettings.Current.FileSearchSkipHidden = on; UiSettings.Save(); }, top: 10));
        search.Children.Add(FolderList(Strings.SetFsExclude, () => UiSettings.Current.FileSearchExclude, FileIndexService.Rebuild));
        search.Children.Add(FolderList(Strings.SetFsOnly, () => UiSettings.Current.FileSearchOnly, null));
        var searchButtons = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        searchButtons.Children.Add(PlainButton(Strings.SetFileSearchOpen, () => FileSearchWindow.Open()));
        searchButtons.Children.Add(PlainButton(Strings.SetFileSearchRebuild, FileIndexService.Rebuild));
        search.Children.Add(searchButtons);
        Section(Strings.SetFileSearch, Card(search), "\uE721");

        // ---- Store apps that start with the computer ----
        var startup = new StackPanel();
        startup.Children.Add(Toggle(Strings.SetStartupStore, Strings.SetStartupStoreHint, s.StartStoreApps,
            on => { UiSettings.Current.StartStoreApps = on; UiSettings.Save(); }));
        if (!App.IsOnlyShell)
            startup.Children.Add(new TextBlock { Text = Strings.SetStartupOnlyShell, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        var startupList = new StackPanel { Margin = new Thickness(24, 12, 0, 0) };
        startupList.Children.Add(new TextBlock { Text = Strings.SetStartupLoading, Foreground = _theme.SubtleText });
        startup.Children.Add(startupList);
        Section(Strings.SetStartup, Card(startup), "\uE7E8");
        _ = FillStartupList(startupList);

        // ---- Backup ----
        var backup = new StackPanel();
        backup.Children.Add(new TextBlock { Text = Strings.SetBackupHint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        var backupButtons = new WrapPanel();
        backupButtons.Children.Add(PlainButton(Strings.SetBackupSave, () => Backup.Save(this)));
        backupButtons.Children.Add(PlainButton(Strings.SetBackupRestore, () => Backup.Restore(this)));
        backup.Children.Add(backupButtons);
        Section(Strings.SetBackup, Card(backup), "\uE895");

        // ---- About ----
        var about = new StackPanel();
        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        about.Children.Add(new TextBlock { Text = $"NewDesk {version.Split('+')[0]}", FontWeight = FontWeights.SemiBold });
        about.Children.Add(new TextBlock { Text = Strings.SetAboutHint, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12) });
        var buttons = new WrapPanel();
        buttons.Children.Add(PlainButton(Strings.SetOpenLogs, () => Open(Log.Directory)));
        buttons.Children.Add(PlainButton(Strings.RestoreButton, app.RestoreAndExit));
        about.Children.Add(buttons);
        Section(Strings.SetAbout, Card(about), "\uE946");
    }

    // ---- The taskbar's items ----

    private readonly StackPanel _itemRows = new() { Margin = new Thickness(0, 0, 0, 12) };

    internal static string ItemName(NewDesk.Core.BarItem item) => item switch
    {
        NewDesk.Core.BarItem.Start => Strings.ItemStart,
        NewDesk.Core.BarItem.Apps => Strings.ItemApps,
        NewDesk.Core.BarItem.TrayArrow => Strings.ItemTrayArrow,
        NewDesk.Core.BarItem.TrayIcons => Strings.ItemTrayIcons,
        NewDesk.Core.BarItem.Language => Strings.ItemLanguage,
        NewDesk.Core.BarItem.Network => Strings.ItemNetwork,
        NewDesk.Core.BarItem.Volume => Strings.ItemVolume,
        NewDesk.Core.BarItem.Battery => Strings.ItemBattery,
        NewDesk.Core.BarItem.Time => Strings.ItemTime,
        NewDesk.Core.BarItem.ControlCenter => Strings.ItemControlCenter,
        NewDesk.Core.BarItem.Settings => Strings.ItemSettings,
        NewDesk.Core.BarItem.Widgets => Strings.ItemWidgets,
        NewDesk.Core.BarItem.CustomText => Strings.ItemCustomText,
        NewDesk.Core.BarItem.Notifications => Strings.ItemNotifications,
        NewDesk.Core.BarItem.ShowDesktop => Strings.ItemShowDesktop,
        NewDesk.Core.BarItem.CloseAll => Strings.ItemCloseAll,
        NewDesk.Core.BarItem.FileSearch => Strings.FsTitle,
        _ => Strings.ItemDate,
    };

    private static bool IsMac => UiSettings.Current.Style == ShellStyle.Mac;

    private static string ZoneName(NewDesk.Core.BarZone zone) => zone switch
    {
        NewDesk.Core.BarZone.Main => IsMac ? Strings.SetZoneDock : Strings.SetZoneMain,
        NewDesk.Core.BarZone.TopLeft => Strings.SetZoneTopLeft,
        NewDesk.Core.BarZone.TopRight => Strings.SetZoneTopRight,
        NewDesk.Core.BarZone.TopCenter => Strings.SetZoneTopCenter,
        NewDesk.Core.BarZone.Start => Strings.SetZoneStart,
        _ => Strings.SetZoneCorner,
    };

    /// <summary>Saves the items' layout; the bars follow at once. Only the list is redrawn, not the window.</summary>
    private void SaveLayout(List<NewDesk.Core.BarSlot>? layout)
    {
        UiSettings.Current.SetLayout(layout);
        UiSettings.Save();
        BuildItemRows();
        if (_tickerBox is not null)
            _tickerBox.IsChecked = UiSettings.Current.Layout.Any(slot => slot.Item == NewDesk.Core.BarItem.Notifications && slot.Visible);
    }

    private void BuildItemRows()
    {
        _itemRows.Children.Clear();
        var layout = UiSettings.Current.Layout;
        foreach (var zone in NewDesk.Core.TaskbarLayout.Zones(IsMac))
        {
            _itemRows.Children.Add(Label(ZoneName(zone), top: _itemRows.Children.Count == 0 ? 0 : 12));
            var slots = NewDesk.Core.TaskbarLayout.InZone(layout, zone);
            for (var i = 0; i < slots.Count; i++)
                _itemRows.Children.Add(ItemRow(layout, slots[i], first: i == 0, last: i == slots.Count - 1));
        }
    }

    private UIElement ItemRow(List<NewDesk.Core.BarSlot> layout, NewDesk.Core.BarSlot slot, bool first, bool last)
    {
        var item = slot.Item;
        var fixedItem = item == NewDesk.Core.BarItem.Apps;
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), LastChildFill = true };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        buttons.Children.Add(IconButton("\uE70E", Strings.SetMoveUp, !first,
            () => SaveLayout(NewDesk.Core.TaskbarLayout.Move(layout, item, -1))));
        buttons.Children.Add(IconButton("\uE70D", Strings.SetMoveDown, !last,
            () => SaveLayout(NewDesk.Core.TaskbarLayout.Move(layout, item, +1))));
        // Three parts in every look: the button offers the other ones.
        Button? move = null;
        move = IconButton("\uE8AB", Strings.SetMoveToZone, !fixedItem, () =>
        {
            var menu = new ContextMenu { PlacementTarget = move, Placement = PlacementMode.Bottom };
            foreach (var zone in NewDesk.Core.TaskbarLayout.Zones(IsMac).Where(z => z != slot.Zone))
            {
                var target = zone;
                var entry = new MenuItem { Header = $"{Strings.SetMoveToZone}: {ZoneName(zone)}" };
                entry.Click += (_, _) => SaveLayout(NewDesk.Core.TaskbarLayout.MoveToZone(layout, item, target));
                menu.Items.Add(entry);
            }
            menu.IsOpen = true;
        });
        buttons.Children.Add(move);
        row.Children.Add(buttons);

        var box = new CheckBox
        {
            IsChecked = slot.Visible,
            IsEnabled = !fixedItem,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock { Text = ItemName(item), VerticalAlignment = VerticalAlignment.Center },
        };
        box.Click += (_, _) => SaveLayout(NewDesk.Core.TaskbarLayout.SetVisible(layout, item, box.IsChecked == true));
        row.Children.Add(box);
        return row;
    }

    private CheckBox? _tickerBox;

    /// <summary>
    /// The user's own text for the bar: shown or not (the text stays when it is turned off), typed in a box
    /// and saved a moment after typing stops, and kept lines to bring back with one click.
    /// </summary>
    private UIElement OwnTextEditor()
    {
        var panel = new StackPanel();
        bool Shown() => UiSettings.Current.Layout.Any(slot => slot.Item == NewDesk.Core.BarItem.CustomText && slot.Visible);
        void SetShown(bool on)
        {
            var layout = UiSettings.Current.Layout;
            if (layout.Any(slot => slot.Item == NewDesk.Core.BarItem.CustomText && slot.Visible != on))
                SaveLayout(NewDesk.Core.TaskbarLayout.SetVisible(layout, NewDesk.Core.BarItem.CustomText, on));
        }
        var show = (CheckBox)Toggle(Strings.SetOwnTextShow, null, Shown(), on => SetShown(on));
        panel.Children.Add(show);

        var box = new TextBox { Text = UiSettings.Current.TaskbarText ?? "", MaxLength = 120, Padding = new Thickness(6, 4, 6, 4), MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 300, Margin = new Thickness(0, 8, 0, 0) };
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var text = box.Text.Trim();
            if (text == (UiSettings.Current.TaskbarText ?? "")) return;
            UiSettings.Current.TaskbarText = text.Length == 0 ? null : text;
            // Typing text for the first time also shows the item (it starts hidden).
            if (text.Length > 0 && !Shown()) { show.IsChecked = true; SetShown(true); }
            else UiSettings.Save();
        };
        box.TextChanged += (_, _) => { timer.Stop(); timer.Start(); };
        box.LostKeyboardFocus += (_, _) => { if (timer.IsEnabled) { timer.Stop(); timer.Start(); } };
        var keep = PlainButton(Strings.SetOwnTextKeep, () => { });
        keep.Margin = new Thickness(8, 8, 0, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(box);
        row.Children.Add(keep);
        panel.Children.Add(row);

        var saved = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(saved);
        void Fill()
        {
            saved.Children.Clear();
            var texts = UiSettings.Current.SavedTexts;
            if (texts.Count == 0) return;
            saved.Children.Add(Label(Strings.SetOwnTextSaved));
            foreach (var text in texts.ToList())
            {
                var line = new DockPanel { Margin = new Thickness(0, 0, 0, 4), MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
                var use = PlainButton(Strings.SetOwnTextUse, () =>
                {
                    box.Text = text;
                    UiSettings.Current.TaskbarText = text;
                    if (!Shown()) { show.IsChecked = true; SetShown(true); }
                    else UiSettings.Save();
                });
                var remove = IconButton("\uE74D", Strings.SetOwnTextRemove, true, () =>
                {
                    UiSettings.Current.SavedTexts.Remove(text);
                    UiSettings.Save();
                    Fill();
                });
                DockPanel.SetDock(remove, Dock.Right);
                DockPanel.SetDock(use, Dock.Right);
                line.Children.Add(remove);
                line.Children.Add(use);
                line.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) });
                saved.Children.Add(line);
            }
        }
        keep.Click += (_, _) =>
        {
            var text = box.Text.Trim();
            if (text.Length == 0 || UiSettings.Current.SavedTexts.Contains(text)) return;
            UiSettings.Current.SavedTexts.Add(text);
            UiSettings.Save();
            Fill();
        };
        Fill();
        return panel;
    }

    /// <summary>A text box whose text is saved a moment after typing stops.</summary>
    private static UIElement DelayedTextBox(string? text, Action<string?> save)
    {
        var box = new TextBox { Text = text ?? "", MaxLength = 80, Padding = new Thickness(6, 4, 6, 4), MinWidth = 300, HorizontalAlignment = HorizontalAlignment.Left };
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var value = box.Text.Trim();
            save(value.Length == 0 ? null : value);
            UiSettings.Save();
        };
        box.TextChanged += (_, _) => { timer.Stop(); timer.Start(); };
        return box;
    }

    private Button IconButton(string glyph, string tip, bool enabled, Action click)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12 },
            ToolTip = tip,
            IsEnabled = enabled,
            Width = _theme.IsMaterial ? 32 : 34,
            Height = _theme.IsMaterial ? 32 : 30,
            Padding = new Thickness(0),
            Margin = new Thickness(4, 0, 0, 0),
        };
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>A row of choices of which one is picked (segmented buttons).</summary>
    private UIElement Choice<T>((T Value, string Text)[] options, T current, Action<T> choose)
    {
        var panel = new WrapPanel();
        var buttons = new List<ToggleButton>();
        foreach (var (value, text) in options)
        {
            var button = new ToggleButton
            {
                Content = text,
                IsChecked = EqualityComparer<T>.Default.Equals(value, current),
                MinWidth = 72,
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 6, 6),
            };
            button.Click += (_, _) =>
            {
                foreach (var other in buttons) other.IsChecked = other == button;
                choose(value);
            };
            buttons.Add(button);
            panel.Children.Add(button);
        }
        return panel;
    }

    private void SaveLook()
    {
        UiSettings.Save();
        // NewDesk rebuilds its windows, this one included (it comes back in the same place).
        Theme.Reload();
    }

    /// <summary>
    /// Android's buttons for this window: choices are pills (filled in the accent colour when chosen),
    /// other buttons are pills too, never rounded boxes.
    /// </summary>
    private void UseMaterialButtons()
    {
        static string Hex(Brush brush) => brush is SolidColorBrush b ? b.Color.ToString(CultureInfo.InvariantCulture) : "#808080";
        var xaml = $$"""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:local="clr-namespace:NewDesk.Shell;assembly=NewDesk.Shell">
                <Style x:Key="Pill" TargetType="ButtonBase">
                    <Setter Property="Foreground" Value="{{Hex(_theme.Text)}}" />
                    <Setter Property="Background" Value="{{Hex(_theme.TileOff)}}" />
                    <Setter Property="MinHeight" Value="32" />
                    <Setter Property="FocusVisualStyle" Value="{x:Null}" />
                    <Setter Property="Template">
                        <Setter.Value>
                            <ControlTemplate TargetType="ButtonBase">
                                <Grid>
                                    <Border x:Name="Bd" Background="{TemplateBinding Background}" local:Round.Pill="True" />
                                    <Border x:Name="Hover" Background="{{Hex(_theme.Hover)}}" local:Round.Pill="True" Visibility="Collapsed" />
                                    <ContentPresenter Margin="{TemplateBinding Padding}" HorizontalAlignment="Center" VerticalAlignment="Center" />
                                </Grid>
                                <ControlTemplate.Triggers>
                                    <Trigger Property="IsMouseOver" Value="True">
                                        <Setter TargetName="Hover" Property="Visibility" Value="Visible" />
                                    </Trigger>
                                    <Trigger Property="IsEnabled" Value="False">
                                        <Setter Property="Opacity" Value="0.45" />
                                    </Trigger>
                                    <Trigger Property="ToggleButton.IsChecked" Value="True">
                                        <Setter TargetName="Bd" Property="Background" Value="{{Hex(_theme.Accent)}}" />
                                        <Setter Property="Foreground" Value="{{Hex(_theme.OnAccent)}}" />
                                    </Trigger>
                                </ControlTemplate.Triggers>
                            </ControlTemplate>
                        </Setter.Value>
                    </Setter>
                </Style>
                <Style TargetType="ToggleButton" BasedOn="{StaticResource Pill}" />
                <Style TargetType="Button" BasedOn="{StaticResource Pill}" />
            </ResourceDictionary>
            """;
        try
        {
            Resources.MergedDictionaries.Add((ResourceDictionary)System.Windows.Markup.XamlReader.Parse(xaml));
        }
        catch (Exception ex) when (ex is System.Windows.Markup.XamlParseException or InvalidOperationException)
        {
            Log.Write($"Settings: Material buttons failed, using the standard ones: {ex.Message}");
        }
    }

    // ---- Building blocks ----

    /// <summary>The settings' topics (all but the looks, which stay at the top), each a tab at the side.</summary>
    private readonly List<(string Title, string Glyph, UIElement Page)> _sections = [];

    /// <summary>The tab that was open, so it stays open when the window is made again (after a change of look).</summary>
    private static string? _lastSection;

    private void Section(string title, UIElement content, string glyph = "\uE713")
    {
        var heading = new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 0, 0, 8) };
        var page = new StackPanel { Margin = new Thickness(0, 0, 4, 24) };
        page.Children.Add(heading);
        page.Children.Add(content);
        _sections.Add((title, glyph, page));
    }

    private Action<int>? _showTab;

    /// <summary>How many tabs the side list has (for the screenshots).</summary>
    internal int TabCount => _sections.Count;

    /// <summary>Opens one of the side tabs (for the screenshots).</summary>
    internal void ShowTab(int index) => _showTab?.Invoke(index);

    internal void ShowTab(string title)
    {
        if (_sections.FindIndex(x => x.Title == title) is var at and >= 0) _showTab?.Invoke(at);
    }

    /// <summary>The looks at the top; under them the topics as tabs at the side, the chosen one beside them.</summary>
    private UIElement Compose()
    {
        var nav = new StackPanel();
        var host = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
        Wheel.ScrollGently(host);
        var entries = new List<Border>();
        void Show(int index)
        {
            host.Content = _sections[index].Page;
            host.ScrollToTop();
            _lastSection = _sections[index].Title;
            for (var i = 0; i < entries.Count; i++)
            {
                entries[i].Background = i == index ? _theme.Hover : Brushes.Transparent;
                ((StackPanel)entries[i].Child).Children[0].SetValue(TextBlock.ForegroundProperty, i == index ? _theme.Accent : _theme.Text);
            }
        }
        for (var i = 0; i < _sections.Count; i++)
        {
            var (title, glyph, _) = _sections[i];
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
            row.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var entry = new Border
            {
                Child = row, Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 2), Cursor = Cursors.Hand,
                CornerRadius = new CornerRadius(_theme.IsMaterial ? 20 : 6), Background = Brushes.Transparent,
            };
            var index = i;
            entry.MouseLeftButtonUp += (_, _) => Show(index);
            entries.Add(entry);
            nav.Children.Add(entry);
        }
        var grid = new Grid { Margin = new Thickness(28, 4, 20, 16) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var navScroll = new ScrollViewer { Content = nav, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        grid.Children.Add(navScroll);
        Grid.SetColumn(host, 2);
        grid.Children.Add(host);
        _showTab = Show;
        var start = Math.Max(0, _sections.FindIndex(x => x.Title == _lastSection));
        if (_sections.Count > 0) Show(start);

        var root = new DockPanel();
        DockPanel.SetDock(_page, Dock.Top);
        root.Children.Add(_page);
        root.Children.Add(grid);
        return root;
    }

    private Border Card(UIElement child) => new()
    {
        Background = _theme.Card,
        BorderBrush = _theme.MenuBorder,
        BorderThickness = new Thickness(1),
        CornerRadius = _theme.CardRadius,
        Padding = new Thickness(18, 14, 18, 16),
        Child = child,
    };

    private TextBlock Label(string text, double top = 0) =>
        new() { Text = text, Foreground = _theme.SubtleText, FontSize = 12, Margin = new Thickness(0, top, 0, 6) };

    /// <summary>A style choice with a small drawing of how it looks.</summary>
    private UIElement StyleCard(ShellStyle style, string title, string hint, bool selected, bool enabled)
    {
        var content = new StackPanel();
        // The picture shrinks with the card when the window is narrow (it was cut off before).
        content.Children.Add(new Viewbox { Child = Preview(style), Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly });
        content.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock { Text = hint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap });
        var card = new Border
        {
            Margin = new Thickness(6),
            Padding = new Thickness(12),
            CornerRadius = _theme.CardRadius,
            Background = _theme.Card,
            BorderThickness = new Thickness(selected ? 2 : 1),
            BorderBrush = selected ? _theme.Accent : _theme.MenuBorder,
            Child = content,
            Opacity = enabled ? 1 : 0.55,
            Cursor = enabled ? Cursors.Hand : Cursors.Arrow,
        };
        if (enabled && !selected)
        {
            card.MouseEnter += (_, _) => card.BorderBrush = _theme.Accent;
            card.MouseLeave += (_, _) => card.BorderBrush = _theme.MenuBorder;
            card.MouseLeftButtonUp += (_, _) => { UiSettings.Current.Style = style; SaveLook(); };
        }
        return card;
    }

    /// <summary>A tiny picture of the style: wallpaper, bar, and its Start.</summary>
    private static UIElement Preview(ShellStyle style)
    {
        var dark = Color.FromRgb(0x20, 0x20, 0x20);
        var canvas = new Canvas { Width = 196, Height = 112, ClipToBounds = true, FlowDirection = FlowDirection.LeftToRight };
        var wall = new LinearGradientBrush(Color.FromRgb(0x5B, 0x8D, 0xEF), Color.FromRgb(0xA7, 0x7B, 0xE8), 45);
        canvas.Children.Add(new Rectangle { Width = 196, Height = 112, RadiusX = 6, RadiusY = 6, Fill = wall });
        void Box(double x, double y, double w, double h, Brush fill, double r) =>
            canvas.Children.Add(Positioned(new Rectangle { Width = w, Height = h, RadiusX = r, RadiusY = r, Fill = fill }, x, y));
        void Dot(double x, double y, double d, Brush fill) =>
            canvas.Children.Add(Positioned(new Ellipse { Width = d, Height = d, Fill = fill }, x, y));
        var white = new SolidColorBrush(Color.FromArgb(0xF0, 0xF8, 0xF8, 0xF8));
        var icon = new SolidColorBrush(Color.FromRgb(0x5B, 0x8D, 0xEF));
        switch (style)
        {
            case ShellStyle.Windows11:
                Box(48, 14, 100, 76, white, 4);                        // Start
                Box(56, 22, 84, 8, new SolidColorBrush(Color.FromRgb(0xE4, 0xE4, 0xE4)), 4); // search
                for (var i = 0; i < 6; i++) Box(58 + i * 13.5, 38, 8, 8, icon, 2);
                for (var i = 0; i < 6; i++) Box(58 + i * 13.5, 54, 8, 8, icon, 2);
                Box(0, 98, 196, 14, white, 0);                          // bar
                for (var i = 0; i < 5; i++) Box(72 + i * 11, 101, 8, 8, i == 0 ? icon : new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)), 2);
                break;
            case ShellStyle.Material:
                Box(54, 6, 88, 88, white, 12);                          // drawer
                Box(62, 13, 72, 10, new SolidColorBrush(Color.FromRgb(0xE3, 0xDE, 0xF0)), 5); // search pill
                for (var row = 0; row < 4; row++)
                    for (var col = 0; col < 5; col++)
                        Dot(64 + col * 14, 30 + row * 15, 9, new SolidColorBrush(Color.FromRgb(0x67, 0x50, 0xA4)));
                Box(0, 98, 196, 14, new SolidColorBrush(Color.FromArgb(0xF0, 0xF3, 0xEE, 0xFA)), 0);
                Dot(70, 100, 10, new SolidColorBrush(Color.FromRgb(0xE3, 0xDE, 0xF0)));
                for (var i = 0; i < 4; i++) Dot(86 + i * 12, 100.5, 9, new SolidColorBrush(Color.FromRgb(0x67, 0x50, 0xA4)));
                Box(156, 100, 34, 10, new SolidColorBrush(Color.FromRgb(0xE3, 0xDE, 0xF0)), 5);
                break;
            default:
                var glass = new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF));
                var ink = new SolidColorBrush(Color.FromArgb(0xD0, dark.R, dark.G, dark.B));
                Box(0, 0, 196, 10, glass, 0);                            // top bar
                for (var i = 0; i < 4; i++) Box(5 + i * 9, 3, 5, 4, ink, 1);   // NewDesk's menu and status, left
                Box(160, 3, 31, 4, ink, 2);                              // date and time, right
                Box(30, 60, 136, 28, new SolidColorBrush(Color.FromArgb(0xE8, 0xF8, 0xF8, 0xF8)), 8); // apps
                for (var i = 0; i < 6; i++) Box(40 + i * 20, 68, 12, 12, icon, 3.5);
                Box(52, 93, 92, 15, glass, 6);                           // dock
                for (var i = 0; i < 6; i++) Box(57 + i * 14, 95.5, 10, 10, i == 0 ? icon : new SolidColorBrush(Color.FromRgb(0xF2, 0x9B, 0x52)), 3);
                break;
        }
        return canvas;
    }

    private static UIElement Positioned(UIElement e, double x, double y)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        return e;
    }

    private UIElement Segment(string text, bool selected, Action choose)
    {
        var button = new ToggleButton
        {
            Content = text,
            IsChecked = selected,
            MinWidth = 96,
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 6, 0),
        };
        button.Click += (_, _) => { if (!selected) choose(); else button.IsChecked = true; };
        return button;
    }

    /// <summary>A round colour choice; the first one (null) is Windows' own accent colour.</summary>
    private UIElement Swatch(string? hex, bool selected)
    {
        var color = Theme.ParseColor(hex);
        Brush fill = color is { } c ? new SolidColorBrush(c) : new SolidColorBrush(SafeWindowsAccent());
        var dot = new Grid { Width = 36, Height = 36, Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand, ToolTip = hex is null ? Strings.SetAccentWindows : hex };
        dot.Children.Add(new Ellipse { Fill = fill, Stroke = selected ? _theme.Text : _theme.MenuBorder, StrokeThickness = selected ? 3 : 1 });
        if (hex is null)
            dot.Children.Add(new TextBlock
            {
                Text = "\uE895", // Windows' "sync" glyph: follows Windows
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 14,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        else if (selected)
            dot.Children.Add(new TextBlock
            {
                Text = "\uE73E", // check mark
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 14,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        if (!selected)
            dot.MouseLeftButtonUp += (_, _) => { UiSettings.Current.Accent = hex; SaveLook(); };
        return dot;
    }

    private static Color SafeWindowsAccent()
    {
        try { return SystemColors.AccentColor; }
        catch { return Color.FromRgb(0x00, 0x67, 0xC0); }
    }

    /// <summary>The Store apps with a startup task, each with its own on/off (read in the background).</summary>
    private async Task FillStartupList(StackPanel list)
    {
        List<StoreStartupEntry> entries;
        try { entries = await Task.Run(StoreStartupApps.Find); }
        catch (Exception ex)
        {
            Log.Write($"Settings: Store startup apps could not be read: {ex.Message}");
            entries = [];
        }
        list.Children.Clear();
        if (entries.Count == 0)
        {
            list.Children.Add(new TextBlock { Text = Strings.SetStartupNone, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap });
            return;
        }
        foreach (var entry in entries)
        {
            var hint = entry.ByPolicy ? Strings.SetStartupPolicy : entry.OnInWindows ? Strings.SetStartupWindowsOn : Strings.SetStartupWindowsOff;
            var toggle = Toggle(entry.Name, hint, entry.WillStart, on =>
            {
                // Back to "as Windows says" when the choice matches it, so a later change in Windows counts again.
                if (on == entry.OnInWindows) UiSettings.Current.StoreStartup.Remove(entry.Task.Key);
                else UiSettings.Current.StoreStartup[entry.Task.Key] = on;
                UiSettings.Save();
            }, top: 8);
            toggle.IsEnabled = !entry.ByPolicy;
            list.Children.Add(toggle);
        }
    }

    /// <summary>The next time the settings open, they open at this tab.</summary>
    internal static void OpenNextAt(string title) => _lastSection = title;

    private UIElement Toggle(string text, string? hint, bool on, Action<bool> changed, double top = 0)
    {
        var box = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, top, 0, 0) };
        var label = new StackPanel();
        label.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        if (hint is not null)
            label.Children.Add(new TextBlock { Text = hint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap });
        box.Content = label;
        box.Click += (_, _) => changed(box.IsChecked == true);
        return box;
    }

    /// <summary>Shows the settings again, with what changed.</summary>
    private void Rebuild()
    {
        var (left, top) = (Left, Top);
        Close();
        var app = (App)Application.Current;
        app.OpenSettings();
        if (app.Windows.OfType<SettingsWindow>().FirstOrDefault(w => w != this) is { } again)
        {
            again.WindowStartupLocation = WindowStartupLocation.Manual;
            again.Left = left;
            again.Top = top;
        }
    }

    private void MakeShell()
    {
        if (MessageBox.Show(this, Strings.SetShellConfirm, Strings.AppName, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var error = ShellRegistry.Install(System.IO.Path.Combine(AppContext.BaseDirectory, Names.WatchdogExe));
        if (error is not null)
        {
            MessageBox.Show(this, Strings.SetShellFailed + error, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show(this, Strings.SetShellSignOut, Strings.AppName, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            Power.SignOut();
        else Rebuild();
    }

    private void BackToExplorer()
    {
        if (App.IsOnlyShell)
        {
            if (MessageBox.Show(this, Strings.SetShellBackConfirm, Strings.AppName, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            ((App)Application.Current).BackToExplorerForGood();
            return;
        }
        if (!ShellRegistry.Uninstall("user chose Explorer in settings"))
            MessageBox.Show(this, Strings.ShellUninstallFailed, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
        else MessageBox.Show(this, Strings.SetShellBackDone, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Information);
        Rebuild();
    }

    /// <summary>The launch groups: run, change, pin to the bar or delete each, and make a new one.</summary>
    private UIElement LaunchGroupList()
    {
        var panel = new StackPanel();
        void Edit(NewDesk.Core.LaunchGroup group)
        {
            new LaunchGroupWindow(group) { Owner = this }.ShowDialog();
            Fill();
        }
        void Fill()
        {
            panel.Children.Clear();
            panel.Children.Add(new TextBlock { Text = Strings.LgHint, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
            foreach (var group in LaunchGroups.All)
            {
                var pinned = LaunchGroups.IsPinned(group);
                var pin = NewDesk.Core.LaunchGroupList.PinFor(group);
                var buttons = new WrapPanel
                {
                    Margin = new Thickness(46, 6, 0, 0),
                    Children =
                    {
                        PlainButton(Strings.LgRun, () => LaunchGroups.Run(group)),
                        PlainButton(Strings.LgEdit, () => Edit(group)),
                        PlainButton(pinned ? Strings.LgUnpin : Strings.LgPin, () => { if (pinned) PinService.Unpin(pin); else PinService.Pin(pin); Fill(); }),
                        PlainButton(Strings.LgDelete, () =>
                        {
                            var question = string.Format(CultureInfo.CurrentCulture, Strings.LgDeleteConfirm, group.Name);
                            if (MessageBox.Show(this, question, Strings.AppName, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No,
                                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) != MessageBoxResult.Yes) return;
                            LaunchGroups.Remove(group);
                            Fill();
                        }),
                    },
                };
                panel.Children.Add(new StackPanel
                {
                    Margin = new Thickness(0, 0, 0, 16),
                    Children =
                    {
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Children =
                            {
                                new Image { Source = LaunchGroups.IconOf(group), Width = 36, Height = 36, Margin = new Thickness(0, 0, 10, 0) },
                                new StackPanel
                                {
                                    VerticalAlignment = VerticalAlignment.Center,
                                    Children =
                                    {
                                        new TextBlock { Text = group.Name, FontWeight = FontWeights.SemiBold },
                                        new TextBlock
                                        {
                                            Text = group.Items.Count switch
                                            {
                                                0 => Strings.LgCountNone,
                                                1 => Strings.LgCountOne,
                                                var n => string.Format(CultureInfo.CurrentCulture, Strings.LgCount, n),
                                            },
                                            FontSize = 12, Foreground = _theme.SubtleText,
                                        },
                                    },
                                },
                            },
                        },
                        buttons,
                    },
                });
            }
            var add = PlainButton(Strings.LgNew, () =>
            {
                if (InputDialog.Ask(Strings.LgNew, Strings.LgNewPrompt, "") is not { } name || string.IsNullOrWhiteSpace(name)) return;
                var group = LaunchGroups.Add(name.Trim());
                Fill();
                Edit(group);
            });
            add.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(add);
        }
        Fill();
        return panel;
    }

    /// <summary>Automatic dark mode: off, from sunset, or between two hours the user types.</summary>
    private UIElement AutoDarkChoice()
    {
        var panel = new StackPanel();
        var details = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        TextBlock Hint(string text) => new() { Text = text, FontSize = 12, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        StackPanel TimeBox(string label, Func<string> read, Action<string> save)
        {
            var box = new TextBox { Text = read(), Width = 70, MaxLength = 5, Padding = new Thickness(6, 4, 6, 4), FlowDirection = FlowDirection.LeftToRight, TextAlignment = TextAlignment.Center };
            var wrong = new TextBlock { Text = Strings.SetAutoDarkBadTime, FontSize = 12, Foreground = _theme.SubtleText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
            void Take()
            {
                var time = NewDesk.Core.DarkSchedule.ParseTime(box.Text);
                wrong.Visibility = time is null ? Visibility.Visible : Visibility.Collapsed;
                if (time is null) return;
                var text = time.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
                box.Text = text;
                if (text == read()) return;
                save(text);
                AutoDark.ChoiceChanged();
            }
            // Taken when leaving the box or on Enter: half a time ("1" on the way to "19:00") must not switch anything.
            box.LostKeyboardFocus += (_, _) => Take();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Take(); e.Handled = true; } };
            return new StackPanel
            {
                Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6),
                Children = { new TextBlock { Text = label, MinWidth = 80, VerticalAlignment = VerticalAlignment.Center }, box, wrong },
            };
        }
        void Fill()
        {
            details.Children.Clear();
            var mode = UiSettings.Current.AutoDark;
            if (mode == NewDesk.Core.AutoDarkMode.Hours)
            {
                details.Children.Add(TimeBox(Strings.SetAutoDarkFrom, () => UiSettings.Current.AutoDarkFrom, v => UiSettings.Current.AutoDarkFrom = v));
                details.Children.Add(TimeBox(Strings.SetAutoDarkTo, () => UiSettings.Current.AutoDarkTo, v => UiSettings.Current.AutoDarkTo = v));
            }
            if (mode == NewDesk.Core.AutoDarkMode.Sunset && AutoDark.Sun() is { } sun)
                details.Children.Add(Hint(string.Format(CultureInfo.CurrentCulture, Strings.SetAutoDarkSun, OnlineFeeds.Location.Name,
                    sun.Sunrise.ToString("t", CultureInfo.CurrentCulture), sun.Sunset.ToString("t", CultureInfo.CurrentCulture))));
            if (mode != NewDesk.Core.AutoDarkMode.Off) details.Children.Add(Hint(Strings.SetAutoDarkHint));
        }
        Fill();
        panel.Children.Add(Choice(
            [(NewDesk.Core.AutoDarkMode.Off, Strings.SetAutoDarkOff), (NewDesk.Core.AutoDarkMode.Sunset, Strings.SetAutoDarkSunset), (NewDesk.Core.AutoDarkMode.Hours, Strings.SetAutoDarkHours)],
            UiSettings.Current.AutoDark, value => { UiSettings.Current.AutoDark = value; Fill(); AutoDark.ChoiceChanged(); }));
        panel.Children.Add(details);
        return panel;
    }

    /// <summary>A list of folders the user picks (add with Windows' folder box, remove with a button).</summary>
    private UIElement FolderList(string title, Func<List<string>> list, Action? changed)
    {
        var panel = new StackPanel();
        void Fill()
        {
            panel.Children.Clear();
            panel.Children.Add(Label(title, top: 16));
            foreach (var folder in list().ToList())
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var remove = new Button { Content = Strings.SetFsRemove, Padding = new Thickness(10, 2, 10, 2) };
                remove.Click += (_, _) => { list().Remove(folder); UiSettings.Save(); changed?.Invoke(); Fill(); };
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                row.Children.Add(new TextBlock { Text = folder, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FlowDirection = FlowDirection.LeftToRight, TextAlignment = TextAlignment.Right });
                panel.Children.Add(row);
            }
            var add = PlainButton(Strings.SetFsAddFolder, () =>
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { Multiselect = true };
                if (dialog.ShowDialog(this) != true) return;
                foreach (var folder in dialog.FolderNames)
                    if (!list().Contains(folder, StringComparer.OrdinalIgnoreCase)) list().Add(folder);
                UiSettings.Save();
                changed?.Invoke();
                Fill();
            });
            add.HorizontalAlignment = HorizontalAlignment.Left;
            add.Margin = new Thickness(0, 4, 0, 0);
            panel.Children.Add(add);
        }
        Fill();
        return panel;
    }

    private static Button PlainButton(string text, Action click)
    {
        var button = new Button { Content = text, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
        button.Click += (_, _) => click();
        return button;
    }

    private static void Open(string target)
    {
        Launcher.Open(target);
    }
}
