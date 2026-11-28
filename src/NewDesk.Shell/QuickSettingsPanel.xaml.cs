using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>One program in the volume mixer.</summary>
public sealed class MixerItem : INotifyPropertyChanged
{
    private readonly AudioSession _session;

    internal MixerItem(AudioSession session)
    {
        _session = session;
        Name = session.IsSystemSounds ? Strings.QsSystemSounds : session.Name;
        Icon = session.ExePath is { } path ? PinService.IconOf(new PinnedApp(path, null, path, "")) : null;
    }

    public string Name { get; }
    public ImageSource? Icon { get; }

    public double Level
    {
        get => Math.Round(_session.Level * 100);
        set
        {
            _session.Level = (float)(value / 100);
            if (value > 0 && _session.Muted) _session.Muted = false;
            Changed();
        }
    }

    public bool Muted => _session.Muted;
    public int Waves => StatusLevels.VolumeWaves(Level / 100, Muted);

    public void ToggleMute()
    {
        _session.Muted = !_session.Muted;
        Changed();
    }

    private void Changed()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Muted)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Waves)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// NewDesk's quick settings: Wi-Fi and Bluetooth switches, energy saver, brightness, volume with a
/// per-program mixer, battery. Pages for the Wi-Fi list and the mixer open inside the panel.
/// </summary>
public partial class QuickSettingsPanel : PanelWindow
{
    private readonly SystemStatus _status;
    private readonly NetworkStatus _network;
    private readonly Brush _accent = SystemColors.HighlightBrush;
    private readonly Brush _onAccent = Brushes.White;
    private bool _updating;
    private WifiNetworkItem? _selected;
    private bool _wantPassword;

    public QuickSettingsPanel(SystemStatus status, NetworkStatus network)
    {
        Kind = PanelKind.QuickSettings;
        _status = status;
        _network = network;
        InitializeComponent();
        DataContext = status;

        var forward = IsRightToLeft ? "" : ""; // chevron pointing to where the page goes
        var back = IsRightToLeft ? "" : "";
        WifiChevron.Text = BluetoothChevron.Text = SoundChevron.Text = forward;
        WifiBackGlyph.Text = SoundBackGlyph.Text = back;
        SoundMore.ToolTip = Strings.QsSoundPage;
        MuteButton.ToolTip = Strings.QsMute;
        BluetoothMore.ToolTip = Strings.QsBluetoothSettings;
        WifiMore.ToolTip = Strings.QsMoreWifi;

        status.PropertyChanged += (_, _) => { if (IsVisible) UpdateFromStatus(); };
        network.PropertyChanged += (_, _) => { if (IsVisible) UpdateTiles(); };
        RadioSwitch.Changed += () => Dispatcher.BeginInvoke(() => { if (IsVisible) UpdateTiles(); });
    }

    // ---- Opening ----

    protected override void OnOpening()
    {
        ShowPage(MainPage);
        _status.RefreshSound();
        _status.RefreshPower();
        UpdateFromStatus();
        UpdateTiles();
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        await RadioSwitch.LoadAsync();
        UpdateTiles();
        var brightness = await Brightness.ReadAsync();
        _updating = true;
        BrightnessRow.Visibility = brightness is null ? Visibility.Collapsed : Visibility.Visible;
        if (brightness is { } b) BrightnessSlider.Value = b;
        _updating = false;
    }

    protected override bool OnEscape()
    {
        if (MainPage.IsVisible) return false;
        ShowPage(MainPage);
        return true;
    }

