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

/// <summary>
/// NewDesk's Start menu: pinned programs, all programs, search, and the power and account buttons.
/// One window serves every monitor; it opens above the taskbar it was called from, and closes as
/// soon as it loses focus, like Windows' Start.
/// </summary>
public partial class StartMenuWindow : Window
{
    private const double Gap = 12;
    private double MenuWidth => Look.IsMaterial ? 580 : 660;
    private double MenuHeight => Look.IsMaterial ? 740 : 730;

    private readonly AppCatalog _catalog;
    private readonly DispatcherTimer _searchDelay;
    private CancellationTokenSource? _fileSearch;
    private nint _handle;
    private DateTime _hiddenAt;

    public Brush TextBrush { get; }
    public Brush SubtleBrush { get; }
    public Brush HoverBrush { get; }
    public Brush FooterBrush { get; }
    public Brush BorderLineBrush { get; }
    public Brush MenuBrush { get; }
    public Brush FolderBrush { get; }
    public Brush AccentBrush { get; }
    public Brush AccentSoftBrush { get; }
    public Brush ChipBrush { get; }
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
        FooterBrush = theme.MenuFooter;
        BorderLineBrush = theme.MenuBorder;
        MenuBrush = theme.SolidMenu;
        FolderBrush = theme.Hover;
        AccentBrush = theme.Accent;
        AccentSoftBrush = theme.AccentSoft;
        ChipBrush = theme.Chip;

        InitializeComponent();

        Background = theme.MenuBackground;
        Foreground = TextBrush;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        WindowLook.Prepare(this);
        ApplyStyle(theme);
        var rtl = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft;
        FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        // Arrows point the way the page moves, so they flip for right-to-left languages.
        AllAppsArrow.Text = rtl ? "" : "";

        SearchHint.Text = Strings.StartSearchHint;
        PinnedTitle.Text = Strings.StartPinned;
        AllAppsLabel.Text = Strings.StartAllApps;
        AllAppsTitle.Text = Strings.StartAllApps;
        BackLabel.Text = Strings.StartBack;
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
        catalog.Loaded += UpdatePinnedEmpty;

