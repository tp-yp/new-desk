using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>Changes one launch group: its name, what it opens and in which order. Every change is kept at once.</summary>
internal sealed class LaunchGroupWindow : Window
{
    private readonly LaunchGroup _group;
    private readonly ShellTheme _theme = Theme.Current;
    private readonly StackPanel _items = new();

    public LaunchGroupWindow(LaunchGroup group)
    {
        _group = group;
        Title = Strings.LgEditTitle;
        Width = 560;
        Height = 520;
        MinWidth = 420;
        MinHeight = 340;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = _theme.SolidMenu;
        Foreground = _theme.Text;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FlowDirection = FlowDirection.RightToLeft;
        SourceInitialized += (_, _) => Popups.DarkTitleBar(new System.Windows.Interop.WindowInteropHelper(this).Handle, !_theme.IsLight);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };

        var name = new TextBox { Text = group.Name, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 4, 0, 14), MaxLength = 60 };
        void TakeName()
        {
            var text = name.Text.Trim();
            if (text.Length == 0 || text == _group.Name) return;
            _group.Name = text;
            LaunchGroups.Save();
        }
        name.LostKeyboardFocus += (_, _) => TakeName();
        Closing += (_, _) => TakeName();

        var add = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        add.Children.Add(new TextBlock { Text = Strings.LgAdd, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        add.Children.Add(AddButton(Strings.LgAddProgram, AddProgram));
        add.Children.Add(AddButton(Strings.LgAddFile, AddFiles));
        add.Children.Add(AddButton(Strings.LgAddFolder, AddFolders));
        add.Children.Add(AddButton(Strings.LgAddSite, AddSite));

        var run = new Button { Content = Strings.LgRunNow, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
        run.Click += (_, _) => LaunchGroups.Run(_group);
        var done = new Button { Content = Strings.LgDone, Padding = new Thickness(18, 6, 18, 6) };
        done.Click += (_, _) => Close();
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0), Children = { run, done } };

        var layout = new DockPanel { Margin = new Thickness(20) };
        void Dock_(UIElement element, Dock side)
        {
            DockPanel.SetDock(element, side);
            layout.Children.Add(element);
        }
        Dock_(new TextBlock { Text = Strings.LgName, Foreground = _theme.SubtleText, FontSize = 12 }, Dock.Top);
        Dock_(name, Dock.Top);
        Dock_(new TextBlock { Text = Strings.LgItems, Foreground = _theme.SubtleText, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) }, Dock.Top);
        Dock_(bottom, Dock.Bottom);
        Dock_(add, Dock.Bottom);
        layout.Children.Add(new Border
        {
            Background = _theme.Card, BorderBrush = _theme.MenuBorder, BorderThickness = new Thickness(1), CornerRadius = _theme.CardRadius, Padding = new Thickness(10, 6, 10, 6),
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _items },
        });
        Content = layout;
        Fill();
    }

    private static Button AddButton(string text, Action click)
    {
        var button = new Button { Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 6) };
        button.Click += (_, _) => click();
        return button;
    }

    private void Fill()
    {
        _items.Children.Clear();
        if (_group.Items.Count == 0)
        {
            _items.Children.Add(new TextBlock { Text = Strings.LgEmpty, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 10, 4, 10) });
            return;
        }
        for (var i = 0; i < _group.Items.Count; i++)
        {
            var at = i;
            var item = _group.Items[i];
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(Small("\uE70E", Strings.SetMoveUp, at > 0, () => Move(at, at - 1)));
            buttons.Children.Add(Small("\uE70D", Strings.SetMoveDown, at < _group.Items.Count - 1, () => Move(at, at + 1)));
            buttons.Children.Add(Small("\uE74D", Strings.LgRemoveItem, true, () => { _group.Items.RemoveAt(at); Changed(); }));
            DockPanel.SetDock(buttons, Dock.Right);
            _items.Children.Add(new DockPanel
            {
                Margin = new Thickness(0, 3, 0, 3),
                ToolTip = item.LaunchPath,
                Children =
                {
                    buttons,
                    new Image { Source = LaunchGroups.ItemIcon(item), Width = 24, Height = 24, Margin = new Thickness(2, 0, 10, 0) },
                    new TextBlock { Text = item.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                },
            });
        }
    }

    private static Button Small(string glyph, string tip, bool enabled, Action click)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12 },
            ToolTip = tip, IsEnabled = enabled, Width = 32, Height = 28, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0),
        };
        button.Click += (_, _) => click();
        return button;
    }

    private void Changed()
    {
        LaunchGroups.Save();
        Fill();
    }

    private void Move(int from, int to)
    {
        _group.Items = TaskOrder.Move(_group.Items, from, to);
        Changed();
    }

    private void Add(IEnumerable<PinnedApp?> items)
    {
        var fresh = items.OfType<PinnedApp>().Where(n => !_group.Items.Any(i => string.Equals(i.LaunchPath, n.LaunchPath, StringComparison.OrdinalIgnoreCase))).ToList();
        if (fresh.Count == 0) return;
        _group.Items.AddRange(fresh);
        Changed();
    }

    private void AddProgram()
    {
        var picker = new ProgramPicker(((App)Application.Current).Programs) { Owner = this };
        if (picker.ShowDialog() == true) Add(picker.Chosen);
    }

    private void AddFiles()
    {
        // Shortcuts are added as they are, with their own name and icon.
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = Strings.LgAddFile, Multiselect = true, DereferenceLinks = false };
        if (dialog.ShowDialog(this) == true) Add(dialog.FileNames.Select(WindowsPins.ForPath));
    }

    private void AddFolders()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Strings.LgAddFolder, Multiselect = true };
        if (dialog.ShowDialog(this) == true) Add(dialog.FolderNames.Select(WindowsPins.ForPath));
    }

    private void AddSite()
    {
        if (InputDialog.Ask(Strings.LgAddSite, Strings.LgSitePrompt, "") is not { } typed) return;
        if (LaunchGroupList.WebAddress(typed) is not { } address)
        {
            MessageBox.Show(this, Strings.LgSiteWrong, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            return;
        }
        var uri = new Uri(address);
        var host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
        Add([new PinnedApp(address, null, null, uri.AbsolutePath is "/" or "" ? host : host + uri.AbsolutePath)]);
    }
}

