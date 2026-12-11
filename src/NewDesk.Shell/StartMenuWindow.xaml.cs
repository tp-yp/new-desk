using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>A heading inside the search results ("Apps", "Files and folders").</summary>
public sealed record ResultHeader(string Text);

/// <summary>
/// "Did you mean …": the search text read as if typed with the other keyboard language. Choosing it
/// puts that text in the box and switches the keyboard to that language.
/// </summary>
public sealed record LayoutSuggestion(string Text)
{
    public string Label => string.Format(CultureInfo.CurrentCulture, Strings.StartLayoutSuggestion, Text);
}

/// <summary>The last search result: the same search in File Explorer.</summary>
public sealed record ExplorerSearchItem(string Text)
{
    public string Label => string.Format(CultureInfo.CurrentCulture, Strings.StartSearchExplorer, Text);
}

/// <summary>Sizes in the Material app drawer, from the user's choices (icon size, columns, names shown).</summary>
public sealed record DrawerMetrics(double IconSize, int Columns, bool Labels)
{
    /// <summary>The hover circle around an icon: a little larger than the icon.</summary>
    public double HaloSize => IconSize + 10;

    /// <summary>The hover highlight: a circle (Android), a rounded square around the rounded-square icon (Mac).</summary>
    public CornerRadius HaloRadius => new(Theme.Current.IsMac ? Math.Round(IconSize * 0.22) + 5 : HaloSize / 2);
    /// <summary>A folder's plate: round (Android), or a rounded square like the Mac look's icons.</summary>
    public CornerRadius PlateRadius => new(Theme.Current.IsMac ? Math.Round(IconSize * 0.22) : IconSize / 2);
    public double TileWidth => Labels ? Math.Max(IconSize + 30, 64 + IconSize * 0.5) : IconSize + 24;
    public double TileHeight => 6 + HaloSize + (Labels ? 22 : 0) + 8;
    public double LabelWidth => TileWidth - 8;
    public double MiniIconSize => Math.Round(IconSize * 0.34);
    public Visibility LabelVisibility => Labels ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Windows' look: its pinned grid uses the same choices, with smaller icons (52 there is 32 here, as Windows has).</summary>
    public double WinIconSize => Math.Max(18, Math.Round(IconSize * 0.62));
    public double WinTileWidth => Labels ? Math.Max(88, WinIconSize + 52) : WinIconSize + 36;
    public double WinTileHeight => WinIconSize + 20 + (Labels ? 36 : 0);
    public double WinFolderSize => WinIconSize + 8;
    public double WinFolderMini => Math.Round((WinIconSize + 8 - 8) / 2 - 2);

    public static DrawerMetrics FromSettings()
    {
        var s = UiSettings.Current;
        return new DrawerMetrics(s.DrawerIconSizeValid, s.DrawerColumnsValid, s.DrawerLabels);
    }
}

/// <summary>
/// NewDesk's Start menu: pinned programs, all programs, search, and the power and account buttons.
/// One window serves every monitor; it opens above the taskbar it was called from, and closes as
/// soon as it loses focus, like Windows' Start.
/// </summary>
public partial class StartMenuWindow : Window
{
    private const double Gap = 12;
    /// <summary>Material: as wide as the drawer's columns (the user chooses how many, and the icon size).</summary>
    private double MenuWidth => Look.UsesDrawer ? Math.Max(440, Drawer.Columns * Drawer.TileWidth + 2 * 20 + 2 + 20)
        : Math.Max(560, Drawer.Columns * Drawer.WinTileWidth + 32 + 20 + 12 + 40);

    public static readonly DependencyProperty DrawerProperty =
        DependencyProperty.Register(nameof(Drawer), typeof(DrawerMetrics), typeof(StartMenuWindow), new PropertyMetadata(DrawerMetrics.FromSettings()));

    /// <summary>Sizes of the Material drawer's tiles (bound from the templates).</summary>
    public DrawerMetrics Drawer
    {
        get => (DrawerMetrics)GetValue(DrawerProperty);
        set => SetValue(DrawerProperty, value);
    }
    private double MenuHeight => Look.UsesDrawer ? 740 : 730;

    private readonly AppCatalog _catalog;
    private readonly DispatcherTimer _searchDelay;
    private CancellationTokenSource? _fileSearch;
    private nint _handle;
    private DateTime _hiddenAt;

    public Brush TextBrush { get; }
    public Brush SubtleBrush { get; }
    public Brush HoverBrush { get; }
    /// <summary>The chosen row in "All apps" and the search results: a little stronger than the hover.</summary>
    public Brush SelectedBrush { get; }
    public Brush FooterBrush { get; }
    public Brush BorderLineBrush { get; }
    public Brush MenuBrush { get; }
    public Brush FolderBrush { get; }
    public Brush AccentBrush { get; }
    public Brush AccentSoftBrush { get; }
    public Brush ChipBrush { get; }
    /// <summary>The round plate of a folder in the Material drawer.</summary>
    public Brush FolderPlateBrush { get; }
    public ShellTheme Look { get; }

    private PinFolderItem? _openFolder;
    private Point _pressAt;
    private object? _pressed;

