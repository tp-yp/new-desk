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

    /// <summary>How long the pop-up stays from now on.</summary>
    protected void ShownFor(TimeSpan time) => _hide.Interval = time;
}

/// <summary>
/// The volume and brightness indicator (what Explorer shows for the volume and brightness keys), at the
/// bottom middle of the screen: an icon, a bar, the number. Better than Windows' own: the bar can be dragged
/// or turned with the mouse wheel, and a click on the icon mutes (volume).
/// </summary>
internal sealed class LevelPopup : ShellPopup
{
    public enum Kind { Volume, Brightness }

    private readonly TextBlock _icon = new() { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 18, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
    private readonly Slider _bar = new() { Width = 180, Minimum = 0, Maximum = 100, Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true, Focusable = false };
    private readonly TextBlock _value = new() { Width = 30, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
    private Kind _kind;
    private bool _muted, _updating;

    public LevelPopup() : base(TimeSpan.FromSeconds(2))
    {
        var theme = Theme.Current;
        _icon.Foreground = _value.Foreground = theme.Text;
        _bar.Foreground = theme.Accent;
        var row = new StackPanel { Orientation = Orientation.Horizontal, FlowDirection = FlowDirection.LeftToRight };
        row.Children.Add(_icon);
        row.Children.Add(_bar);
        row.Children.Add(_value);
        var card = Card(row);
        card.CornerRadius = new CornerRadius(theme.IsMaterial ? 26 : 22);
        card.Padding = new Thickness(18, 10, 14, 10);
        Content = card;
        _bar.ValueChanged += (_, e) =>
        {
            if (_updating) return;
            var percent = (int)Math.Round(e.NewValue);
            _value.Text = percent.ToString(System.Globalization.CultureInfo.CurrentCulture);
            if (_kind == Kind.Volume)
            {
                if (_muted) { Audio.SetMute(false); _muted = false; }
                Audio.SetLevel(percent / 100f);
            }
            else Brightness.Set(percent);
            _icon.Text = IconFor(percent);
        };
        MouseWheel += (_, e) =>
        {
            _bar.Value = Math.Clamp(_bar.Value + (e.Delta > 0 ? 2 : -2), 0, 100);
            e.Handled = true;
        };
        _icon.MouseLeftButtonUp += (_, _) =>
        {
            if (_kind != Kind.Volume || Audio.Read() is not { } now) return;
            Audio.SetMute(!now.Muted);
            ShowLevel(now.Level, !now.Muted);
        };
    }

    private string IconFor(int percent) => _kind == Kind.Brightness
        ? (percent < 50 ? "\uEC8A" : "\uE706")
        : _muted || percent == 0 ? "\uE74F" : percent < 34 ? "\uE993" : percent < 67 ? "\uE994" : "\uE995";

    public void ShowLevel(float level, bool muted) => ShowAs(Kind.Volume, (int)Math.Round(level * 100), muted);

    public void ShowBrightness(int percent) => ShowAs(Kind.Brightness, percent, false);

    private void ShowAs(Kind kind, int percent, bool muted)
    {
        _kind = kind;
        _muted = muted;
        _updating = true;
        _bar.Value = muted ? 0 : percent;
        _updating = false;
        _value.Text = percent.ToString(System.Globalization.CultureInfo.CurrentCulture);
        _icon.Text = IconFor(percent);
        _icon.ToolTip = kind == Kind.Volume ? Strings.OsdMuteHint : null;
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
        var header = new DockPanel { LastChildFill = true };
        // An X to close the pop-up, like Windows' own (the notification stays in the clock's panel).
        var close = new Button
        {
            Content = new TextBlock { Text = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11, Foreground = theme.SubtleText },
            Width = 26, Height = 26, Padding = new Thickness(0), Margin = new Thickness(8, -4, -6, 0), Cursor = Cursors.Arrow,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false, ToolTip = Strings.NotifClosePopup,
            Template = CloseTemplate(theme),
        };
        close.Click += (_, e) =>
        {
            e.Handled = true;
            Hide();
        };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var who = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        who.Children.Add(_appIcon);
        who.Children.Add(_app);
        header.Children.Add(who);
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

    /// <summary>A round button that lights up under the mouse.</summary>
    private static ControlTemplate CloseTemplate(ShellTheme theme)
    {
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border), "Back");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(13));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        template.VisualTree = border;
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, theme.Hover, "Back"));
        template.Triggers.Add(hover);
        return template;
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
        ShownFor(TimeSpan.FromSeconds(Math.Clamp(UiSettings.Current.PopupSeconds, 1, 120)));
        // Hebrew: the right corner, where the clock is.
        ShowFor((area, size) => new Point(area.Right - size.Width - 4, area.Bottom - size.Height - 4));
    }
}

