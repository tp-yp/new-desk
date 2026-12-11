using System.ComponentModel;
using System.Globalization;
using System.Windows.Media;
using System.Windows.Threading;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Volume and battery for the bar icons and the quick settings panel. Read by polling: once a second
/// for sound (cheap, and catches changes from keyboard volume keys), every few seconds for the battery.
/// </summary>
public sealed class SystemStatus : INotifyPropertyChanged, IDisposable
{
    private readonly DispatcherTimer _sound;
    private readonly DispatcherTimer _power;
    private int _tick;

    public SystemStatus(Dispatcher dispatcher)
    {
        _sound = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _sound.Tick += (_, _) => RefreshSoundInBackground();
        _power = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(5) };
        _power.Tick += (_, _) => RefreshPower();
        RefreshSoundInBackground();
        RefreshPower();
        _sound.Start();
        _power.Start();
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    // ---- Sound ----

    public bool HasSound { get; private set; }
    /// <summary>0-100.</summary>
    public double Volume { get; private set; }
    public bool Muted { get; private set; }
    public int VolumeWaves { get; private set; }
    public string? SoundDevice { get; private set; }
    public string VolumeTooltip { get; private set; } = Strings.SoundNone;

    private int _readingSound;

    /// <summary>
    /// The once-a-second look at the volume, read on a worker thread: Windows' sound service can take
    /// seconds to answer (after waking, while a Bluetooth headset connects), and read on the UI thread
    /// that froze the taskbar. One reading at a time.
    /// </summary>
    private void RefreshSoundInBackground()
    {
        if (Interlocked.Exchange(ref _readingSound, 1) == 1) return;
        var withName = _tick++ % 5 == 0 || SoundDevice is null;
        var dispatcher = _sound.Dispatcher;
        Task.Run(() =>
        {
            Audio.Reading? reading = null;
            var ok = false;
            try { reading = Audio.Read(withName); ok = true; }
            catch (Exception ex) { Log.Write($"Reading the volume failed: {ex.Message}"); }
            finally { Volatile.Write(ref _readingSound, 0); }
            if (ok) dispatcher.BeginInvoke(() => ApplySound(reading), DispatcherPriority.Background);
        });
    }

    /// <summary>Reads the volume now (after the user changed it).</summary>
    public void RefreshSound() => ApplySound(Audio.Read(withName: _tick++ % 5 == 0 || SoundDevice is null));

    private void ApplySound(Audio.Reading? reading)
    {
        var has = reading is not null;
        var volume = Math.Round((reading?.Level ?? 0) * 100);
        var muted = reading?.Muted ?? false;
        var device = reading?.DeviceName ?? SoundDevice;
        if (has == HasSound && volume == Volume && muted == Muted && device == SoundDevice) return;
        HasSound = has;
        Volume = volume;
        Muted = muted;
        SoundDevice = device;
        VolumeWaves = StatusLevels.VolumeWaves(volume / 100, muted);
        VolumeTooltip = !has ? Strings.SoundNone
            : muted ? string.Format(CultureInfo.CurrentCulture, Strings.SoundMuted, device)
            : string.Format(CultureInfo.CurrentCulture, Strings.SoundLevel, device, volume);
        Changed(nameof(HasSound), nameof(Volume), nameof(Muted), nameof(VolumeWaves), nameof(SoundDevice), nameof(VolumeTooltip));
    }

    public void SetVolume(double percent)
    {
        Audio.SetLevel((float)(percent / 100));
        RefreshSound();
    }

    public void ToggleMute()
    {
        Audio.SetMute(!Muted);
        RefreshSound();
    }

    // ---- Battery ----

    public bool HasBattery { get; private set; }
    public int BatteryPercent { get; private set; }
    public bool Charging { get; private set; }
    public bool BatterySaver { get; private set; }
    public string BatteryText { get; private set; } = "";
    /// <summary>Colour of the battery's fill and percentage: green while charging, orange/red when low, else null (normal text colour).</summary>
    public Brush? BatteryColor { get; private set; }
    /// <summary>The percentage's text colour (the battery colour, or the bar's text colour).</summary>
    public Brush BatteryTextBrush { get; private set; } = Theme.Current.Text;
    public string BatteryTooltip { get; private set; } = "";

    /// <summary>After the look changed: the battery colours come from the new theme.</summary>
    public void ApplyTheme()
    {
        BatteryText = "";
        RefreshPower();
    }

    public void RefreshPower()
    {
        if (PowerStatus.Read() is not { } r) return;
        var percent = StatusLevels.BatteryPercent(r.Percent) ?? 0;
        if (r.HasBattery == HasBattery && percent == BatteryPercent && r.OnAcPower == Charging && r.BatterySaver == BatterySaver && BatteryText.Length > 0) return;
        HasBattery = r.HasBattery;
        BatteryPercent = percent;
        Charging = r.OnAcPower;
        BatterySaver = r.BatterySaver;
        BatteryText = string.Format(CultureInfo.CurrentCulture, "{0}%", percent);
        var theme = Theme.Current;
        BatteryColor = r.OnAcPower ? theme.BatteryCharging
            : percent <= 10 ? theme.BatteryCritical
            : percent <= 20 ? theme.BatteryLow
            : null;
        BatteryTextBrush = BatteryColor ?? theme.Text;
        var state = r.OnAcPower
            ? (percent >= 100 ? Strings.BatteryFull : Strings.BatteryCharging)
            : StatusLevels.Remaining(r.SecondsLeft) is { } left
                ? string.Format(CultureInfo.CurrentCulture, Strings.BatteryRemaining, left.Hours, left.Minutes)
                : Strings.BatteryOnBattery;
        BatteryTooltip = string.Format(CultureInfo.CurrentCulture, Strings.BatteryTooltip, percent, state)
                         + (r.BatterySaver ? Environment.NewLine + Strings.BatterySaverOn : "");
        Changed(nameof(HasBattery), nameof(BatteryPercent), nameof(Charging), nameof(BatterySaver), nameof(BatteryText), nameof(BatteryTooltip), nameof(BatteryColor), nameof(BatteryTextBrush));
    }

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        Log.Write($"Power: {e.Mode}.");
        _power.Dispatcher.BeginInvoke(RefreshPower);
        if (e.Mode != Microsoft.Win32.PowerModes.Resume) return;
        // After waking, the log notes which windows are where the clicks go (the taskbar and the desktop
        // sometimes stopped answering clicks after the computer woke).
        foreach (var seconds in new[] { 2, 10, 60 })
            _ = Task.Delay(TimeSpan.FromSeconds(seconds)).ContinueWith(_ => InputDiagnostics.LogScreen($"{seconds}s after waking"), TaskScheduler.Default);
        _power.Dispatcher.BeginInvoke(() => Log.Write("Power: the taskbar's thread answers after waking."), DispatcherPriority.Input);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Changed(params string[] names)
    {
        foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    public void Dispose()
    {
        _sound.Stop();
        _power.Stop();
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }
}