    private void ShowPage(FrameworkElement page)
    {
        foreach (var p in new FrameworkElement[] { MainPage, WifiPage, SoundPage })
            p.Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => ShowPage(MainPage);

    // ---- Tiles ----

    private void UpdateTiles()
    {
        var wifiOn = RadioSwitch.HasWifi ? RadioSwitch.WifiOn : _network.IconKind == StatusIconKind.Wifi;
        SetTile(WifiToggle, WifiMore, WifiGlyph, wifiOn);
        WifiLabel.Text = _network.WifiName ?? (wifiOn ? Strings.QsWifi : Strings.QsOff);
        WifiLabel.ToolTip = WifiLabel.Text;

        var btOn = RadioSwitch.BluetoothOn;
        SetTile(BluetoothToggle, BluetoothMore, BluetoothGlyph, btOn);
        BluetoothLabel.Text = Strings.QsBluetooth;
        BluetoothToggle.ToolTip = $"{Strings.QsBluetooth}: {(btOn ? Strings.QsOn : Strings.QsOff)}";
        WifiToggle.ToolTip = $"{Strings.QsWifi}: {(wifiOn ? Strings.QsOn : Strings.QsOff)}";

        SaverTile.Visibility = _status.HasBattery ? Visibility.Visible : Visibility.Hidden;
        SaverButton.Background = _status.BatterySaver ? _accent : CardBrush;
        SaverIcon.Foreground = _status.BatterySaver ? _onAccent : TextBrush;
        SaverIcon.Knockout = _status.BatterySaver ? _accent : CardBrush;
        SaverLabel.Text = Strings.QsEnergySaver;
        SaverButton.ToolTip = $"{Strings.QsEnergySaver}: {(_status.BatterySaver ? Strings.QsOn : Strings.QsOff)}";
    }

    private void SetTile(Button toggle, Button more, TextBlock glyph, bool on)
    {
        toggle.Background = more.Background = on ? _accent : CardBrush;
        glyph.Foreground = on ? _onAccent : TextBrush;
        if (more.Content is TextBlock chevron) chevron.Foreground = on ? _onAccent : TextBrush;
    }

    private async void OnWifiToggle(object sender, RoutedEventArgs e)
    {
        await RadioSwitch.LoadAsync();
        if (!RadioSwitch.HasWifi || !await RadioSwitch.SetWifiAsync(!RadioSwitch.WifiOn))
        {
            OpenAndClose("ms-settings:network-wifi");
            return;
        }
        UpdateTiles();
    }

    private async void OnBluetoothToggle(object sender, RoutedEventArgs e)
    {
        await RadioSwitch.LoadAsync();
        if (!RadioSwitch.HasBluetooth || !await RadioSwitch.SetBluetoothAsync(!RadioSwitch.BluetoothOn))
        {
            OpenAndClose("ms-settings:bluetooth");
            return;
        }
        UpdateTiles();
    }

    private void OnBluetoothMore(object sender, RoutedEventArgs e) => OpenAndClose("ms-settings:bluetooth");

    private void OnSaverClick(object sender, RoutedEventArgs e) => OpenAndClose("ms-settings:batterysaver");

    private void OnBatteryClick(object sender, RoutedEventArgs e) => OpenAndClose("ms-settings:batterysaver");

    private void OnSettingsClick(object sender, RoutedEventArgs e) => OpenAndClose("ms-settings:");

    // ---- Brightness and volume ----

    private void OnBrightnessChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updating) Brightness.Set((int)Math.Round(e.NewValue));
    }

    private void UpdateFromStatus()
    {
        _updating = true;
        // Don't fight the user's finger: while the slider is being dragged, it wins.
        if (!VolumeSlider.IsMouseCaptureWithin) VolumeSlider.Value = _status.Volume;
        _updating = false;
        VolumeSlider.IsEnabled = MuteButton.IsEnabled = _status.HasSound;
        VolumeText.Text = _status.Volume.ToString("0", CultureInfo.CurrentCulture);
        VolumeIcon.Level = _status.VolumeWaves;
        VolumeIcon.Muted = _status.Muted;
        VolumeSlider.ToolTip = _status.VolumeTooltip;
        DeviceName.Text = _status.SoundDevice ?? Strings.SoundNone;
        UpdateTiles();
    }

    private void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating) return;
        _status.SetVolume(Math.Round(e.NewValue));
    }

    private void OnMuteClick(object sender, RoutedEventArgs e) => _status.ToggleMute();

    private void OnSoundMore(object sender, RoutedEventArgs e)
    {
        Mixer.ItemsSource = Audio.Sessions().Select(s => new MixerItem(s)).OrderBy(m => m.Name == Strings.QsSystemSounds).ToList();
        NoApps.Visibility = Mixer.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _status.RefreshSound();
        DeviceName.Text = _status.SoundDevice ?? Strings.SoundNone;
        ShowPage(SoundPage);
    }

    private void OnMixerMuteClick(object sender, RoutedEventArgs e) => ((sender as FrameworkElement)?.DataContext as MixerItem)?.ToggleMute();

    private void OnSoundSettings(object sender, RoutedEventArgs e) => OpenAndClose("ms-settings:sound");

    // ---- Wi-Fi page ----

    private async void OnWifiMore(object sender, RoutedEventArgs e)
    {
        ShowPage(WifiPage);
        WifiAction.Visibility = Visibility.Collapsed;
        LocationSettings.Visibility = Visibility.Collapsed;
        WifiList.ItemsSource = null;
        await RadioSwitch.LoadAsync();
        if (RadioSwitch.HasWifi && !RadioSwitch.WifiOn)
        {
            ShowWifiMessage(Strings.WifiOff);
            return;
        }
        ShowWifiMessage(Strings.WifiScanning);
        var networks = await WifiNetworks.ScanAsync();
        if (!WifiPage.IsVisible) return;
        // Without location permission Windows may also just answer with an empty list.
        if (networks is null || networks.Count == 0)
        {
            ShowWifiMessage(Strings.WifiNoAccess);
            LocationSettings.Visibility = Visibility.Visible;
            return;
        }
        ShowWifiMessage(null);
        WifiList.ItemsSource = networks;
    }

    private void ShowWifiMessage(string? text)
    {
        WifiMessage.Text = text ?? "";
        WifiMessage.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnWifiSelected(object sender, SelectionChangedEventArgs e)
    {
        _selected = WifiList.SelectedItem as WifiNetworkItem;
        _wantPassword = false;
        if (_selected is null)
        {
            WifiAction.Visibility = Visibility.Collapsed;
            return;
        }
        WifiAction.Visibility = Visibility.Visible;
        WifiActionName.Text = _selected.Name;
        WifiPasswordArea.Visibility = Visibility.Collapsed;
        WifiPassword.Clear();
        WifiActionStatus.Visibility = Visibility.Collapsed;
        WifiActionButton.Content = _selected.IsConnected ? Strings.WifiDisconnect : Strings.WifiConnect;
        WifiActionButton.IsEnabled = true;
    }

    private void OnPasswordKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        OnWifiAction(sender, e);
    }

    private async void OnWifiAction(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } network) return;
        if (network.IsConnected)
        {
            await WifiNetworks.DisconnectAsync();
            OnWifiMore(sender, e);
            return;
        }
        var password = _wantPassword ? WifiPassword.Password : null;
        if (_wantPassword && string.IsNullOrEmpty(password)) return;
        WifiActionButton.IsEnabled = false;
        SetActionStatus(Strings.WifiConnecting);
        var result = await WifiNetworks.ConnectAsync(network, password);
        WifiActionButton.IsEnabled = true;
        switch (result)
        {
            case WifiNetworks.ConnectResult.Connected:
                SetActionStatus(null);
                _network.Refresh();
                ShowPage(MainPage);
                UpdateTiles();
                break;
            case WifiNetworks.ConnectResult.NeedsPassword:
                SetActionStatus(_wantPassword ? Strings.WifiWrongPassword : null);
                _wantPassword = true;
                WifiPasswordArea.Visibility = Visibility.Visible;
                WifiActionButton.Content = Strings.WifiNext;
                WifiPassword.Focus();
                break;
            default:
                SetActionStatus(Strings.WifiFailed);
                break;
        }
    }

    private void SetActionStatus(string? text)
    {
        WifiActionStatus.Text = text ?? "";
        WifiActionStatus.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnLocationSettings(object sender, RoutedEventArgs e) => OpenAndClose("ms-settings:privacy-location");

    private void OnMoreWifi(object sender, RoutedEventArgs e) => OpenAndClose("ms-settings:network-wifi");

    private void OnWindowsWifiList(object sender, RoutedEventArgs e) => OpenAndClose("ms-availablenetworks:");
}