/// <summary>
/// What Explorer does for the volume keys: changes the volume and shows the indicator. The keyboard's keys
/// come from NewDesk's keyboard hook; other devices' (a mouse's or a remote's) come as a "shell hook" message,
/// which Windows sends the shell when the program in front does not use the key. Only while NewDesk is the
/// only shell, so the volume never changes twice.
/// </summary>
internal sealed class VolumeKeys : IDisposable
{
    private const int HSHELL_APPCOMMAND = 12;
    private const int APPCOMMAND_VOLUME_MUTE = 8, APPCOMMAND_VOLUME_DOWN = 9, APPCOMMAND_VOLUME_UP = 10;
    private readonly HwndSource _window;
    private readonly int _shellHookMessage;

    /// <summary>The indicator, shared with the brightness keys.</summary>
    public static LevelPopup Popup => _popup ??= new LevelPopup();
    private static LevelPopup? _popup;

    /// <summary>Forgets the indicator (the look changed: the next one is made in the new look).</summary>
    public static void ResetPopup()
    {
        _popup?.Close();
        _popup = null;
    }

    public VolumeKeys()
    {
        _window = new HwndSource(new HwndSourceParameters("NewDesk volume keys") { Width = 0, Height = 0, WindowStyle = 0 });
        _shellHookMessage = (int)RegisterWindowMessage("SHELLHOOK");
        _window.AddHook(OnMessage);
        if (!RegisterShellHookWindow(_window.Handle)) Log.Write("Volume keys: the shell hook could not be registered.");
        else Log.Write("Volume keys: NewDesk answers them.");
    }

    /// <summary>A volume key from the keyboard (virtual key 0xAD mute, 0xAE down, 0xAF up), on the UI thread.</summary>
    public static void Key(uint vk) => Step(vk switch { 0xAD => APPCOMMAND_VOLUME_MUTE, 0xAE => APPCOMMAND_VOLUME_DOWN, _ => APPCOMMAND_VOLUME_UP });

    private static bool Step(int command)
    {
        if (Audio.Read() is not { } now) return false;
        switch (command)
        {
            case APPCOMMAND_VOLUME_MUTE:
                Audio.SetMute(!now.Muted);
                break;
            case APPCOMMAND_VOLUME_UP:
                if (now.Muted) Audio.SetMute(false);
                Audio.SetLevel(MathF.Min(1f, MathF.Round(now.Level * 50 + 1) / 50));
                break;
            case APPCOMMAND_VOLUME_DOWN:
                Audio.SetLevel(MathF.Max(0f, MathF.Round(now.Level * 50 - 1) / 50));
                break;
        }
        if (Audio.Read() is { } after) Popup.ShowLevel(after.Level, after.Muted);
        return true;
    }

    private nint OnMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg != _shellHookMessage || (int)wParam != HSHELL_APPCOMMAND) return 0;
        var command = (int)(((long)lParam >> 16) & 0x0FFF);
        if (command is not (APPCOMMAND_VOLUME_MUTE or APPCOMMAND_VOLUME_DOWN or APPCOMMAND_VOLUME_UP)) return 0;
        if (!Step(command)) return 0;
        handled = true;
        return 1;
    }

    public void Dispose()
    {
        DeregisterShellHookWindow(_window.Handle);
        _window.Dispose();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool RegisterShellHookWindow(nint hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DeregisterShellHookWindow(nint hwnd);
}

/// <summary>
/// The brightness indicator: a laptop's brightness keys are answered by the computer itself, and Explorer only
/// shows the indicator, by watching for brightness changes. NewDesk does the same (Windows' WMI brightness
/// event; no admin). Not shown while the quick settings' own brightness slider is in use, nor when the
/// screen dims by itself after a while without use.
/// </summary>
internal sealed class BrightnessKeys : IDisposable
{
    private readonly System.Management.ManagementEventWatcher? _watcher;

    public BrightnessKeys(Dispatcher dispatcher, Func<bool> quiet)
    {
        try
        {
            _watcher = new System.Management.ManagementEventWatcher(
                new System.Management.ManagementScope(@"root\WMI"),
                new System.Management.EventQuery("SELECT * FROM WmiMonitorBrightnessEvent"));
            _watcher.EventArrived += (_, e) =>
            {
                if (e.NewEvent?["Brightness"] is not byte value) return;
                dispatcher.BeginInvoke(() =>
                {
                    // Windows dims the screen by itself after a while without use: no indicator for that.
                    if (quiet() || PasteKeys.IdleTime() > TimeSpan.FromSeconds(10)) return;
                    try { VolumeKeys.Popup.ShowBrightness(value); }
                    catch (Exception ex) { Log.Write($"Brightness indicator failed: {ex.Message}"); }
                });
            };
            _watcher.Start();
            Log.Write("Brightness keys: NewDesk shows the indicator.");
        }
        catch (Exception ex) when (ex is System.Management.ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            // No built-in screen (a desktop PC): no brightness keys either.
            Log.Write($"Brightness keys: not available here ({ex.Message}).");
            _watcher = null;
        }
    }

    public void Dispose()
    {
        try { _watcher?.Stop(); } catch (Exception) { }
        _watcher?.Dispose();
    }
}