    internal StartMenuWindow(AppCatalog catalog)
    {
        _catalog = catalog;
        var theme = Look = Theme.Current;
        TextBrush = theme.Text;
        SubtleBrush = theme.SubtleText;
        HoverBrush = theme.Hover;
        SelectedBrush = theme.Hover is SolidColorBrush { Color: var hover }
            ? Frozen(Color.FromArgb((byte)Math.Min(255, hover.A * 1.5), hover.R, hover.G, hover.B))
            : theme.Hover;
        FooterBrush = theme.MenuFooter;
        BorderLineBrush = theme.MenuBorder;
        MenuBrush = theme.SolidMenu;
        FolderBrush = theme.Hover;
        AccentBrush = theme.Accent;
        AccentSoftBrush = theme.AccentSoft;
        ChipBrush = theme.Chip;
        FolderPlateBrush = theme.TileOff;
        Drawer = DrawerMetrics.FromSettings();

        InitializeComponent();

        Background = theme.MenuBackground;
        Foreground = TextBrush;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        WindowLook.Prepare(this);
        ApplyStyle(theme);
        var rtl = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft;
        FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        SearchHint.Text = Strings.StartSearchHint;
        PinnedTitle.Text = Strings.StartPinned;
        AllAppsTitle.Text = Strings.StartAllApps;
        PinnedEmpty.Text = Strings.StartLoading;
        NothingFound.Text = Strings.StartNothingFound;
        UserName.Text = Popups.UserDisplayName();
        SettingsButton.ToolTip = DrawerSettingsButton.ToolTip = Strings.StartSettings;
        PowerButton.ToolTip = DrawerPowerButton.ToolTip = Strings.StartPower;
        NewDeskSettingsButton.ToolTip = DrawerNewDeskButton.ToolTip = Strings.NewDeskSettings;

        PinnedList.ItemsSource = catalog.Pinned;
        RecentList.ItemsSource = catalog.Recent;
        RecentTitle.Text = Strings.StartRecent;
        catalog.Recent.CollectionChanged += (_, _) => UpdateRecentVisible();
        UpdateRecentVisible();
        var view = (CollectionViewSource)Resources["AllAppsView"];
        view.Source = catalog.All;
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(AppItem.Group)));
        catalog.Pinned.CollectionChanged += (_, _) => { UpdatePinnedEmpty(); UpdateSuggested(); };
        DrawerList.ItemsSource = catalog.Drawer;
        UpdateSuggested();
        UiSettings.Changed += OnSettingsChanged;
        catalog.Loaded += UpdatePinnedEmpty;

        _searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _searchDelay.Tick += (_, _) => { _searchDelay.Stop(); RunSearch(); };

        Wheel.ScrollGently(PinnedPage);
        Deactivated += (_, _) => HideMenu(fromDeactivate: true);
        PreviewKeyDown += OnWindowKeyDown;
        TextInput += OnWindowTextInput;
    }

    /// <summary>Must not really close: the window is reused. Closing only happens when NewDesk exits.</summary>
    public bool AllowClose { get; set; }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            HideMenu(fromDeactivate: false);
        }
        else UiSettings.Changed -= OnSettingsChanged;
        base.OnClosing(e);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        WindowLook.Apply(this, _handle, Look.SolidMenu);
    }

    /// <summary>
    /// The Material look: the window is Android's app drawer, a tall rounded sheet with a search pill,
    /// the pinned apps as suggestions, and every app in a grid (no separate "All apps" page).
    /// </summary>
    private void ApplyStyle(ShellTheme theme)
    {
        Root.CornerRadius = theme.PanelRadius;
        if (theme.RoundedByWpf)
        {
            Root.Background = theme.MenuBackground;
            WindowLook.ClipToRadius(RootGrid, theme.PanelRadius.TopLeft - 1);
        }
        if (!theme.UsesDrawer)
        {
            if (UiSettings.Current.StartAllAppsGrid) AllAppsAsGrid();
            return;
        }
        // Android: a tall search pill. Mac: a search field like the Mac's search, a rounded box.
        SearchRow.Margin = theme.IsMac ? new Thickness(20, 20, 20, 8) : new Thickness(24, 24, 24, 8);
        SearchPill.Height = theme.IsMac ? 44 : 52;
        SearchPill.BorderThickness = new Thickness(0);
        SearchGlyph.FontSize = 16;
        SearchGlyph.Margin = new Thickness(theme.IsMac ? 14 : 20, 0, 0, 0);
        SearchGlyph.Foreground = TextBrush;
        SearchHint.Margin = new Thickness(theme.IsMac ? 42 : 50, 0, 0, 0);
        SearchBox.Margin = new Thickness(theme.IsMac ? 40 : 48, 0, 20, 0);
        SearchBox.FontSize = 15;
        SearchHint.FontSize = 15;
        DrawerActions.Visibility = Visibility.Visible;
        Footer.Visibility = Visibility.Collapsed;
        ((Grid)Root.Child).RowDefinitions[2].Height = new GridLength(0);
    }

    /// <summary>
    /// Windows 11 look with "All apps as a grid": the drawer's grid (its order, folders and dragging)
    /// takes the list's place under the recent files.
    /// </summary>
    private void AllAppsAsGrid()
    {
        if (DrawerList.Parent is not Grid host || AllAppsList.Parent is not Panel page) return;
        DrawerScroll.Content = null;
        host.HorizontalAlignment = HorizontalAlignment.Center;
        host.Margin = new Thickness(0, 8, 0, 0);
        // The same tiles and grid as the pinned programs above (Windows' look: square highlight, its icon sizes),
        // not the Android drawer's round ones.
        DrawerList.Resources.Clear();
        foreach (var key in PinnedList.Resources.Keys) DrawerList.Resources[key] = PinnedList.Resources[key];
        DrawerList.ItemsPanel = PinnedList.ItemsPanel;
        page.Children.Insert(page.Children.IndexOf(AllAppsList), host);
        AllAppsList.Visibility = Visibility.Collapsed;
    }

    /// <summary>The page the menu opens on: pinned apps (Windows 11) or the app drawer (Material).</summary>
    private FrameworkElement Home => Look.UsesDrawer ? DrawerPage : PinnedPage;

    private void UpdateSuggested()
    {
        if (!Look.UsesDrawer) return;
        // The pinned programs and folders, as many as fit in one row of the drawer.
        var apps = _catalog.Pinned.Take(Drawer.Columns).ToList();
        SuggestedList.ItemsSource = apps;
        SuggestedList.Visibility = DrawerDivider.Visibility = apps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The user changed the drawer's grid in settings: the tiles and the menu's width follow.</summary>
    private void OnSettingsChanged()
    {
        var metrics = DrawerMetrics.FromSettings();
        if (metrics == Drawer) return;
        Drawer = metrics;
        UpdateSuggested();
        if (IsVisible && _barHandle != 0) PlaceAbove(_barHandle);
    }

    private nint _barHandle;

    private void OnDrawerWheel(object sender, MouseWheelEventArgs e)
    {
        DrawerScroll.ScrollToVerticalOffset(DrawerScroll.VerticalOffset - e.Delta * 60.0 / 120);
        e.Handled = true;
    }

    private void OnNewDeskSettingsClick(object sender, RoutedEventArgs e)
    {
        HideMenu(fromDeactivate: false);
        ((App)Application.Current).OpenSettings();
    }

    private void UpdateRecentVisible() =>
        RecentTitle.Visibility = RecentList.Visibility = _catalog.Recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    private void UpdatePinnedEmpty()
    {
        PinnedEmpty.Text = _catalog.IsLoaded ? Strings.StartNoPins + " " + Strings.StartDragHint : Strings.StartLoading;
        PinnedEmpty.Visibility = _catalog.Pinned.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- Opening and closing ----

    /// <summary>
    /// True for a short moment after the menu closed because it lost focus. A click on the Start
    /// button takes focus from the menu before the click arrives, so without this the click that
    /// was meant to close the menu would open it again.
    /// </summary>
    public bool JustClosed => (DateTime.UtcNow - _hiddenAt).TotalMilliseconds < 300;

    public void Toggle(nint barHandle)
    {
        if (IsVisible) HideMenu(fromDeactivate: false);
        else if (!JustClosed) Open(barHandle);
    }

    public void Open(nint barHandle)
    {
        _catalog.Refresh();
        ResetView();
        _barHandle = barHandle;
        PlaceAbove(barHandle);
        WindowLook.Frost(Root, _handle, Look.MenuBackground);
        Show();
        Activate();
        if (!Popups.BringToFront(_handle)) Log.Write("Start: Windows did not let the menu come to the front.");
        SearchBox.Focus();
        Keyboard.Focus(SearchBox);
        UpdatePinnedEmpty();
    }

    /// <summary>For the screenshot check in CI: the menu as it looks when it opens.</summary>
    internal void PrepareForScreenshot() => ResetView();

    /// <summary>For the screenshot check in CI: Windows 11's Start page scrolled down to "All apps".</summary>
    internal void ScrollToAllAppsForScreenshot()
    {
        UpdateLayout();
        var at = AllAppsTitle.TranslatePoint(new Point(0, 0), (UIElement)PinnedPage.Content).Y;
        PinnedPage.ScrollToVerticalOffset(Math.Max(0, at - 40));
    }

    /// <summary>For the screenshot check in CI: opens the drawer's first folder and returns the sheet to picture.</summary>
    internal FrameworkElement? OpenFirstFolderForScreenshot()
    {
        if (_catalog.Drawer.OfType<PinFolderItem>().FirstOrDefault() is not { } folder) return null;
        OpenPinFolder(folder);
        return FolderSheet;
    }

    private void HideMenu(bool fromDeactivate)
    {
        if (!IsVisible) return;
        _fileSearch?.Cancel();
        FolderPopup.IsOpen = false;
        if (fromDeactivate) _hiddenAt = DateTime.UtcNow;
        Hide();
    }

    private void ResetView()
    {
        SearchBox.Text = "";
        ShowPage(Home);
        AllAppsList.SelectedItem = null;
        PinnedPage.ScrollToTop();
        DrawerScroll.ScrollToTop();
    }

    /// <summary>Centred above the taskbar it was opened from, sized for that monitor's scaling.</summary>
    private void PlaceAbove(nint barHandle)
    {
        var helper = new WindowInteropHelper(this);
        _handle = helper.EnsureHandle();
        var bar = Popups.WindowRect(barHandle);
        var work = Popups.WorkAreaOf(barHandle);
        if (bar.Width <= 0 || work.Width <= 0) return;

        var scale = HwndSource.FromHwnd(barHandle)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        var gap = (int)(Gap * scale);
        var width = (int)Math.Min(MenuWidth * scale, work.Width - 2 * gap);
        var x = (bar.Left + bar.Right) / 2 - width / 2;
        x = Math.Clamp(x, work.Left + gap, Math.Max(work.Left + gap, work.Right - gap - width));
        int top, height;
        var side = Popups.SideOf(bar, work);
        if (side is Popups.BarSide.Left or Popups.BarSide.Right)
        {
            // A bar at a side of the screen: beside it, level with the Start button where it can be.
            height = (int)Math.Min(MenuHeight * scale, work.Height - 2 * gap);
            var anchorY = Application.Current.Windows.OfType<TaskbarWindow>().FirstOrDefault(b => b.Handle == barHandle)?.StartTopPx() ?? work.Top;
            (x, top) = Popups.BesideSideBar(bar, work, side, width, height, anchorY, centred: false, gap);
        }
        else if ((bar.Top + bar.Bottom) / 2 < (work.Top + work.Bottom) / 2)
        {
            // Opened from the Mac look's bar at the top of the screen: below it.
            top = Math.Max(bar.Bottom, work.Top) + gap;
            height = (int)Math.Min(MenuHeight * scale, work.Bottom - top - gap);
        }
        else
        {
            var bottom = Math.Min(bar.Top, work.Bottom) - gap;
            height = (int)Math.Min(MenuHeight * scale, bottom - work.Top - gap);
            top = bottom - height;
        }
        // Twice: the first move may cross to a monitor with other scaling, and WPF then resizes itself.
        Popups.Place(_handle, x, top, width, height);
        Popups.Place(_handle, x, top, width, height);
    }

    // ---- Pages ----

    private void ShowPage(FrameworkElement page)
    {
        foreach (var p in new FrameworkElement[] { PinnedPage, ResultsPage, DrawerPage })
            p.Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- Keyboard ----

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (FolderPopup.IsOpen) { FolderPopup.IsOpen = false; return; }
        if (SearchBox.Text.Length > 0) { SearchBox.Text = ""; SearchBox.Focus(); }
        else HideMenu(fromDeactivate: false);
    }

    /// <summary>Typing anywhere in the menu goes to the search box, like Windows' Start.</summary>
    private void OnWindowTextInput(object sender, TextCompositionEventArgs e)
    {
        if (SearchBox.IsKeyboardFocused || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        SearchBox.Focus();
        SearchBox.AppendText(e.Text);
        SearchBox.CaretIndex = SearchBox.Text.Length;
        e.Handled = true;
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        // The search results, or on Windows 11's Start page the list of all programs under the pinned ones.
        var list = ResultsPage.IsVisible ? ResultsList : PinnedPage.IsVisible ? AllAppsList : null;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            var target = ResultsPage.IsVisible ? ResultsList.SelectedItem ?? FirstOpenable(ResultsList)
                : PinnedPage.IsVisible ? AllAppsList.SelectedItem ?? _catalog.Pinned.FirstOrDefault()
                : DrawerPage.IsVisible ? _catalog.Pinned.OfType<AppItem>().FirstOrDefault() : null;
            if (target is not null) OpenItem(target);
        }
        else if (e.Key == Key.Down && list is not null && list.Items.Count > 0)
        {
            e.Handled = true;
            if (list.SelectedItem is null || list.SelectedItem is ResultHeader) list.SelectedItem = FirstOpenable(list);
            if (list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) is ListBoxItem item) item.Focus();
            else list.Focus();
        }
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        var list = (ListBox)sender;
        if (e.Key == Key.Enter && list.SelectedItem is { } item)
        {
            e.Handled = true;
            OpenItem(item);
        }
        else if (e.Key == Key.Apps && list.SelectedItem is { } selected
                 && list.ItemContainerGenerator.ContainerFromItem(selected) is FrameworkElement container)
        {
            e.Handled = true;
            ShowItemMenu(container, selected);
        }
    }

    private static object? FirstOpenable(ListBox? list) => list?.Items.Cast<object>().FirstOrDefault(i => i is not ResultHeader and not LayoutSuggestion);

    // ---- Search ----

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _searchDelay.Stop();
        if (SearchBox.Text.Trim().Length == 0)
        {
            _fileSearch?.Cancel();
            ShowPage(Home);
            return;
        }
        // Programs are found at once; files a moment later, once the user pauses typing.
        ShowAppResults(SearchBox.Text, files: null);
        _searchDelay.Start();
    }

    private void ShowAppResults(string text, List<FileItem>? files, List<FileItem>? otherFiles = null)
    {
        var apps = AppSearch.Find(_catalog.Apps.Select(i => i.App), text);
        // The same keys on the other keyboard language: "שדג" typed by mistake is looked up as "asd" too.
        var other = KeyboardLayouts.OtherLayout(text.Trim());
        var otherApps = other is null ? [] : AppSearch.Find(_catalog.Apps.Select(i => i.App), other)
            .Where(a => !apps.Any(x => string.Equals(x.Id, a.Id, StringComparison.OrdinalIgnoreCase))).ToList();
        otherFiles = otherFiles?.Where(f => files?.Any(x => string.Equals(x.File.Path, f.File.Path, StringComparison.OrdinalIgnoreCase)) != true).ToList();

        var byId = _catalog.Apps.GroupBy(i => i.App.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var items = new List<object>();
        if (other is not null && (otherApps.Count > 0 || otherFiles is { Count: > 0 }))
            items.Add(new LayoutSuggestion(other));
        // What the other language finds comes first when the text itself finds no program.
        var otherFirst = apps.Count == 0;
        if (otherFirst) AddOther();
        if (apps.Count > 0)
        {
            items.Add(new ResultHeader(Strings.StartApps));
            items.AddRange(apps.Select(a => byId[a.Id]));
        }
        if (files is { Count: > 0 })
        {
            items.Add(new ResultHeader(Strings.StartFiles));
            items.AddRange(files);
        }
        if (!otherFirst) AddOther();
        if (files is not null) items.Add(new ExplorerSearchItem(text.Trim()));
        ResultsList.ItemsSource = items;
        ResultsList.SelectedItem = FirstOpenable(ResultsList);
        NothingFound.Visibility = Visibility.Collapsed;
        ShowPage(ResultsPage);

        void AddOther()
        {
            if (other is null) return;
            if (otherApps.Count > 0)
            {
                items.Add(new ResultHeader(string.Format(CultureInfo.CurrentCulture, Strings.StartAppsFor, other)));
                items.AddRange(otherApps.Select(a => byId[a.Id]));
            }
            if (otherFiles is { Count: > 0 })
            {
                items.Add(new ResultHeader(string.Format(CultureInfo.CurrentCulture, Strings.StartFilesFor, other)));
                items.AddRange(otherFiles);
            }
        }
    }

    private void RunSearch()
    {
        _fileSearch?.Cancel();
        var cancel = _fileSearch = new CancellationTokenSource();
        var text = SearchBox.Text.Trim();
        if (text.Length == 0) return;
        var other = KeyboardLayouts.OtherLayout(text);
        Task.Run(() => (Files: FileSearch.Find(text, 8, cancel.Token),
                        Other: other is null ? [] : FileSearch.Find(other, 5, cancel.Token)), cancel.Token).ContinueWith(t =>
        {
            if (t.Exception is { } error) Log.Write($"Start: file search failed: {error.InnerException?.Message ?? error.Message}");
            if (cancel.IsCancellationRequested || t.Status != TaskStatus.RanToCompletion || SearchBox.Text.Trim() != text) return;
            var files = t.Result.Files.Select(f => new FileItem(f)).ToList();
            var otherFiles = t.Result.Other.Select(f => new FileItem(f)).ToList();
            ShowAppResults(text, files, otherFiles);
            foreach (var f in files.Concat(otherFiles)) _catalog.LoadIcon(f, f.File.Path);
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Puts the corrected text in the box and switches the keyboard to the language it is written in.</summary>
    private void AcceptLayoutSuggestion(LayoutSuggestion suggestion)
    {
        var hebrew = suggestion.Text.Any(c => c is >= '\u05D0' and <= '\u05EA');
        try
        {
            var languages = InputLanguageManager.Current.AvailableInputLanguages?.Cast<CultureInfo>() ?? [];
            var wanted = languages.FirstOrDefault(c => hebrew ? c.TwoLetterISOLanguageName == "he" : c.TwoLetterISOLanguageName == "en");
            if (wanted is not null) InputLanguageManager.Current.CurrentInputLanguage = wanted;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Log.Write($"Start: could not switch the keyboard language: {ex.Message}");
        }
        SearchBox.Text = suggestion.Text;
        SearchBox.CaretIndex = SearchBox.Text.Length;
        SearchBox.Focus();
    }

    // ---- Opening things ----

    private void OnItemClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is { } item) OpenItem(item);
    }

    private void OnListClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnder(e) is { } item && item is not ResultHeader) OpenItem(item);
    }

    private static object? ItemUnder(MouseButtonEventArgs e) =>
        (e.OriginalSource as DependencyObject) is { } source
            ? ItemsControl.ContainerFromElement(null, source) is ListBoxItem container ? container.DataContext : FindItem(source)
            : null;

    private static object? FindItem(DependencyObject source)
    {
        for (var d = source; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is ListBoxItem item) return item.DataContext;
        return null;
    }

    private void OpenItem(object item)
    {
        if (item is ResultHeader) return;
        if (item is LayoutSuggestion suggestion)
        {
            AcceptLayoutSuggestion(suggestion);
            return;
        }
        if (item is FolderItem folder)
        {
            ToggleFolderKeepingFocus(folder);
            return;
        }
        if (item is PinFolderItem pinFolder)
        {
            OpenPinFolder(pinFolder);
            return;
        }
        // Start the program while the menu is still in front: Windows lets the program in front hand
        // the front to what it starts, so the new window comes up on top instead of behind.
        Popups.AllowAnyForeground();
        switch (item)
        {
            case AppItem app:
                Log.Write($"Start: opening {app.Name} ({app.App.Id}).");
                WindowsPins.Launch(new PinnedApp(app.App.LaunchPath, null, null, app.Name));
                break;
            case FileItem file:
                Log.Write($"Start: opening file {file.File.Path}.");
                Launch(file.File.Path);
                break;
            case ExplorerSearchItem search:
                // The name index finds it at once on every drive; without it, Explorer's search.
                if (UiSettings.Current.FileIndex) FileSearchWindow.Open(search.Text);
                else Launch(FileSearch.ExplorerSearchUri(search.Text));
                break;
        }
        FolderPopup.IsOpen = false;
        HideMenu(fromDeactivate: false);
    }

    /// <summary>Opens or closes a folder in "All apps" and keeps the keyboard on it, so the arrows carry on from there.</summary>
    private void ToggleFolderKeepingFocus(FolderItem folder)
    {
        _catalog.ToggleFolder(folder);
        AllAppsList.SelectedItem = folder;
        AllAppsList.UpdateLayout();
        if (AllAppsList.ItemContainerGenerator.ContainerFromItem(folder) is ListBoxItem container) container.Focus();
    }

    // ---- The user's own folders in the pinned area ----

    /// <summary>True while the open folder is one of the Material drawer's (else one of the pinned area's).</summary>
    private bool _folderInDrawer;

    private void OpenPinFolder(PinFolderItem folder, bool rename = false)
    {
        _openFolder = folder;
        _folderInDrawer = _catalog.DrawerFolders.Contains(folder);
        FolderName.Text = folder.Name;
        FolderApps.ItemTemplate = (DataTemplate)Resources[Look.UsesDrawer ? "DrawerAppTile" : "FolderAppTile"];
        FolderApps.ItemsSource = folder.Apps;
        FolderSheet.Width = 4 * Drawer.WinTileWidth + 2 * 20 + 2;
        if (Look.UsesDrawer)
        {
            // Android: a round-cornered sheet as wide as up to four of its programs.
            var columns = Math.Clamp(folder.Apps.Count, 2, 4);
            FolderSheet.Width = columns * Drawer.TileWidth + 2 * 20 + 2;
            FolderSheet.CornerRadius = Look.PanelRadius;
            FolderSheet.Padding = new Thickness(20, 18, 20, 14);
            FolderName.BorderThickness = new Thickness(0);
            FolderName.Background = Brushes.Transparent;
            FolderName.Foreground = TextBrush;
        }
        FolderPopup.PlacementTarget = Home;
        FolderPopup.IsOpen = true;
        if (rename)
        {
            FolderName.Focus();
            FolderName.SelectAll();
        }
    }

    private void OnFolderNameCommit(object sender, KeyboardFocusChangedEventArgs e) => CommitFolderName();

    private void OnFolderNameKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { CommitFolderName(); e.Handled = true; }
        else if (e.Key == Key.Escape) { FolderPopup.IsOpen = false; e.Handled = true; }
    }

    private void OnFolderPopupClosed(object? sender, EventArgs e)
    {
        CommitFolderName();
        _openFolder = null;
        SearchBox.Focus();
    }

    private void CommitFolderName()
    {
        if (_openFolder is not { } folder || FolderName.Text.Trim() is not { Length: > 0 } name || name == folder.Name) return;
        // The rename rebuilds the list; keep the open popup pointing at the new folder entry.
        if (_folderInDrawer)
        {
            _catalog.DrawerRename(folder, name);
            _openFolder = _catalog.DrawerFolders.FirstOrDefault(f => f.Name == name && f.Apps.SequenceEqual(folder.Apps));
        }
        else
        {
            _catalog.RenameFolder(folder, name);
            _openFolder = _catalog.PinFolders.FirstOrDefault(f => f.Name == name && f.Apps.SequenceEqual(folder.Apps));
        }
    }

    // ---- Material drawer: drag a program or folder to move it, or a program onto another to make a folder ----

    private const string DrawerFormat = "NewDesk.DrawerEntry";

    private void OnDrawerPress(object sender, MouseButtonEventArgs e)
    {
        _pressAt = e.GetPosition(this);
        _pressed = (sender as FrameworkElement)?.DataContext;
    }

    private void OnDrawerMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pressed is not (AppItem or PinFolderItem) || sender is not FrameworkElement tile) return;
        var moved = e.GetPosition(this) - _pressAt;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var item = _pressed;
        _pressed = null;
        tile.ReleaseMouseCapture();
        // A program dragged out of an open folder: the folder closes, the program can go anywhere in the drawer.
        if (FolderPopup.IsOpen) FolderPopup.IsOpen = false;
        try
        {
            DragDrop.DoDragDrop(tile, new DataObject(DrawerFormat, item), DragDropEffects.Move);
        }
        finally { ClearDrawerDrop(); }
    }

    private static object? DraggedEntry(DragEventArgs e) => e.Data.GetDataPresent(DrawerFormat) ? e.Data.GetData(DrawerFormat) : null;

    private Button? _dropTile;

    /// <summary>Where a drop on this tile goes: into a folder with it (middle), or before or after it (sides).</summary>
    private static (bool Group, bool After) DropPlace(FrameworkElement tile, DragEventArgs e, object dragged)
    {
        // Positions inside the tile follow the reading direction, so "before" is the right side in Hebrew.
        var x = e.GetPosition(tile).X / Math.Max(1, tile.ActualWidth);
        var group = dragged is AppItem && tile.DataContext is AppItem or PinFolderItem && x is > 0.25 and < 0.75;
        return (group, x >= 0.5);
    }

    private void OnDrawerDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button tile || DraggedEntry(e) is not { } dragged || tile.DataContext == dragged || ListOf(tile) is not { } list)
        {
            e.Effects = DragDropEffects.None;
            if (sender is Button other && ListOf(other) is not null && DraggedEntry(e) is { } same && other.DataContext == same) ClearDrawerDrop();
            return;
        }
        e.Effects = DragDropEffects.Move;
        var (group, after) = DropPlace(tile, e, dragged);
        if (_dropTile != tile) ClearDropTile();
        _dropTile = tile;
        tile.Tag = group ? "group" : null;
        // Windows 11's tiles: the tile lights up (the drawer's tiles light their circle instead).
        if (group) tile.Background = AccentSoftBrush;
        else tile.ClearValue(BackgroundProperty);
        var (layer, mark) = list == DropList.Drawer ? (DrawerDropLayer, DrawerDropMark) : (PinDropLayer, PinDropMark);
        (list == DropList.Drawer ? PinDropMark : DrawerDropMark).Visibility = Visibility.Collapsed;
        if (group)
        {
            mark.Visibility = Visibility.Collapsed;
            return;
        }
        var at = tile.TranslatePoint(new Point(after ? tile.ActualWidth : 0, 0), layer);
        Canvas.SetLeft(mark, at.X - mark.Width / 2);
        Canvas.SetTop(mark, at.Y + 8);
        mark.Height = Math.Max(16, Look.UsesDrawer ? Drawer.HaloSize : tile.ActualHeight - 16);
        mark.Visibility = Visibility.Visible;
    }

    private void OnDrawerDragLeave(object sender, DragEventArgs e)
    {
        if (sender is not Button tile) return;
        tile.Tag = null;
        tile.ClearValue(BackgroundProperty);
    }

    /// <summary>The lists a tile can be dragged within: the drawer (Android, Mac), and the pinned programs.</summary>
    private enum DropList { Drawer, Pinned }

    private DropList? ListOf(FrameworkElement tile) =>
        DrawerList.IsAncestorOf(tile) ? DropList.Drawer
        : SuggestedList.IsAncestorOf(tile) || PinnedList.IsAncestorOf(tile) ? DropList.Pinned
        : null;

    private void ClearDropTile()
    {
        if (_dropTile is null) return;
        _dropTile.Tag = null;
        _dropTile.ClearValue(BackgroundProperty);
        _dropTile = null;
    }

    private void OnDrawerDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button tile || DraggedEntry(e) is not { } dragged || tile.DataContext is not { } target || target == dragged || ListOf(tile) is not { } list)
        {
            ClearDrawerDrop();
            return;
        }
        var (group, after) = DropPlace(tile, e, dragged);
        ClearDrawerDrop();
        if (list == DropList.Pinned)
        {
            // The pinned programs (Windows 11's Start, or the row above the drawer): their own order and folders.
            if (group && dragged is AppItem pinned) _catalog.Group(pinned, target);
            else _catalog.PinnedMove(dragged, target, after);
        }
        else if (group && dragged is AppItem app) _catalog.DrawerGroup(app, target);
        else _catalog.DrawerMove(dragged, target, after);
    }

    /// <summary>Dropped on the drawer's empty space: the program or folder goes to the end.</summary>
    private void OnDrawerEmptyDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DraggedEntry(e) is not null ? DragDropEffects.Move : DragDropEffects.None;
        ClearDropTile();
        DrawerDropMark.Visibility = PinDropMark.Visibility = Visibility.Collapsed;
        e.Handled = true;
    }

    private void OnDrawerEmptyDrop(object sender, DragEventArgs e)
    {
        ClearDrawerDrop();
        if (DraggedEntry(e) is not { } dragged || _catalog.Drawer.LastOrDefault() is not { } last || last == dragged) return;
        _catalog.DrawerMove(dragged, last, after: true);
        e.Handled = true;
    }

    /// <summary>While dragging near the top or bottom of the drawer, it scrolls.</summary>
    private void OnDrawerScrollDragOver(object sender, DragEventArgs e)
    {
        if (DraggedEntry(e) is null) return;
        var y = e.GetPosition(DrawerScroll).Y;
        const double zone = 36;
        if (y < zone) DrawerScroll.ScrollToVerticalOffset(DrawerScroll.VerticalOffset - (zone - y) / 3);
        else if (y > DrawerScroll.ActualHeight - zone) DrawerScroll.ScrollToVerticalOffset(DrawerScroll.VerticalOffset + (y - DrawerScroll.ActualHeight + zone) / 3);
    }

    private void ClearDrawerDrop()
    {
        ClearDropTile();
        DrawerDropMark.Visibility = PinDropMark.Visibility = Visibility.Collapsed;
    }

    /// <summary>Right click on the drawer's empty space: sort by name, or the drawer's settings.</summary>
    private void OnDrawerEmptyRightClick(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled) return;
        var menu = new ContextMenu { PlacementTarget = DrawerScroll, Placement = PlacementMode.MousePoint };
        menu.Items.Add(MenuItem(Strings.StartSortByName, _catalog.DrawerSortByName));
        menu.Items.Add(MenuItem(Strings.StartDrawerSettings, () => OnNewDeskSettingsClick(this, new RoutedEventArgs())));
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static void Launch(string target, string? verb = null)
    {
        Launcher.Open(target, verb);
    }

    // ---- Right-click menus ----

    private void OnItemRightClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is { } item)
        {
            ShowItemMenu((FrameworkElement)sender, item);
            e.Handled = true;
        }
    }

    private void OnListRightClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnder(e) is { } item and not ResultHeader && e.OriginalSource is FrameworkElement source)
        {
            ShowItemMenu(source, item);
            e.Handled = true;
        }
    }

    private void ShowItemMenu(FrameworkElement anchor, object item)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.MousePoint };
        if (item is AppItem app)
        {
            menu.Items.Add(MenuItem(Strings.StartOpen, () => OpenItem(app)));
            // Like Windows: desktop programs can run as administrator and show their shortcut's location;
            // Store apps can't. The Start menu shortcut is used when there is one, else the program file.
            var exe = app.App.TargetPath is { } t && t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(t) ? t : null;
            var desktopTarget = app.App.IsStoreApp ? null : app.App.LinkPath is { } link && File.Exists(link) ? link : exe;
            if (desktopTarget is not null)
                menu.Items.Add(MenuItem(Strings.StartRunAsAdmin, () => { Popups.AllowAnyForeground(); Launch(desktopTarget, "runas"); HideMenu(fromDeactivate: false); }));
            menu.Items.Add(new Separator());
            if (_catalog.IsPinned(app))
            {
                menu.Items.Add(MenuItem(Strings.StartUnpin, () => { _catalog.Unpin(app); FolderPopup.IsOpen = false; }));
                if (_catalog.Pinned.IndexOf(app) > 0) menu.Items.Add(MenuItem(Strings.StartMoveToFront, () => _catalog.MoveToFront(app)));
            }
            else menu.Items.Add(MenuItem(Strings.StartPin, () => _catalog.Pin(app)));
            var iconKeys = CustomIcons.KeysOf(app.App);
            menu.Items.Add(MenuItem(Strings.IconChange, () => { HideMenu(fromDeactivate: false); CustomIcons.Choose(iconKeys); }));
            if (CustomIcons.Has(iconKeys)) menu.Items.Add(MenuItem(Strings.IconReset, () => CustomIcons.Reset(iconKeys)));

            // Folders: the drawer's in the drawer, the pinned programs' among the pinned ones (in every look).
            var pinnedContext = !Look.UsesDrawer || SuggestedList.IsAncestorOf(anchor)
                                || (FolderPopup.IsOpen && !_folderInDrawer && FolderApps.IsAncestorOf(anchor));
            if (!pinnedContext)
            {
                if (_catalog.DrawerFolderOf(app) is not null)
                    menu.Items.Add(MenuItem(Strings.StartTakeOutOfFolder, () => { _catalog.DrawerTakeOut(app); FolderPopup.IsOpen = false; }));
                else
                {
                    var folders = new MenuItem { Header = Strings.StartAddToFolder };
                    foreach (var f in _catalog.DrawerFolders.ToList())
                        folders.Items.Add(MenuItem(f.Name, () => _catalog.DrawerAddToFolder(app, f)));
                    if (folders.Items.Count > 0) folders.Items.Add(new Separator());
                    folders.Items.Add(MenuItem(Strings.StartNewFolderItem, () =>
                    {
                        _catalog.DrawerNewFolder(app);
                        if (_catalog.DrawerFolderOf(app) is { } made) OpenPinFolder(made, rename: true);
                    }));
                    menu.Items.Add(folders);
                }
            }
            else if (_catalog.FolderOf(app) is not null)
                menu.Items.Add(MenuItem(Strings.StartTakeOutOfFolder, () => { _catalog.TakeOutOfFolder(app); FolderPopup.IsOpen = false; }));
            else
            {
                var folders = new MenuItem { Header = Strings.StartAddToFolder };
                foreach (var f in _catalog.PinFolders.ToList())
                    folders.Items.Add(MenuItem(f.Name, () => _catalog.AddToFolder(app, f)));
                if (folders.Items.Count > 0) folders.Items.Add(new Separator());
                folders.Items.Add(MenuItem(Strings.StartNewFolderItem, () =>
                {
                    if (!_catalog.IsPinned(app)) _catalog.Pin(app);
                    _catalog.NewFolder(app);
                    ShowPage(Home);
                    if (_catalog.FolderOf(app) is { } made) OpenPinFolder(made, rename: true);
                }));
                menu.Items.Add(folders);
            }

            var taskbarPin = app.App.ToPin();
            var onTaskbar = PinService.Pins.FirstOrDefault(p =>
                string.Equals(p.LaunchPath, taskbarPin.LaunchPath, StringComparison.OrdinalIgnoreCase)
                || (taskbarPin.AppUserModelId is { } id && string.Equals(p.AppUserModelId, id, StringComparison.OrdinalIgnoreCase))
                || (taskbarPin.TargetPath is { } target && p.AppUserModelId is null && string.Equals(p.TargetPath, target, StringComparison.OrdinalIgnoreCase)));
            menu.Items.Add(onTaskbar is not null
                ? MenuItem(Strings.Unpin, () => PinService.Unpin(onTaskbar))
                : MenuItem(Strings.Pin, () => PinService.Pin(taskbarPin)));

            if (desktopTarget is not null)
                menu.Items.Add(MenuItem(Strings.StartOpenLocation, () => { HideMenu(fromDeactivate: false); Popups.ShowInFolder(desktopTarget); }));
            // Only NewDesk's view: Windows' Start folder is not touched (shown again from the settings).
            menu.Items.Add(MenuItem(Strings.StartHideApp, () =>
            {
                if (SettingsLock.HasPassword) HideMenu(fromDeactivate: false);
                if (SettingsLock.Unlock()) { FolderPopup.IsOpen = false; _catalog.Hide(app); }
            }));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem(Strings.StartUninstall, () => { HideMenu(fromDeactivate: false); Launch("ms-settings:appsfeatures"); }));
        }
        else if (item is FolderItem folder)
        {
            menu.Items.Add(MenuItem(folder.IsOpen ? Strings.StartCloseFolder : Strings.StartOpenFolder, () => ToggleFolderKeepingFocus(folder)));
        }
        else if (item is PinFolderItem pinFolder)
        {
            menu.Items.Add(MenuItem(Strings.StartOpenFolder, () => OpenPinFolder(pinFolder)));
            menu.Items.Add(MenuItem(Strings.StartRenameFolder, () => OpenPinFolder(pinFolder, rename: true)));
            if (_catalog.DrawerFolders.Contains(pinFolder))
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(MenuItem(Strings.StartUngroup, () => _catalog.DrawerUngroup(pinFolder)));
            }
            else
            {
                if (_catalog.Pinned.IndexOf(pinFolder) > 0) menu.Items.Add(MenuItem(Strings.StartMoveToFront, () => _catalog.MoveToFront(pinFolder)));
                menu.Items.Add(new Separator());
                menu.Items.Add(MenuItem(Strings.StartUngroup, () => _catalog.Ungroup(pinFolder)));
            }
        }
        else if (item is ExplorerSearchItem search)
        {
            menu.Items.Add(MenuItem(Strings.StartOpen, () => OpenItem(search)));
        }
        else if (item is FileItem file)
        {
            menu.Items.Add(MenuItem(Strings.StartOpen, () => OpenItem(file)));
            menu.Items.Add(MenuItem(Strings.StartOpenLocation, () => { Popups.AllowAnyForeground(); Popups.ShowInFolder(file.File.Path); HideMenu(fromDeactivate: false); }));
        }
        menu.IsOpen = true;
    }

    private void OnUserClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = UserButton, Placement = PlacementMode.Top };
        menu.Items.Add(MenuItem(Strings.StartAccountSettings, () => { HideMenu(fromDeactivate: false); Launch("ms-settings:accounts"); }));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem(Strings.PowerLock, () => { HideMenu(fromDeactivate: false); Power.Lock(); }));
        menu.Items.Add(MenuItem(Strings.PowerSignOut, () => { HideMenu(fromDeactivate: false); Power.SignOut(); }));
        menu.IsOpen = true;
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        HideMenu(fromDeactivate: false);
        Launch("ms-settings:");
    }

    private void OnPowerClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = PowerButton, Placement = PlacementMode.Top };
        menu.Items.Add(PowerItem("", Strings.PowerLock, Power.Lock));
        menu.Items.Add(PowerItem("", Strings.PowerSleep, Power.Sleep));
        menu.Items.Add(PowerItem("", Strings.PowerShutDown, Power.ShutDown));
        menu.Items.Add(PowerItem("", Strings.PowerRestart, Power.Restart));
        menu.IsOpen = true;
    }

    private MenuItem PowerItem(string glyph, string text, Action action)
    {
        var item = MenuItem(text, () => { HideMenu(fromDeactivate: false); action(); });
        item.Icon = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14 };
        return item;
    }

    private static MenuItem MenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
