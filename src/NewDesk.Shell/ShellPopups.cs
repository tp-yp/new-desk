using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// A small pop-up that never takes the keyboard and closes by itself: the volume indicator and new
/// notifications, which Explorer shows when it is the shell. Only used while NewDesk is the only shell.
/// </summary>
internal class ShellPopup : Window
{
    private readonly DispatcherTimer _hide;

    protected ShellPopup(TimeSpan shownFor)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        FlowDirection = FlowDirection.RightToLeft;
        FontFamily = SystemFonts.MessageFontFamily;
        _hide = new DispatcherTimer { Interval = shownFor };
        _hide.Tick += (_, _) => { _hide.Stop(); Hide(); };
        SourceInitialized += (_, _) => NoActivate.Apply(new WindowInteropHelper(this).Handle);
        MouseEnter += (_, _) => _hide.Stop();
        MouseLeave += (_, _) => _hide.Start();
    }

    protected static Border Card(UIElement child)
    {
        var theme = Theme.Current;
        return new Border
        {
            Background = theme.SolidMenu,
            BorderBrush = theme.MenuBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(theme.IsMaterial ? 22 : 10),
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(12),
            Child = child,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = 0.25 },
        };
    }

    /// <summary>Shows the pop-up (again) and restarts its timer.</summary>
    protected void ShowFor(Func<Rect, Size, Point> place)
    {
        if (!IsVisible) Show();
        UpdateLayout();
        var area = SystemParameters.WorkArea;
        var at = place(area, new Size(ActualWidth, ActualHeight));
        Left = at.X;
        Top = at.Y;
        _hide.Stop();
        _hide.Start();
    }
}

/// <summary>The volume indicator for the volume keys, at the bottom middle of the screen.</summary>
internal sealed class VolumePopup : ShellPopup
{
    private readonly TextBlock _icon = new() { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 18, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressBar _bar = new() { Width = 160, Height = 4, Minimum = 0, Maximum = 100, Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _value = new() { Width = 30, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };

    public VolumePopup() : base(TimeSpan.FromSeconds(2))
    {
        var theme = Theme.Current;
        _icon.Foreground = _value.Foreground = theme.Text;
        _bar.Foreground = theme.Accent;
        var row = new StackPanel { Orientation = Orientation.Horizontal, FlowDirection = FlowDirection.LeftToRight };
        row.Children.Add(_icon);
        row.Children.Add(_bar);
        row.Children.Add(_value);
        Content = Card(row);
    }

    public void ShowLevel(float level, bool muted)
    {
        var percent = (int)Math.Round(level * 100);
        _bar.Value = muted ? 0 : percent;
        _value.Text = percent.ToString(System.Globalization.CultureInfo.CurrentCulture);
        _icon.Text = muted || percent == 0 ? "" : percent < 34 ? "" : percent < 67 ? "" : "";
        ShowFor((area, size) => new Point(area.Left + (area.Width - size.Width) / 2, area.Bottom - size.Height - 24));
    }
}

/// <summary>A new notification, at the bottom corner of the screen, like Windows' own pop-ups. A click opens it.</summary>
internal sealed class NotificationPopup : ShellPopup
{
    private NotificationEntry? _entry;
    private readonly Image _appIcon = new() { Width = 16, Height = 16, Margin = new Thickness(0, 0, 0, 0) };
    private readonly TextBlock _app = new() { FontSize = 12, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 2) };
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, MaxHeight = 60, TextTrimming = TextTrimming.CharacterEllipsis };

    public NotificationPopup() : base(TimeSpan.FromSeconds(6))
    {
        var theme = Theme.Current;
        _app.Foreground = theme.SubtleText;
        _title.Foreground = _text.Foreground = theme.Text;
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(_appIcon);
        header.Children.Add(_app);
        var body = new StackPanel { Width = 330 };
        body.Children.Add(header);
        body.Children.Add(_title);
        body.Children.Add(_text);
        var card = Card(body);
        card.Cursor = Cursors.Hand;
        card.MouseLeftButtonUp += (_, _) =>
        {
            Hide();
            _entry?.Activate();
        };
        card.MouseRightButtonUp += (_, _) => Hide();
        Content = card;
    }

    public void ShowEntry(NotificationEntry entry)
    {
        _entry = entry;
        _appIcon.Source = entry.AppIcon;
        _app.Text = entry.App;
        _title.Text = entry.Title;
        _text.Text = entry.Text;
        _title.Visibility = string.IsNullOrWhiteSpace(entry.Title) ? Visibility.Collapsed : Visibility.Visible;
        _text.Visibility = string.IsNullOrWhiteSpace(entry.Text) ? Visibility.Collapsed : Visibility.Visible;
        // Hebrew: the right corner, where the clock is.
        ShowFor((area, size) => new Point(area.Right - size.Width - 4, area.Bottom - size.Height - 4));
    }
}

/// <summary>
/// What Explorer does for the volume keys: Windows hands the key to the shell (a "shell hook"
/// message) when the program in front does not use it. NewDesk changes the volume and shows its
/// indicator. Only while NewDesk is the only shell, so the volume never changes twice.
/// </summary>
internal sealed class VolumeKeys : IDisposable
{
    private const int HSHELL_APPCOMMAND = 12;
    private const int APPCOMMAND_VOLUME_MUTE = 8, APPCOMMAND_VOLUME_DOWN = 9, APPCOMMAND_VOLUME_UP = 10;
    private readonly HwndSource _window;
    private readonly int _shellHookMessage;
    private VolumePopup? _popup;

    public VolumeKeys()
    {
        _window = new HwndSource(new HwndSourceParameters("NewDesk volume keys") { Width = 0, Height = 0, WindowStyle = 0 });
        _shellHookMessage = (int)RegisterWindowMessage("SHELLHOOK");
        _window.AddHook(OnMessage);
        if (!RegisterShellHookWindow(_window.Handle)) Log.Write("Volume keys: the shell hook could not be registered.");
        else Log.Write("Volume keys: NewDesk answers them.");
    }

    private nint OnMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg != _shellHookMessage || (int)wParam != HSHELL_APPCOMMAND) return 0;
        var command = (int)(((long)lParam >> 16) & 0x0FFF);
        if (command is not (APPCOMMAND_VOLUME_MUTE or APPCOMMAND_VOLUME_DOWN or APPCOMMAND_VOLUME_UP)) return 0;
        if (Audio.Read() is not { } now) return 0;
        switch (command)
        {
            case APPCOMMAND_VOLUME_MUTE:
                Audio.SetMute(!now.Muted);
                break;
            case APPCOMMAND_VOLUME_UP:
                Audio.SetLevel(MathF.Min(1f, MathF.Round(now.Level * 50 + 1) / 50));
                break;
            case APPCOMMAND_VOLUME_DOWN:
                Audio.SetLevel(MathF.Max(0f, MathF.Round(now.Level * 50 - 1) / 50));
                break;
        }
        if (Audio.Read() is { } after)
        {
            _popup ??= new VolumePopup();
            _popup.ShowLevel(after.Level, after.Muted);
        }
        handled = true;
        return 1;
    }

    public void Dispose()
    {
        DeregisterShellHookWindow(_window.Handle);
        _popup?.Close();
        _window.Dispose();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool RegisterShellHookWindow(nint hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DeregisterShellHookWindow(nint hwnd);
}