/// <summary>Chooses programs from the same list Start shows.</summary>
internal sealed class ProgramPicker : Window
{
    private readonly ListBox _list;

    public ProgramPicker(IReadOnlyList<AppItem> programs)
    {
        var theme = Theme.Current;
        Title = Strings.LgPickTitle;
        Width = 420;
        Height = 520;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = theme.SolidMenu;
        Foreground = theme.Text;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FlowDirection = FlowDirection.RightToLeft;
        SourceInitialized += (_, _) => Popups.DarkTitleBar(new System.Windows.Interop.WindowInteropHelper(this).Handle, !theme.IsLight);

        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        row.SetValue(MarginProperty, new Thickness(2, 3, 2, 3));
        var icon = new FrameworkElementFactory(typeof(Image));
        icon.SetBinding(Image.SourceProperty, new Binding(nameof(AppItem.Icon)));
        icon.SetValue(WidthProperty, 24.0);
        icon.SetValue(HeightProperty, 24.0);
        icon.SetValue(MarginProperty, new Thickness(0, 0, 10, 0));
        row.AppendChild(icon);
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(nameof(AppItem.Name)));
        text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        row.AppendChild(text);
        _list = new ListBox
        {
            SelectionMode = SelectionMode.Extended, Background = theme.Card, Foreground = theme.Text, BorderBrush = theme.MenuBorder,
            ItemTemplate = new DataTemplate { VisualTree = row }, Margin = new Thickness(0, 10, 0, 12),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        var view = new ListCollectionView(programs.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
        _list.ItemsSource = view;
        _list.MouseDoubleClick += (_, _) => Choose();

        var search = new TextBox { Padding = new Thickness(6, 4, 6, 4) };
        search.TextChanged += (_, _) =>
        {
            var wanted = search.Text.Trim();
            view.Filter = wanted.Length == 0 ? null : o => o is AppItem app && app.Name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase);
        };
        search.PreviewKeyDown += (_, e) => { if (e.Key == Key.Down && _list.Items.Count > 0) { _list.SelectedIndex = 0; _list.Focus(); e.Handled = true; } };
        Loaded += (_, _) => search.Focus();

        var ok = new Button { Content = Strings.LgPickAdd, IsDefault = true, Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(0, 0, 8, 0) };
        ok.Click += (_, _) => Choose();
        var cancel = new Button { Content = Strings.DialogCancel, IsCancel = true, Padding = new Thickness(14, 6, 14, 6) };
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Children = { ok, cancel } };
        var hint = new TextBlock { Text = Strings.LgPickHint, Foreground = theme.SubtleText, FontSize = 12, Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(hint, Dock.Top);
        DockPanel.SetDock(search, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        Content = new DockPanel { Margin = new Thickness(18), Children = { hint, search, bottom, _list } };
    }

    private void Choose()
    {
        // Enter after typing: the first one found.
        if (_list.SelectedItems.Count == 0 && _list.Items.Count > 0) _list.SelectedIndex = 0;
        if (_list.SelectedItems.Count > 0) DialogResult = true;
    }

    public IEnumerable<PinnedApp> Chosen =>
        _list.SelectedItems.OfType<AppItem>().Select(a => new PinnedApp(a.App.LaunchPath, a.App.AppUserModelId, a.App.TargetPath, a.Name));
}
