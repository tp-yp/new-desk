using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ManagedShell.WindowsTray;

namespace NewDesk.Shell;

/// <summary>
/// The arrow's pop-up: every tray icon not kept on the bar. Clicks go to the icon's program exactly
/// as on the bar. "Choose icons" lists every icon with a check box: checked icons move to the bar.
/// </summary>
public partial class TrayOverflowPanel : PanelWindow
{
    private const double IconsWidth = 232, ChoicesWidth = 320;
    private readonly NotificationArea? _tray;

    public TrayOverflowPanel(NotificationArea? tray)
    {
        Kind = PanelKind.TrayOverflow;
        _tray = tray;
        InitializeComponent();
        CustomizeLabel.Text = Strings.TrayCustomize;
        CustomizeTitle.Text = Strings.TrayCustomizeTitle;
        CustomizeHint.Text = Strings.TrayCustomizeHint;
        EmptyText.Text = Strings.TrayEmpty;
        BackGlyph.Text = "";
        BackButton.ToolTip = Strings.Back;
        if (tray is not null)
        {
            Icons.ItemsSource = TrayIcons.OverflowIcons(tray);
            ((System.Collections.Specialized.INotifyCollectionChanged)Icons.Items).CollectionChanged += (_, _) => UpdateEmpty();
        }
        UpdateEmpty();
    }

    private void UpdateEmpty() => EmptyText.Visibility = Icons.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    protected override void OnOpening() => ShowIcons();

    protected override bool OnEscape()
    {
        if (!CustomizePage.IsVisible) return false;
        ShowIcons();
        return true;
    }

    private void ShowIcons()
    {
        CustomizePage.Visibility = Visibility.Collapsed;
        IconsPage.Visibility = Visibility.Visible;
        Width = IconsWidth;
        UpdateEmpty();
    }

    /// <summary>Opens straight on the "choose icons" page (from the arrow's right-click).</summary>
    public void ShowChoices()
    {
        IconsPage.Visibility = Visibility.Collapsed;
        CustomizePage.Visibility = Visibility.Visible;
        Width = ChoicesWidth;
        ChoiceList.Children.Clear();
        if (_tray is null) return;
        foreach (var icon in TrayIcons.AllIcons(_tray).OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Image { Source = icon.Icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 10, 0) });
            row.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(icon.Title) ? System.IO.Path.GetFileNameWithoutExtension(icon.Path ?? "") : FirstLine(icon.Title),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 220,
                VerticalAlignment = VerticalAlignment.Center,
            });
            var box = new CheckBox
            {
                Content = row,
                IsChecked = TrayIcons.IsOnBar(icon),
                Margin = new Thickness(4, 2, 4, 2),
                ToolTip = Strings.TrayShowOnBar,
                Foreground = TextBrush,
            };
            box.Checked += (_, _) => TrayIcons.SetOnBar(icon, true);
            box.Unchecked += (_, _) => TrayIcons.SetOnBar(icon, false);
            ChoiceList.Children.Add(box);
        }
        if (ChoiceList.Children.Count == 0)
            ChoiceList.Children.Add(new TextBlock { Text = Strings.TrayEmpty, Style = (Style)FindResource("Subtle"), Margin = new Thickness(4) });
    }

    private static string FirstLine(string text) => text.Split('\n')[0].Trim();

    private void OnCustomizeClick(object sender, RoutedEventArgs e) => ShowChoices();

    private void OnBackClick(object sender, RoutedEventArgs e) => ShowIcons();

    private void OnIconMouseDown(object sender, MouseButtonEventArgs e) => TrayIcons.MouseDown(sender, e);

    private void OnIconMouseUp(object sender, MouseButtonEventArgs e) => TrayIcons.MouseUp(sender, e);

    private void OnIconMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is Border border) border.Background = HoverBrush;
        TrayIcons.MouseEnter(sender);
    }

    private void OnIconMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is Border border) border.Background = Brushes.Transparent;
        TrayIcons.MouseLeave(sender);
    }

    private void OnIconMouseMove(object sender, MouseEventArgs e) => TrayIcons.MouseMove(sender);
}