        _searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _searchDelay.Tick += (_, _) => { _searchDelay.Stop(); RunSearch(); };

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
        if (!theme.RoundedByWpf)
        {
            Root.CornerRadius = theme.PanelRadius;
            return;
        }
        Root.CornerRadius = theme.PanelRadius;
        Root.Background = theme.MenuBackground;
        WindowLook.ClipToRadius(RootGrid, theme.PanelRadius.TopLeft - 1);
        SearchRow.Margin = new Thickness(24, 24, 24, 8);
        SearchPill.Height = 52;
        SearchPill.BorderThickness = new Thickness(0);
        SearchGlyph.FontSize = 16;
        SearchGlyph.Margin = new Thickness(20, 0, 0, 0);
        SearchGlyph.Foreground = TextBrush;
        SearchHint.Margin = new Thickness(50, 0, 0, 0);
        SearchBox.Margin = new Thickness(48, 0, 20, 0);
        SearchBox.FontSize = 15;
        SearchHint.FontSize = 15;
        DrawerActions.Visibility = Visibility.Visible;
        Footer.Visibility = Visibility.Collapsed;
        ((Grid)Root.Child).RowDefinitions[2].Height = new GridLength(0);
    }

    /// <summary>The page the menu opens on: pinned apps (Windows 11) or the app drawer (Material).</summary>
    private FrameworkElement Home => Look.IsMaterial ? DrawerPage : PinnedPage;

    private void UpdateSuggested()
    {
        if (!Look.IsMaterial) return;
        var apps = _catalog.Pinned.OfType<AppItem>().Take(5).ToList();
        SuggestedList.ItemsSource = apps;
        SuggestedList.Visibility = DrawerDivider.Visibility = apps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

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
        PlaceAbove(barHandle);
        Show();
        Activate();
        if (!Popups.BringToFront(_handle)) Log.Write("Start: Windows did not let the menu come to the front.");
        SearchBox.Focus();
        Keyboard.Focus(SearchBox);
        UpdatePinnedEmpty();
    }

    /// <summary>For the screenshot check in CI: the menu as it looks when it opens.</summary>
    internal void PrepareForScreenshot() => ResetView();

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
        if (AllAppsList.Items.Count > 0) AllAppsList.ScrollIntoView(AllAppsList.Items[0]);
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
        var bottom = Math.Min(bar.Top, work.Bottom) - gap;
        var width = (int)Math.Min(MenuWidth * scale, work.Width - 2 * gap);
        var height = (int)Math.Min(MenuHeight * scale, bottom - work.Top - gap);
        var x = (bar.Left + bar.Right) / 2 - width / 2;
        x = Math.Clamp(x, work.Left + gap, Math.Max(work.Left + gap, work.Right - gap - width));
        // Twice: the first move may cross to a monitor with other scaling, and WPF then resizes itself.
        Popups.Place(_handle, x, bottom - height, width, height);
        Popups.Place(_handle, x, bottom - height, width, height);
    }

    // ---- Pages ----

    private void ShowPage(FrameworkElement page)
    {
        foreach (var p in new[] { PinnedPage, AllAppsPage, ResultsPage, DrawerPage })
            p.Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnAllAppsClick(object sender, RoutedEventArgs e)
    {
        ShowPage(AllAppsPage);
        if (AllAppsList.Items.Count > 0)
        {
            AllAppsList.SelectedIndex = 0;
            AllAppsList.ScrollIntoView(AllAppsList.Items[0]);
        }
        SearchBox.Focus();
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        ShowPage(PinnedPage);
        SearchBox.Focus();
    }

    // ---- Keyboard ----

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (FolderPopup.IsOpen) { FolderPopup.IsOpen = false; return; }
        if (SearchBox.Text.Length > 0) { SearchBox.Text = ""; SearchBox.Focus(); }
        else if (AllAppsPage.IsVisible) OnBackClick(this, e);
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
        var list = ResultsPage.IsVisible ? ResultsList : AllAppsPage.IsVisible ? AllAppsList : null;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            var target = list?.SelectedItem ?? FirstOpenable(list)
                         ?? (PinnedPage.IsVisible ? _catalog.Pinned.FirstOrDefault() : DrawerPage.IsVisible ? _catalog.Pinned.OfType<AppItem>().FirstOrDefault() : null);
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
            if (!AllAppsPage.IsVisible) ShowPage(Home);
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
                Launch(FileSearch.ExplorerSearchUri(search.Text));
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

    private void OpenPinFolder(PinFolderItem folder, bool rename = false)
    {
        _openFolder = folder;
        FolderName.Text = folder.Name;
        FolderApps.ItemsSource = folder.Apps;
        FolderPopup.PlacementTarget = PinnedPage;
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
        if (_openFolder is { } folder && FolderName.Text.Trim() is { Length: > 0 } name && name != folder.Name)
        {
            _catalog.RenameFolder(folder, name);
            // The rename rebuilt the pinned area; keep the open popup pointing at the new folder entry.
            _openFolder = _catalog.PinFolders.FirstOrDefault(f => f.Name == name && f.Apps.SequenceEqual(folder.Apps));
        }
    }

    // ---- Drag a pinned program onto another, or onto a folder, to group them ----

    private void OnTilePress(object sender, MouseButtonEventArgs e)
    {
        _pressAt = e.GetPosition(this);
        _pressed = (sender as FrameworkElement)?.DataContext;
    }

    private void OnTileMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pressed is not AppItem app || sender is not FrameworkElement tile) return;
        var moved = e.GetPosition(this) - _pressAt;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _pressed = null;
        tile.ReleaseMouseCapture();
        DragDrop.DoDragDrop(tile, new DataObject(typeof(AppItem), app), DragDropEffects.Move);
    }

    private static AppItem? Dragged(DragEventArgs e) => e.Data.GetData(typeof(AppItem)) as AppItem;

    private void OnTileDragOver(object sender, DragEventArgs e)
    {
        var target = (sender as FrameworkElement)?.DataContext;
        e.Effects = Dragged(e) is { } app && target != app ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnTileDragEnter(object sender, DragEventArgs e)
    {
        if (sender is Control tile && Dragged(e) is { } app && tile.DataContext != app) tile.Background = HoverBrush;
    }

    private void OnTileDragLeave(object sender, DragEventArgs e)
    {
        if (sender is Control tile) tile.ClearValue(BackgroundProperty);
    }

    private void OnTileDrop(object sender, DragEventArgs e)
    {
        if (sender is Control tile) tile.ClearValue(BackgroundProperty);
        if (Dragged(e) is { } app && (sender as FrameworkElement)?.DataContext is { } target && target != app)
        {
            _catalog.Group(app, target);
            e.Handled = true;
        }
    }

    // ---- Scrolling ----

    /// <summary>
    /// A gentler scroll in "All apps": about one and a half rows per wheel notch (120), and in
    /// proportion for touchpads, which send many small steps instead of whole notches.
    /// </summary>
    private void OnListWheel(object sender, MouseWheelEventArgs e)
    {
        if (FindScrollViewer((DependencyObject)sender) is not { } viewer) return;
        viewer.ScrollToVerticalOffset(viewer.VerticalOffset - e.Delta * 48.0 / 120);
        e.Handled = true;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer) return viewer;
            if (FindScrollViewer(child) is { } found) return found;
        }
        return null;
    }

    private static void Launch(string target, string? verb = null)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, Verb = verb ?? "" })?.Dispose();
        }
        catch (Exception ex)
        {
            // Includes the user saying "no" to an admin prompt.
            Log.Write($"Start: could not open {target}: {ex.Message}");
        }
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

            // The user's folders in the pinned area (the Material drawer has no folders).
            if (Look.IsMaterial) { }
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
                    ShowPage(PinnedPage);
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
            if (_catalog.Pinned.IndexOf(pinFolder) > 0) menu.Items.Add(MenuItem(Strings.StartMoveToFront, () => _catalog.MoveToFront(pinFolder)));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem(Strings.StartUngroup, () => _catalog.Ungroup(pinFolder)));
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
}
