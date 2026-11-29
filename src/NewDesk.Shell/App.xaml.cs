using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using ManagedShell;
using ManagedShell.AppBar;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Phase 0: proves the safety net. The shell hides Explorer's taskbar only after the watchdog
/// is running, and every way out (button, hotkey, crash, kill, hang) brings the taskbar back.
/// </summary>
public partial class App : Application
{
    private Mutex? _singleInstance;
    private EmergencyHotkey? _hotkey;
    private ShellManager? _shellManager;
    private NetworkStatus? _network;
    private SystemStatus? _status;
    private Panels? _panels;
    private DispatcherTimer? _keepHidden;
    private readonly List<TaskbarWindow> _taskbars = [];
    private AppCatalog? _apps;
    private StartMenuWindow? _startMenu;
    private WinKeyHook? _winKey;
    private DesktopSet? _desktops;
    private DesktopWindow? _desktop;
    private bool _restored;

    protected override void OnStartup(StartupEventArgs e)
    {
        Log.Source = "shell";
        Log.Write($"Starting. Args: {string.Join(' ', e.Args)}");

        if (SafeMode.IsShiftHeld())
        {
            Log.Write("Shift held: safe mode, nothing changed.");
            MessageBox.Show(Strings.SafeModeMessage, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(ShellExitCodes.SafeMode);
            return;
        }

        if (e.Args.Contains(SelfCheckFlag))
        {
            Shutdown(RunSelfCheck());
            return;
        }

        _singleInstance = new Mutex(initiallyOwned: true, Names.ShellMutex, out var createdNew);
        if (!createdNew)
        {
            Log.Write("Already running; exiting.");
            Shutdown(ShellExitCodes.AlreadyRunning);
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, args) => RestoreWindows($"unhandled exception: {args.ExceptionObject}");
        DispatcherUnhandledException += (_, args) => RestoreWindows($"UI thread exception: {args.Exception}");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreWindows("process exit");

        if (!EnsureWatchdog())
        {
            MessageBox.Show(Strings.NoWatchdogMessage, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(ShellExitCodes.CleanExit);
            return;
        }

        _hotkey = new EmergencyHotkey();
        ComponentDispatcher.ThreadFilterMessage += OnThreadMessage;

        StartTaskbars();
        StartStartMenu();
        StartDesktop();

        base.OnStartup(e);
    }

    /// <summary>
    /// Puts a NewDesk taskbar exactly where each Explorer taskbar is, then hides Explorer's.
    /// Our bars are created first, so there is never a moment with no taskbar at all.
    /// </summary>
    private void StartTaskbars()
    {
        var explorerBars = ExplorerTaskbar.VisibleRects();
        var config = ShellManager.DefaultShellConfig;
        // 32 px icons, drawn at 24 px: the default 16 px icons look blurry when scaled up.
        config.TaskIconSize = ManagedShell.Common.Enums.IconSize.Large;
        ShellLogBridge.Attach();
        _shellManager = new ShellManager(config);
        if (_shellManager.NotificationArea?.IsFailed == true)
            Log.Write("Tray service failed to start; tray icons stay in Explorer.");

        _network = new NetworkStatus(Dispatcher);
        _status = new SystemStatus(Dispatcher);
        NotificationCenter.Attach(_shellManager.NotificationArea is { IsFailed: false } tray ? tray : null, Dispatcher);
        _panels = new Panels(_shellManager.NotificationArea is { IsFailed: false } t ? t : null, _status, _network);

        var screens = AppBarScreen.FromAllScreens();
        var used = new HashSet<string>();
        foreach (var rect in explorerBars)
        {
            var screen = screens.FirstOrDefault(s => s.Bounds.Contains(rect.CenterX, rect.CenterY));
            if (screen is null || !used.Add(screen.DeviceName)) continue;
            OpenTaskbar(screen);
        }
        if (_taskbars.Count == 0)
        {
            Log.Write("No visible Explorer taskbar found; opening one on the primary screen.");
            OpenTaskbar(AppBarScreen.FromPrimaryScreen());
        }

        ExplorerTaskbar.Hide();

        // If Explorer restarts, it shows its taskbar again; hide it again while NewDesk runs.
        _keepHidden = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _keepHidden.Tick += (_, _) => { if (!IsExiting) ExplorerTaskbar.Hide(); };
        _keepHidden.Start();
    }

    /// <summary>
    /// NewDesk's Start menu, opened by the Start button and by the Windows key. If the keyboard hook
    /// can't be installed, the Windows key keeps opening Windows' Start and the button still works.
    /// </summary>
    private void StartStartMenu()
    {
        _apps = new AppCatalog(Dispatcher);
        _startMenu = new StartMenuWindow(_apps);
        _apps.Refresh(); // read the program list now, so the first open is instant
        _winKey = new WinKeyHook();
        _winKey.Pressed += () => Dispatcher.BeginInvoke(() =>
        {
            if (IsExiting || _taskbars.Count == 0) return;
            var foreground = Flyouts.Foreground();
            var bar = _taskbars.FirstOrDefault(b => Popups.SameMonitor(b.Handle, foreground))
                      ?? _taskbars.FirstOrDefault(b => b.Screen.Primary) ?? _taskbars[0];
            ToggleStartMenu(bar.Handle);
        });
    }

    /// <summary>
    /// NewDesk's desktop pages, over Explorer's desktop. If anything about it fails, Explorer's desktop
    /// simply stays in view and the rest of NewDesk carries on.
    /// </summary>
    private void StartDesktop()
    {
        _desktops = DesktopWindow.LoadSet();
        // The taskbar shows the current page's pins, also while NewDesk's desktop is turned off.
        PinService.UsePage(_desktops.CurrentPage.Id!, _desktops.Current);
        if (_desktops.Enabled) OpenDesktop();
    }

    private void OpenDesktop()
    {
        if (_desktop is not null || _desktops is null) return;
        try
        {
            var desktop = new DesktopWindow(_desktops);
            desktop.TurnOffRequested += () => SetDesktopEnabled(false);
            desktop.Lost += () =>
            {
                // Explorer restarted and took the window with it: open it again once Explorer is back.
                Log.Write("Desktop window was closed from outside; opening it again.");
                _desktop = null;
                var again = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                again.Tick += (_, _) =>
                {
                    again.Stop();
                    if (!IsExiting && _desktops is { Enabled: true }) OpenDesktop();
                };
                again.Start();
            };
            desktop.Show();
            _desktop = desktop;
            Log.Write($"Desktop opened ({_desktops.Count} page(s)).");
        }
        catch (Exception ex)
        {
            Log.Write($"Desktop failed to open; Explorer's desktop stays: {ex}");
            CloseDesktop();
        }
    }

    private void CloseDesktop()
    {
        if (_desktop is null) return;
        try
        {
            _desktop.AllowClose = true;
            _desktop.Close();
        }
        catch (Exception ex)
        {
            Log.Write($"Closing the desktop failed: {ex.Message}");
        }
        _desktop = null;
    }

    public bool IsDesktopEnabled => _desktop is not null;

    /// <summary>Turns NewDesk's desktop on or off (off: Explorer's own desktop shows, exactly as before).</summary>
    public void SetDesktopEnabled(bool enabled)
    {
        if (_desktops is null) return;
        DesktopWindow.SaveEnabled(_desktops, enabled);
        if (enabled) OpenDesktop();
        else CloseDesktop();
        Log.Write($"Desktop turned {(enabled ? "on" : "off")}.");
    }

    public void ToggleStartMenu(nint barHandle) => _startMenu?.Toggle(barHandle);

    public void HideStartMenu() => _startMenu?.Hide();

    public bool IsStartMenuOpen => _startMenu?.IsVisible == true;

    /// <summary>The pop-up panels (hidden icons, quick settings, calendar).</summary>
    internal Panels Panels => _panels!;

    private ThumbnailPreview? _previews;

    /// <summary>The window previews above taskbar buttons (one pop-up for every bar).</summary>
    internal ThumbnailPreview Previews => _previews ??= new ThumbnailPreview();

    private void OpenTaskbar(AppBarScreen screen)
    {
        var bar = new TaskbarWindow(_shellManager!, _network!, _status!, screen, _hotkey?.Description);
        bar.Show();
        _taskbars.Add(bar);
        Log.Write($"Taskbar opened on {screen.DeviceName}{(screen.Primary ? " (primary)" : "")}.");
    }

    private void CloseTaskbars()
    {
        CloseDesktop();
        _keepHidden?.Stop();
        _winKey?.Dispose();
        _winKey = null;
        if (_startMenu is not null)
        {
            try
            {
                _startMenu.AllowClose = true;
                _startMenu.Close();
            }
            catch (Exception ex)
            {
                Log.Write($"Closing the Start menu failed: {ex.Message}");
            }
            _startMenu = null;
        }
        _panels?.Close();
        _panels = null;
        if (_previews is not null)
        {
            try
            {
                _previews.AllowClose = true;
                _previews.HidePreview();
                _previews.Close();
            }
            catch (Exception ex)
            {
                Log.Write($"Closing the window previews failed: {ex.Message}");
            }
            _previews = null;
        }
        NotificationCenter.Detach();
        foreach (var bar in _taskbars)
        {
            try
            {
                bar.AllowClose = true;
                bar.Close();
            }
            catch (Exception ex)
            {
                Log.Write($"Closing a taskbar failed: {ex.Message}");
            }
        }
        _taskbars.Clear();
        try
        {
            // Disposing the tray hands tray icons back to Explorer (it broadcasts TaskbarCreated).
            _shellManager?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write($"Shutting down ManagedShell failed: {ex.Message}");
        }
        _shellManager = null;
        _network?.Dispose();
        _network = null;
        _status?.Dispose();
        _status = null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ComponentDispatcher.ThreadFilterMessage -= OnThreadMessage;
        _hotkey?.Dispose();
        RestoreWindows($"exit code {e.ApplicationExitCode}");
        CloseTaskbars();
        base.OnExit(e);
    }

    public const string SelfCheckFlag = "--self-check";

    /// <summary>
    /// Builds everything the shell needs (all assemblies, the taskbar XAML) without showing anything,
    /// hiding anything or starting the watchdog. CI runs this on the packaged build, so a package that
    /// cannot start never reaches the test PC. Returns 0 when everything loads.
    /// </summary>
    private static int RunSelfCheck()
    {
        try
        {
            var screens = AppBarScreen.FromAllScreens();
            var config = ShellManager.DefaultShellConfig;
            config.EnableTasksService = false;
            config.EnableTrayService = false;
            using var shell = new ShellManager(config);
            using var network = new NetworkStatus(Dispatcher.CurrentDispatcher);
            using var status = new SystemStatus(Dispatcher.CurrentDispatcher);
            var bar = new TaskbarWindow(shell, network, status, AppBarScreen.FromPrimaryScreen(), "self-check");
            bar.AllowClose = true;
            bar.Close();
            var start = new StartMenuWindow(new AppCatalog(Dispatcher.CurrentDispatcher)) { AllowClose = true };
            start.Close();
            // Build every panel (all their XAML) and read what they show, without showing them.
            new Panels(null, status, network).Close();
            new ThumbnailPreview { AllowClose = true }.Close();
            var languages = KeyboardLanguage.Installed();
            Log.Write($"Self-check: keyboard languages {string.Join(", ", languages.Select(l => l.Short))}; current {KeyboardLanguage.Current()?.Short ?? "-"}; layout fix example \"שדג\" -> \"{NewDesk.Core.KeyboardLayouts.OtherLayout("שדג")}\".");
            var toasts = WindowsNotifications.Read();
            Log.Write($"Self-check: Windows notification store {(WindowsNotifications.Exists ? (toasts is null ? "UNREADABLE" : $"read, {toasts.Count} toast(s)") : "absent")}.");
            Log.Write($"Self-check: sound={status.HasSound} ({status.Volume}%), battery={status.HasBattery} ({status.BatteryPercent}%), network={network.IconKind}, tray layout keys from Windows: {TraySettings.WindowsPromoted().Count}, Hebrew date: {NewDesk.Core.HebrewDate.Format(DateTime.Today) ?? "-"}.");
            var links = CheckShortcutReading();
            var apps = AppCatalog.CountNow();
            var startLinks = AppsFolder.StartLinks();
            var recent = AppsFolder.RecentFiles(6).Count;
            Log.Write($"Self-check: {startLinks.Count} Start menu shortcut(s), {startLinks.Count(l => l.TopFolder is not null)} in folders, {recent} recent file(s).");
            var files = FileSearch.Find("windows", 3, CancellationToken.None).Count;
            var desktopSet = DesktopWindow.LoadSet();
            new DesktopWindow(desktopSet) { AllowClose = true }.Close();
            Log.Write($"Self-check: desktop pages {desktopSet.Count}, Windows desktop folder has {DesktopWindow.CountDesktopItems()} item(s), wallpaper {(WindowsWallpaper.PicturePath() is null ? "none (colour)" : "found")} ({WindowsWallpaper.Fit()}).");
            Log.Write($"Self-check passed ({screens.Count} screen(s), {links} shortcut(s) read, {apps} Start app(s), {files} file(s) found by search).");
            return 0;
        }
        catch (Exception ex)
        {
            Log.Write($"Self-check FAILED: {ex}");
            return 1;
        }
    }

    /// <summary>
    /// Jump lists are made of shortcuts. Reads real ones from the Start menu both ways NewDesk does
    /// (measuring the raw format, and through Windows' shortcut object), so a mistake in either shows
    /// up in CI instead of on the test PC.
    /// </summary>
    private static int CheckShortcutReading()
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
        var files = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.lnk", SearchOption.AllDirectories).Take(20).ToList()
            : [];
        foreach (var file in files)
        {
            var bytes = File.ReadAllBytes(file);
            if (NewDesk.Core.JumpLists.ShellLinkSize.Measure(bytes) is not { } size)
                throw new InvalidOperationException($"Could not measure shortcut {file}");
            if (size != bytes.Length) Log.Write($"Self-check: {file} measured {size} of {bytes.Length} bytes.");
            if (ShellLinks.Read(bytes) is null)
                throw new InvalidOperationException($"Could not read shortcut {file}");
        }
        JumpLists.Read("Microsoft.Windows.Explorer", null);
        WindowsPins.Import(); // read-only; the result is not saved here
        return files.Count;
    }

    /// <summary>The user's way out: give Windows back and close cleanly (the watchdog then exits too).</summary>
    public bool IsExiting { get; private set; }

    public void RestoreAndExit()
    {
        if (IsExiting) return;
        IsExiting = true;
        SignalCleanExit();
        RestoreWindows("user asked to exit");
        Shutdown(ShellExitCodes.CleanExit);
    }

    /// <summary>For testing the watchdog: die instantly, with no cleanup code running at all.</summary>
    public static void SimulateHardCrash()
    {
        Log.Write("Simulating a hard crash (process kill).");
        Process.GetCurrentProcess().Kill();
    }

    /// <summary>Tells the watchdog this exit is on purpose, so it must not restart the shell.</summary>
    private static void SignalCleanExit()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(Names.CleanExitEvent, out var cleanExit))
            {
                using (cleanExit) cleanExit.Set();
                Log.Write("Signalled clean exit to the watchdog.");
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Could not signal clean exit: {ex.Message}");
        }
    }

    private void OnThreadMessage(ref MSG msg, ref bool handled)
    {
        if (EmergencyHotkey.IsHotkeyMessage(msg.message, msg.wParam))
        {
            Log.Write($"Emergency hotkey {_hotkey?.Description} pressed.");
            handled = true;
            RestoreAndExit();
        }
    }

    private void RestoreWindows(string reason)
    {
        if (_restored) return;
        _restored = true;
        Log.Write($"Restoring Windows ({reason}).");
        ExplorerTaskbar.Restore();
    }

    /// <summary>Starts the watchdog unless one is already running (it is when the watchdog restarted us).</summary>
    private static bool EnsureWatchdog()
    {
        if (Mutex.TryOpenExisting(Names.WatchdogMutex, out var existing))
        {
            existing.Dispose();
            Log.Write("Watchdog already running.");
            return true;
        }

        var watchdogPath = Path.Combine(AppContext.BaseDirectory, Names.WatchdogExe);
        var shellPath = Environment.ProcessPath;
        if (!File.Exists(watchdogPath) || shellPath is null)
        {
            Log.Write($"Watchdog not found at {watchdogPath}; refusing to hide the taskbar.");
            return false;
        }

        var info = new ProcessStartInfo(watchdogPath) { UseShellExecute = false };
        foreach (var arg in new WatchdogArgs(Environment.ProcessId, shellPath).ToArgs())
            info.ArgumentList.Add(arg);

        using var watchdog = Process.Start(info);
        if (watchdog is null)
        {
            Log.Write("Watchdog failed to start; refusing to hide the taskbar.");
            return false;
        }

        // Give it a moment to take its mutex, so a quick crash right after this is still covered.
        for (var i = 0; i < 20; i++)
        {
            if (Mutex.TryOpenExisting(Names.WatchdogMutex, out var m)) { m.Dispose(); break; }
            if (watchdog.HasExited)
            {
                Log.Write($"Watchdog exited immediately (code {watchdog.ExitCode}); refusing to hide the taskbar.");
                return false;
            }
            Thread.Sleep(50);
        }

        Log.Write($"Watchdog started as pid {watchdog.Id}.");
        return true;
    }
}
