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
    private readonly Brush _accent;
    private readonly Brush _onAccent;
    private bool _updating;
    private WifiNetworkItem? _selected;
    private bool _wantPassword;

    public QuickSettingsPanel(SystemStatus status, NetworkStatus network)
    {
        Kind = PanelKind.QuickSettings;
        _status = status;
        _network = network;
        _accent = AccentBrush;
        _onAccent = OnAccentBrush;
        InitializeComponent();
        // A network is picked when the click ends, not when it starts: picking it opens the connect box below the
        // list and the window grows, so a press-time pick moved the list under the pointer and the release
        // landed on another network.
        object? pressed = null;
        WifiList.PreviewMouseLeftButtonDown += (_, e) =>
        {
            pressed = ItemOf(e.OriginalSource as DependencyObject)?.DataContext;
            if (pressed is not null) e.Handled = true;
        };
        WifiList.PreviewMouseLeftButtonUp += (_, e) =>
        {
            var item = ItemOf(e.OriginalSource as DependencyObject)?.DataContext;
            if (item is not null && ReferenceEquals(item, pressed)) WifiList.SelectedItem = item;
            pressed = null;
        };
        DataContext = status;

        var forward = IsRightToLeft ? "" : ""; // chevron pointing to where the page goes
        var back = IsRightToLeft ? "" : "";
        WifiChevron.Text = BluetoothChevron.Text = SoundChevron.Text = forward;
        WifiBackGlyph.Text = SoundBackGlyph.Text = back;
        MWifiChevron.Text = MBluetoothChevron.Text = MSoundChevron.Text = forward;
        if (Look.IsMaterial)
        {
            // Android's shade: wider, its own main page, no footer (battery and settings are in the header).
            Width = 372;
            Footer.Visibility = Visibility.Collapsed;
            WindowLook.ClipToRadius(MBrightnessSlider, 21);
            WindowLook.ClipToRadius(MVolumeSlider, 21);
            MWifiLabel.Text = Strings.QsWifi;
            MBluetoothLabel.Text = Strings.QsBluetooth;
            MSaverLabel.Text = Strings.QsEnergySaver;
            MDndLabel.Text = Strings.QsDnd;
            MDarkLabel.Text = Strings.QsDarkMode;
            MSoundLabel.Text = Strings.QsSound;
            MSettingsButton.ToolTip = Strings.QsSettings;
            MNewDeskButton.ToolTip = Strings.NewDeskSettings;
            MPowerButton.ToolTip = Strings.StartPower;
            MSoundMore.ToolTip = Strings.QsSoundPage;
            MWifiMore.ToolTip = Strings.QsMoreWifi;
            MBluetoothMore.ToolTip = Strings.QsBluetoothSettings;
            MSoundToggle.ToolTip = Strings.QsMute;
        }
        SoundMore.ToolTip = Strings.QsSoundPage;
        MuteButton.ToolTip = Strings.QsMute;
        BluetoothMore.ToolTip = Strings.QsBluetoothSettings;
        WifiMore.ToolTip = Strings.QsMoreWifi;

        status.PropertyChanged += (_, _) => { if (IsVisible) UpdateFromStatus(); };
        network.PropertyChanged += (_, _) => { if (IsVisible) UpdateTiles(); };
        DoNotDisturb.Changed += () => { if (IsVisible) UpdateTiles(); };
        RadioSwitch.Changed += () => Dispatcher.BeginInvoke(() => { if (IsVisible) UpdateTiles(); });
    }

    // ---- Opening ----

    private FrameworkElement Home => Look.IsMaterial ? MaterialPage : MainPage;

    protected override void OnOpening()
    {
        ShowPage(Home);
        var now = DateTime.Now;
        MTime.Text = now.ToString("t", CultureInfo.CurrentCulture);
        MDate.Text = now.ToString("dddd, d MMMM", CultureInfo.CurrentCulture);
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
        BrightnessRow.Visibility = MBrightnessRow.Visibility = brightness is null ? Visibility.Collapsed : Visibility.Visible;
        if (brightness is { } b) BrightnessSlider.Value = MBrightnessSlider.Value = b;
        _updating = false;
    }

    protected override bool OnEscape()
    {
        if (Home.IsVisible) return false;
        ShowPage(Home);
        return true;
    }

    private void ShowPage(FrameworkElement page)
    {
        foreach (var p in new FrameworkElement[] { MainPage, MaterialPage, WifiPage, SoundPage })
            p.Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => ShowPage(Home);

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

        var dark = !Look.IsLight;
        DarkButton.Background = dark ? _accent : CardBrush;
        DarkGlyph.Foreground = dark ? _onAccent : TextBrush;
        DarkLabel.Text = Strings.QsDarkMode;
        DarkButton.ToolTip = $"{Strings.QsDarkMode}: {(dark ? Strings.QsOn : Strings.QsOff)}";

        var quiet = DoNotDisturb.IsOn;
        DndButton.Background = quiet ? _accent : CardBrush;
        DndGlyph.Foreground = quiet ? _onAccent : TextBrush;
        DndLabel.Text = quiet && UiSettings.Current.DndUntil != DateTime.MaxValue ? DoNotDisturb.StateText : Strings.QsDnd;
        DndButton.ToolTip = $"{Strings.QsDnd}: {DoNotDisturb.StateText}";

        if (!Look.IsMaterial) return;
        SetMaterialTile(MDndTile, quiet, DoNotDisturb.StateText, MDndGlyph, MDndLabel, MDndState, null);
        SetMaterialTile(MDarkTile, dark, dark ? Strings.QsOn : Strings.QsOff, MDarkGlyph, MDarkLabel, MDarkState, null);
        SetMaterialTile(MWifiTile, wifiOn, _network.WifiName ?? (wifiOn ? Strings.QsOn : Strings.QsOff), MWifiGlyph, MWifiLabel, MWifiState, MWifiChevron);
        SetMaterialTile(MBluetoothTile, btOn, btOn ? Strings.QsOn : Strings.QsOff, MBluetoothGlyph, MBluetoothLabel, MBluetoothState, MBluetoothChevron);
        MSaverTile.Visibility = MBatteryChip.Visibility = _status.HasBattery ? Visibility.Visible : Visibility.Collapsed;
        SetMaterialTile(MSaverTile, _status.BatterySaver, _status.BatterySaver ? Strings.QsOn : Strings.QsOff, null, MSaverLabel, MSaverState, null);
        MSaverIcon.Foreground = _status.BatterySaver ? _onAccent : TextBrush;
        MSaverIcon.Knockout = _status.BatterySaver ? _accent : TileOffBrush;
        var soundOn = _status.HasSound && !_status.Muted;
        SetMaterialTile(MSoundTile, soundOn, !_status.HasSound ? Strings.SoundNone : _status.Muted ? Strings.QsMuted
            : _status.Volume.ToString("0", CultureInfo.CurrentCulture) + "%", null, MSoundLabel, MSoundState, MSoundChevron);
        MSoundIcon.Foreground = soundOn ? _onAccent : TextBrush;
        MSoundIcon.Level = _status.VolumeWaves;
        MSoundIcon.Muted = _status.Muted;
    }

    /// <summary>An Android tile: the whole rounded tile in the accent colour when on.</summary>
    private void SetMaterialTile(Border tile, bool on, string state, TextBlock? glyph, TextBlock label, TextBlock stateText, TextBlock? chevron)
    {
        tile.Background = on ? _accent : TileOffBrush;
        var fore = on ? _onAccent : TextBrush;
        label.Foreground = fore;
        stateText.Foreground = on ? _onAccent : SubtleBrush;
        stateText.Text = state;
        tile.ToolTip = $"{label.Text}: {state}";
        if (glyph is not null) glyph.Foreground = fore;
        if (chevron is not null) chevron.Foreground = fore;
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

    /// <summary>Dark or light for Windows (apps and the system) and NewDesk, which follows Windows from then on.</summary>
    private void OnDarkClick(object sender, RoutedEventArgs e)
    {
        var light = !Look.IsLight;
        WindowsColors.SetLight(light);
        UiSettings.Current.ColorMode = ColorMode.System;
        UiSettings.Save();
        Theme.Reload();
    }

    /// <summary>Do not disturb: off with one click, on after choosing for how long.</summary>
    private void OnDndClick(object sender, RoutedEventArgs e)
    {
        if (DoNotDisturb.IsOn)
        {
            DoNotDisturb.Set(null);
            return;
        }
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (text, until) in DoNotDisturb.Choices())
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => DoNotDisturb.Set(until);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void OnSaverClick(object sender, RoutedEventArgs e) => OpenAndClose("ms-settings:batterysaver");

    private void OnBatteryClick(object sender, RoutedEventArgs e) => OpenAndClose("ms-settings:batterysaver");

    private void OnSettingsClick(object sender, RoutedEventArgs e) => OpenAndClose("ms-settings:");

    private void OnNewDeskSettingsClick(object sender, RoutedEventArgs e)
    {
        HidePanel(fromDeactivate: false);
        ((App)Application.Current).OpenSettings();
    }

    /// <summary>Android's power button in the shade: lock, sleep, restart, shut down.</summary>
    private void OnPowerClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Add(string text, Action action)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => { HidePanel(fromDeactivate: false); action(); };
            menu.Items.Add(item);
        }
        Add(Strings.PowerLock, Power.Lock);
        Add(Strings.PowerSleep, Power.Sleep);
        Add(Strings.PowerRestart, Power.Restart);
        Add(Strings.PowerShutDown, Power.ShutDown);
        menu.IsOpen = true;
    }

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
        if (!MVolumeSlider.IsMouseCaptureWithin) MVolumeSlider.Value = _status.Volume;
        _updating = false;
        MVolumeSlider.IsEnabled = _status.HasSound;
        MVolumeText.Text = _status.Volume.ToString("0", CultureInfo.CurrentCulture);
        MVolumeText.Foreground = _status.Volume > 85 ? _onAccent : TextBrush;
        MVolumeIcon.Level = _status.VolumeWaves;
        MVolumeIcon.Muted = _status.Muted;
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
        DeviceArea.Visibility = DeviceMessage.Visibility = Visibility.Collapsed;
        DeviceName.Visibility = Visibility.Visible;
        ShowPage(SoundPage);
        _ = LoadDevicesAsync();
    }

    /// <summary>The speakers and headphones to choose from (read on a worker: a Bluetooth one can take a moment to answer).</summary>
    private async Task LoadDevicesAsync() => ShowDevices(await Task.Run(Audio.Outputs));

    /// <summary>For the screenshots: the sound page with devices to choose from.</summary>
    internal void ShowDevicesForScreenshot()
    {
        ShowPage(SoundPage);
        ShowDevices([new("a", "רמקולים (Realtek Audio)", true), new("b", "אוזניות (Bluetooth)", false), new("c", "מסך (HDMI)", false)]);
    }

    private void ShowDevices(IReadOnlyList<Audio.Output> devices)
    {
        DeviceList.Children.Clear();
        foreach (var device in devices)
        {
            var row = new DockPanel();
            var check = new TextBlock { Text = device.IsDefault ? "\uE73E" : "", FontFamily = (FontFamily)FindResource("IconFont"), Width = 26, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(check, Dock.Left);
            row.Children.Add(check);
            row.Children.Add(new TextBlock { Text = device.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = device.IsDefault ? FontWeights.SemiBold : FontWeights.Normal });
            var button = new Button { Style = (Style)FindResource("FlatButton"), HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = row, ToolTip = device.Name };
            button.Click += async (_, _) => await UseDeviceAsync(device);
            DeviceList.Children.Add(button);
        }
        // With only one there is nothing to choose: its name is enough.
        DeviceArea.Visibility = devices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        DeviceName.Visibility = devices.Count > 1 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task UseDeviceAsync(Audio.Output device)
    {
        if (device.IsDefault) return;
        var done = await Task.Run(() => Audio.UseOutput(device.Id));
        DeviceMessage.Text = Strings.QsOutputFailed;
        DeviceMessage.Visibility = done ? Visibility.Collapsed : Visibility.Visible;
        await LoadDevicesAsync();
        _status.RefreshSound();
        // The mixer belongs to the speakers in use.
        Mixer.ItemsSource = Audio.Sessions().Select(s => new MixerItem(s)).OrderBy(m => m.Name == Strings.QsSystemSounds).ToList();
        NoApps.Visibility = Mixer.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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

    private ListBoxItem? ItemOf(DependencyObject? source)
    {
        for (var d = source; d is not null && d != WifiList; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is ListBoxItem item) return item;
        return null;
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
                ShowPage(Home);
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
