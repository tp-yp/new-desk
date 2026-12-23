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
    private GlobalHotkey? _searchKey;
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
    private bool _ownsInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        Log.Source = "shell";
        Log.Write($"Starting. Args: {string.Join(' ', e.Args)}");
        StartupTiming.Begin();

        if (SafeMode.IsShiftHeld())
        {
            Log.Write("Shift held: safe mode, nothing changed.");
            MessageBox.Show(Strings.SafeModeMessage, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(ShellExitCodes.SafeMode);
            return;
        }

        if (!CrashReport.IsWindows11 && !e.Args.Contains(ExitFlag) && !e.Args.Contains(UninstallFlag))
        {
            Log.Write($"Not Windows 11 ({Environment.OSVersion.VersionString}); closing without changing anything.");
            MessageBox.Show(Strings.NotWindows11Message, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Information,
                MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            Shutdown(ShellExitCodes.NotWindows11);
            return;
        }

        if (Array.IndexOf(e.Args, ScreenshotsFlag) is var at and >= 0)
        {
            Shutdown(Screenshots.Run(at + 1 < e.Args.Length ? e.Args[at + 1] : "screenshots"));
            return;
        }

        // The installer: close a running NewDesk (and, when uninstalling, give the sign-in back first).
        if (e.Args.Contains(ExitFlag) || e.Args.Contains(UninstallFlag))
        {
            Shutdown(RequestExit(uninstall: e.Args.Contains(UninstallFlag)));
            return;
        }

        if (e.Args.Contains(SelfCheckFlag))
        {
            Shutdown(RunSelfCheck());
            return;
        }

        if (!e.Args.Contains(FromSetupFlag) && !e.Args.Contains(LogonShell.ShellFlag) && SetupIsRunning())
        {
            Log.Write("NewDesk is being installed; closing (its files are being replaced).");
            Shutdown(ShellExitCodes.CleanExit);
            return;
        }

        WaitForOldCopy(e.Args);
        _singleInstance = new Mutex(initiallyOwned: true, Names.ShellMutex, out var createdNew);
        _ownsInstance = createdNew;
        if (!createdNew)
        {
            Log.Write("Already running; exiting.");
            Shutdown(ShellExitCodes.AlreadyRunning);
            return;
        }

        ListenForExitRequests();
        AppDomain.CurrentDomain.UnhandledException += (_, args) => RestoreWindows($"unhandled exception: {args.ExceptionObject}");
        var started = Stopwatch.StartNew();
        DispatcherUnhandledException += (_, args) =>
        {
            RestoreWindows($"UI thread exception: {args.Exception}");
            // An error while the first windows are still being laid out and drawn would only happen
            // again on a restart: close the way a failed start does (the watchdog tells the user).
            if (started.Elapsed < StartupGrace && !IsExiting)
            {
                args.Handled = true;
                IsExiting = true;
                Log.Write("The error came while NewDesk was still starting; closing as a failed start.");
                if (IsOnlyShell) ExplorerShell.Start("NewDesk could not start", forGood: false);
                Shutdown(ShellExitCodes.StartupFailed);
            }
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreWindows("process exit");

        if (!EnsureWatchdog())
        {
            MessageBox.Show(Strings.NoWatchdogMessage, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(ShellExitCodes.CleanExit);
            return;
        }

        try
        {
            StartEverything(e);
        }
        catch (Exception ex)
        {
            // Whatever failed would fail again on a restart: give Windows back and let the watchdog tell
            // the user (with a crash report) instead of flickering through restarts.
            Log.Write($"Startup FAILED: {ex}");
            IsExiting = true;
            RestoreWindows("startup failed");
            if (IsOnlyShell) ExplorerShell.Start("NewDesk could not start", forGood: false);
            Shutdown(ShellExitCodes.StartupFailed);
            return;
        }

        base.OnStartup(e);
    }

    /// <summary>An error this soon after starting counts as NewDesk not being able to start at all.</summary>
    private static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(20);

    private void StartEverything(StartupEventArgs e)
    {
        // A work area left moved by an earlier run that could not clean up (both NewDesk and its
        // watchdog stopped): back to Explorer's before NewDesk reads where Explorer's taskbar is.
        WorkArea.RestoreSaved();

        // NewDesk is the sign-in shell and Explorer is not running: NewDesk does what Explorer would.
        IsOnlyShell = e.Args.Contains(LogonShell.ShellFlag) && !ExplorerShell.IsRunning();
        ManagedShell.Common.Helpers.EnvironmentHelper.IsAppRunningAsShell = IsOnlyShell;
        if (IsOnlyShell) Log.Write("Running as the only shell (Explorer is not running).");
        // Apps from the Store need Windows' app host (normally inside Explorer); Windows has it on its own too.
        if (IsOnlyShell) UwpHost.Start();
        StartupTiming.Step("app host");
        FilesApp.Enabled = UiSettings.Current.OpenFoldersInFiles;
        WindowsPins.OwnPins = LaunchGroups.TryLaunch;

        _hotkey = new EmergencyHotkey();
        ComponentDispatcher.ThreadFilterMessage += OnThreadMessage;
        Theme.ApplyToApplication();
        Theme.Changed += RebuildLook;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnWindowsPreferenceChanged;

        StartupTiming.Step("look");
        StartTaskbars();
        StartupTiming.Step("taskbars");
        StartStartMenu();
        StartupTiming.Step("Start menu");
        StartDesktop();
        StartupTiming.Step("desktop");
        StartClipboard();
        StartupTiming.Step("clipboard");
        if (IsOnlyShell) StartShellDuties(runStartup: e.Args.Contains(LogonShell.StartupFlag));
        StartupTiming.Step("shell duties");
        // The file index reads the whole disk: at sign-in it waits, so the taskbar and desktop come first.
        StartupTiming.AfterFirstFrame(IsOnlyShell ? TimeSpan.FromSeconds(45) : TimeSpan.Zero, FileIndexService.Start);
        ApplyFileSearchKey();
        DoNotDisturb.Start();
        StartupTiming.AfterFirstFrame(TimeSpan.Zero, AutoDark.Start);
        Log.Write("Started.");
        StartupTiming.Finish(Dispatcher, IsOnlyShell);
        UiHangMonitor.Start(Dispatcher);
    }

    /// <summary>
    /// Puts a NewDesk taskbar exactly where each Explorer taskbar is, then hides Explorer's.
    /// Our bars are created first, so there is never a moment with no taskbar at all.
    /// </summary>
    private void StartTaskbars()
    {
        var explorerBars = ExplorerTaskbar.VisibleRects();
        TaskbarWindow.ManagesWorkArea = true;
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
        StartupQuiet.Tray = _shellManager.NotificationArea is { IsFailed: false } quietTray ? quietTray : null;
        OnlineFeeds.Start(Dispatcher);
        ReminderService.Start();
        _panels = new Panels(_shellManager.NotificationArea is { IsFailed: false } t ? t : null, _status, _network);

        var screens = AppBarScreen.FromAllScreens();
        var used = new HashSet<string>();
        if (IsOnlyShell)
        {
            // No Explorer taskbars to stand in for: a bar on every screen, as Windows does by default.
            foreach (var screen in screens.OrderByDescending(s => s.Primary))
                if (used.Add(screen.DeviceName)) OpenTaskbar(screen);
        }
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

        if (IsOnlyShell) return;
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
        _apps.WatchInstalls();
        _winKey = WinKeyHook.OnOwnThread();
        _winKey.Pressed += () => Dispatcher.BeginInvoke(() =>
        {
            if (IsExiting || _taskbars.Count == 0) return;
            // The bar that has Start on this monitor (the Mac look has two bars on each).
            ToggleStartMenu(MainBar()!.Handle);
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
        // Without Explorer there is no other desktop: NewDesk's is always on (or the screen stays black).
        if (_desktops.Enabled || IsOnlyShell) OpenDesktop();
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
        Glass.UseWindowsPicture();
    }

    public bool IsDesktopEnabled => _desktop is not null;

    /// <summary>Makes the desktop window again (after the icon size changed), if it is on.</summary>
    public void ReopenDesktop()
    {
        if (_desktop is null) return;
        CloseDesktop();
        OpenDesktop();
    }

    /// <summary>Turns NewDesk's desktop on or off (off: Explorer's own desktop shows, exactly as before).</summary>
    public void SetDesktopEnabled(bool enabled)
    {
        if (_desktops is null) return;
        if (!enabled && IsOnlyShell)
        {
            Log.Write("Desktop: stays on while NewDesk is the only shell (there is no other desktop).");
            MessageBox.Show(Strings.DesktopNeededMessage, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Information,
                MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            return;
        }
        DesktopWindow.SaveEnabled(_desktops, enabled);
        if (enabled) OpenDesktop();
        else CloseDesktop();
        Log.Write($"Desktop turned {(enabled ? "on" : "off")}.");
    }

    // ---- NewDesk as the only shell (the sign-in shell, Explorer not running) ----

    /// <summary>True when NewDesk is the sign-in shell and Explorer is not running.</summary>
    public static bool IsOnlyShell { get; private set; }

    private VolumeKeys? _volumeKeys;
    private WindowSwitcher? _switcher;
    private WindowSnap? _snap;
    private SnapPreview? _snapPreview;

    /// <summary>The program windows the taskbar shows (for the window switcher).</summary>
    private IReadOnlyList<ManagedShell.WindowsTasks.ApplicationWindow> OpenWindows() =>
        _shellManager?.Tasks?.CreateGroupedWindowsCollection() is System.Windows.Data.CollectionView { SourceCollection: IEnumerable<ManagedShell.WindowsTasks.ApplicationWindow> all }
            ? all.Where(w => w.ShowInTaskbar).ToList()
            : [];
    private NotificationPopup? _toast;

    /// <summary>
    /// What Explorer does when it is the shell and nobody else would: tell Windows the desktop is up,
    /// start the user's startup programs, answer the Windows-key shortcuts and the volume keys, and
    /// show new notifications. Each part on its own: one failing leaves the others working.
    /// </summary>
    private void StartShellDuties(bool runStartup)
    {
        try { ExplorerShell.SignalReady(); }
        catch (Exception ex) { Log.Write($"Telling Windows the shell is ready failed: {ex.Message}"); }

        if (runStartup)
        {
            // A few seconds after the desktop, as Explorer does, so the desktop comes first.
            var later = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            later.Tick += (_, _) =>
            {
                later.Stop();
                try
                {
                    Log.Write("Starting the user's startup programs.");
                    StartupPrograms.StartedQuietly += (exe, pid) => Dispatcher.BeginInvoke(() => StartupQuiet.ExpectProgram(exe, pid));
                    Task.Run(() =>
                    {
                        try { StartupPrograms.RunAll(); }
                        catch (Exception ex) { Log.Write($"Startup programs failed: {ex.Message}"); }
                    });
                }
                catch (Exception ex) { Log.Write($"Startup programs failed: {ex.Message}"); }
                try { StoreStartupApps.RunAll(); }
                catch (Exception ex) { Log.Write($"Store startup apps failed: {ex.Message}"); }
            };
            later.Start();
        }

        if (_winKey is not null)
        {
            _winKey.Shortcut = OnWinShortcut;
            _winKey.PrintScreenKey = () =>
            {
                if (!ShellScreenshot.PrintScreenOpensSnip()) return false; // Windows copies the screen itself
                return RunShortcut(UiSettings.Current.ShellOwnSnip ? () => SnipWindow.Start() : ShellScreenshot.WindowsSnip, 0x2C, false);
            };
            _winKey.VolumeKey = vk =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (IsExiting) return;
                    try { VolumeKeys.Key(vk); }
                    catch (Exception ex) { Log.Write($"Volume key failed: {ex.Message}"); }
                });
                return true;
            };
        }

        try { _virtualDesktops = new VirtualDesktops(OpenWindows); }
        catch (Exception ex) { Log.Write($"Virtual desktops failed: {ex.Message}"); }

        // Windows' WMI service can be slow just after signing in: started in the background.
        Task.Run(() =>
        {
            try { _brightnessKeys = new BrightnessKeys(Dispatcher, () => IsExiting || _panels?.OpenKind == PanelKind.QuickSettings); }
            catch (Exception ex) { Log.Write($"Brightness indicator failed: {ex.Message}"); }
        });

        try
        {
            _switcher = new WindowSwitcher(OpenWindows) { Desktops = _virtualDesktops };
            if (_winKey is not null)
                _winKey.Switcher = key => Dispatcher.BeginInvoke(() =>
                {
                    if (IsExiting || _switcher is null) return;
                    switch (key)
                    {
                        case WinKeyHook.SwitchKey.Next: _switcher.Move(forward: true); break;
                        case WinKeyHook.SwitchKey.Previous: _switcher.Move(forward: false); break;
                        case WinKeyHook.SwitchKey.Commit: _switcher.Commit(); break;
                        case WinKeyHook.SwitchKey.Cancel: _switcher.Cancel(); break;
                    }
                });
        }
        catch (Exception ex) { Log.Write($"Window switcher failed: {ex.Message}"); }

        try
        {
            var preview = new SnapPreview();
            var watch = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
            _snapPreview = preview;
            _snap = new WindowSnap(on => { if (on) watch.Start(); else watch.Stop(); },
                                   box => { if (box is { } b) preview.ShowAt(b); else preview.Hide(); });
            watch.Tick += (_, _) => _snap?.Track();
        }
        catch (Exception ex) { Log.Write($"Window snapping failed: {ex.Message}"); }

        try { StartGestures(); }
        catch (Exception ex) { Log.Write($"Touchpad gestures failed: {ex.Message}"); }

        try { _volumeKeys = new VolumeKeys(); }
        catch (Exception ex) { Log.Write($"Volume keys failed: {ex.Message}"); }

        ApplyPopupChoice();
        NotificationCenter.Arrived += entry => Dispatcher.BeginInvoke(() =>
        {
            // An app that showed its first notification since: its Windows pop-up goes off too.
            if (HidesWindowsPopups) ThreadPool.QueueUserWorkItem(_ => WindowsBanners.Hide());
            if (IsExiting || Panels.OpenKind == PanelKind.Calendar || DoNotDisturb.HoldsPopups) return;
            try
            {
                _toast ??= new NotificationPopup();
                _toast.ShowEntry(entry);
            }
            catch (Exception ex) { Log.Write($"Notification pop-up failed: {ex.Message}"); }
        });
    }

    /// <summary>
    /// The Windows-key shortcuts Explorer answers (called from the keyboard hook: only decides, the work
    /// is done on the UI thread). Shortcuts Windows answers itself (Win+L, Win+V, Win+period...) are left alone.
    /// </summary>
    private bool OnWinShortcut(uint key, bool shift, bool ctrl)
    {
        const uint VK_LEFT = 0x25, VK_RIGHT = 0x27, VK_F4 = 0x73, VK_SNAPSHOT = 0x2C;
        if (ctrl)
        {
            // Virtual desktops, as in Windows; with Shift the window in front goes along.
            Action? desktop = key switch
            {
                'D' when !shift => () => _virtualDesktops?.AddAndSwitch(),
                VK_F4 when !shift => () => { if (_virtualDesktops is { } d) d.Close(d.Current); },
                VK_LEFT => () => _virtualDesktops?.Step(-1, takeWindow: shift),
                VK_RIGHT => () => _virtualDesktops?.Step(+1, takeWindow: shift),
                _ => null,
            };
            if (desktop is null || _virtualDesktops is null) return false;
            return RunShortcut(desktop, key, shift);
        }
        if (key is >= '1' and <= '9')
            return RunShortcut(() => TaskBarForNumbers()?.OpenByNumber((int)(key - '0'), newCopy: shift), key, shift);
        Action? action = (key, shift) switch
        {
            ('V', false) when UiSettings.Current.ShellOwnClipboard => ToggleClipboard,
            (VK_SNAPSHOT, false) => ShellScreenshot.FullScreen,
            ('E', false) => FilesApp.OpenHome,
            ('R', false) => ShellActions.ShowRunDialog,
            ('D', false) => () => ShellActions.ToggleDesktop(),
            ('M', false) => ShellActions.MinimizeAll,
            ('I', false) => () => Launcher.Open("ms-settings:"),
            ('A', false) => () => OpenPanelByKey(PanelKind.QuickSettings),
            ('N', false) => () => OpenPanelByKey(PanelKind.Calendar),
            ('W', false) => () => OpenPanelByKey(PanelKind.Widgets),
            ('S', false) or ('Q', false) => () => ToggleStartMenu(MainBar()?.Handle ?? 0),
            ('X', false) => () => MainBar()?.ShowStartButtonMenu(),
            ('S', true) => UiSettings.Current.ShellOwnSnip ? () => SnipWindow.Start() : ShellScreenshot.WindowsSnip,
            ('T', true) when UiSettings.Current.ShellOwnSnip => () => SnipWindow.Start(textMode: true),
            ('P', false) => () => Launcher.Open("DisplaySwitch.exe"),
            ('K', false) => () => Launcher.Open("ms-settings-connectabledevices:devicediscovery"),
            (0x25, false) => () => WindowSnap.SnapForeground(SnapSide.Left),
            (0x27, false) => () => WindowSnap.SnapForeground(SnapSide.Right),
            (0x26, false) => () => WindowSnap.SnapForeground(SnapSide.Up),
            (0x28, false) => () => WindowSnap.SnapForeground(SnapSide.Down),
            (0x09, false) => () => _switcher?.Move(forward: true, sticky: true),
            _ => null,
        };
        if (action is null) return false;
        return RunShortcut(action, key, shift);
    }

    private bool RunShortcut(Action action, uint key, bool shift)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (IsExiting) return;
            Popups.AllowAnyForeground();
            try { action(); }
            catch (Exception ex) { Log.Write($"Shortcut Win+{(shift ? "Shift+" : "")}{(char)key} failed: {ex.Message}"); }
        });
        return true;
    }

    /// <summary>The taskbar's "close all windows" button: asks once, then asks every program window to close.</summary>
    public void CloseAllWindows()
    {
        var windows = OpenWindows();
        if (windows.Count == 0)
        {
            MessageBox.Show(Strings.CloseAllNone, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Information,
                MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            return;
        }
        var question = string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.CloseAllConfirm, windows.Count);
        if (UiSettings.Current.CloseAllAsk && MessageBox.Show(question, Strings.AppName, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) != MessageBoxResult.Yes) return;
        Log.Write($"Closing all {windows.Count} window(s) (taskbar button).");
        foreach (var window in windows)
        {
            try
            {
                // NewDesk's own windows (settings, file search, the guide) close like any other program's.
                if (System.Windows.Interop.HwndSource.FromHwnd(window.Handle)?.RootVisual is Window own)
                {
                    Dispatcher.BeginInvoke(own.Close);
                    continue;
                }
                window.Close();
            }
            catch (Exception ex) { Log.Write($"Closing \"{window.Title}\" failed: {ex.Message}"); }
        }
    }

    // ---- Clipboard history, virtual desktops, brightness ----

    private ClipboardService? _clipboard;
    private ClipboardPanel? _clipPanel;
    private VirtualDesktops? _virtualDesktops;
    private BrightnessKeys? _brightnessKeys;

    /// <summary>NewDesk's virtual desktops (only while NewDesk is the only shell).</summary>
    internal VirtualDesktops? VirtualDesktops => _virtualDesktops;

    /// <summary>
    /// The clipboard history runs always (also next to Explorer), so nothing copied is missed. Win+V opens it
    /// while NewDesk is the shell, and also next to Explorer when the user chose so.
    /// </summary>
    private void StartClipboard()
    {
        try { _clipboard = new ClipboardService(Dispatcher); }
        catch (Exception ex) { Log.Write($"Clipboard history failed to start: {ex.Message}"); }
        if (!IsOnlyShell && _winKey is not null)
        {
            // Next to Explorer: only what the user chose to take over from Windows.
            _winKey.Shortcut = (key, shift, ctrl) => (key, shift, ctrl) switch
            {
                (>= '1' and <= '9', _, false) => RunShortcut(() => TaskBarForNumbers()?.OpenByNumber((int)(key - '0'), newCopy: shift), key, shift),
                ('V', false, false) => UiSettings.Current.ClipboardWinV && _clipboard is not null && RunShortcut(ToggleClipboard, key, shift),
                ('S', true, false) => UiSettings.Current.OwnSnip && RunShortcut(() => SnipWindow.Start(), key, shift),
                ('T', true, false) => UiSettings.Current.OwnSnip && RunShortcut(() => SnipWindow.Start(textMode: true), key, shift),
                _ => false,
            };
            _winKey.PrintScreenKey = () => UiSettings.Current.OwnSnip && ShellScreenshot.PrintScreenOpensSnip()
                && RunShortcut(() => SnipWindow.Start(), 0x2C, false);
        }
    }

    /// <summary>Opens (or closes) the clipboard history.</summary>
    public void ToggleClipboard()
    {
        if (_clipboard is null) return;
        _clipPanel ??= new ClipboardPanel(_clipboard);
        _clipPanel.Toggle();
    }

    private HwndSource? _gestureWindow;

    /// <summary>
    /// The touchpad gestures Explorer does: three fingers up for the open windows, down for the desktop,
    /// sideways for the window used before, a tap for Start; four fingers sideways flip desktop pages,
    /// a four-finger tap opens the notifications.
    /// </summary>
    private void StartGestures()
    {
        const int WS_POPUP = unchecked((int)0x80000000), WM_INPUT = 0x00FF;
        _gestureWindow = new HwndSource(new HwndSourceParameters("NewDesk touchpad") { WindowStyle = WS_POPUP, Width = 0, Height = 0 });
        var touchpad = new Touchpad();
        var tracker = new GestureTracker();
        touchpad.Frame += fingers =>
        {
            if (tracker.Frame(fingers, DateTimeOffset.Now) is not { } gesture) return;
            // A gesture that goes wrong must never take NewDesk down.
            try { OnGesture(gesture); }
            catch (Exception ex) { Log.Write($"Touchpad: the {gesture.Fingers}-finger gesture failed: {ex}"); }
        };
        _gestureWindow.AddHook((nint hwnd, int msg, nint wParam, nint lParam, ref bool handled) =>
        {
            if (msg == WM_INPUT)
            {
                try { touchpad.OnInput(lParam); }
                catch (Exception ex) { Log.Write($"Touchpad: a report could not be read: {ex.Message}"); }
            }
            return 0;
        });
        if (!Touchpad.Register(_gestureWindow.Handle))
        {
            _gestureWindow.Dispose();
            _gestureWindow = null;
        }
    }

    private void OnGesture(TouchGesture gesture)
    {
        if (IsExiting) return;
        Log.Write($"Touchpad: {gesture.Fingers}-finger {(gesture.IsTap ? "tap" : gesture.Swipe.ToString()!.ToLowerInvariant())}.");
        Popups.AllowAnyForeground();
        switch (gesture)
        {
            case { IsTap: true, Fingers: 3 }:
                ToggleStartMenu(MainBar()?.Handle ?? 0);
                break;
            case { IsTap: true }:
                OpenPanelByKey(PanelKind.Calendar);
                break;
            case { Swipe: SwipeDirection.Up }:
                _switcher?.Move(forward: true, sticky: true);
                break;
            case { Swipe: SwipeDirection.Down }:
                if (_switcher?.IsOpen == true) _switcher.Cancel();
                else ShellActions.ToggleDesktop();
                break;
            case { Fingers: 3, Swipe: SwipeDirection.Left or SwipeDirection.Right }:
                _switcher?.SwitchToPrevious();
                break;
            case { Swipe: SwipeDirection.Left }:
                _desktop?.ShowPage(+1);
                break;
            case { Swipe: SwipeDirection.Right }:
                _desktop?.ShowPage(-1);
                break;
        }
    }

    /// <summary>The bar with the Start button on the screen in use (the primary screen's otherwise).</summary>
    /// <summary>The bar with the program buttons on the screen in use (the dock in the Mac look).</summary>
    private TaskbarWindow? TaskBarForNumbers()
    {
        var foreground = Flyouts.Foreground();
        var bars = _taskbars.Where(b => b.ShowsTasks).ToList();
        return bars.FirstOrDefault(b => Popups.SameMonitor(b.Handle, foreground)) ?? bars.FirstOrDefault(b => b.Screen.Primary) ?? bars.FirstOrDefault();
    }

    private TaskbarWindow? MainBar()
    {
        if (_taskbars.Count == 0) return null;
        var foreground = Flyouts.Foreground();
        var bars = _taskbars.OrderByDescending(b => b.ShowsStart).ThenBy(b => b.Role == BarRole.TopBar).ToList();
        return bars.FirstOrDefault(b => Popups.SameMonitor(b.Handle, foreground))
               ?? bars.FirstOrDefault(b => b.Screen.Primary) ?? bars[0];
    }

    private void OpenPanelByKey(PanelKind kind)
    {
        if (Panels.OpenKind == kind)
        {
            Panels.CloseAll();
            return;
        }
        foreach (var bar in _taskbars.OrderByDescending(b => b == MainBar()))
            if (bar.OpenPanelByKey(kind)) return;
    }

    // ---- NewDesk's settings and the look ----

    private SettingsWindow? _settings;

    /// <summary>Opens NewDesk's settings window (or brings it to the front).</summary>
    /// <summary>Every program Start knows, for choosing some.</summary>
    internal IReadOnlyList<AppItem> Programs => _apps?.Apps ?? [];

    /// <summary>Opens the settings at one of the side tabs, by its title.</summary>
    internal void OpenSettings(string tab)
    {
        OpenSettings();
        _settings?.ShowTab(tab);
    }

    public void OpenSettings()
    {
        if (_settings is null)
        {
            // With a password, the settings show only after it was typed.
            if (!SettingsLock.Unlock()) return;
            var window = new SettingsWindow();
            _settings = window;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_settings, window)) _settings = null;
                SettingsLock.WindowOpen(_settings is not null);
            };
            SettingsLock.WindowOpen(true);
            window.Show();
        }
        if (_settings.WindowState == WindowState.Minimized) _settings.WindowState = WindowState.Normal;
        Popups.AllowAnyForeground();
        _settings.Activate();
    }

    /// <summary>
    /// The look changed: builds every NewDesk window again in the new style. New taskbars come up
    /// before the old ones close, so there is never a moment without one.
    /// </summary>
    private void RebuildLook()
    {
        if (IsExiting || _shellManager is null || _apps is null) return;
        Log.Write($"Look changed: {Theme.Current.Style}, {(Theme.Current.IsLight ? "light" : "dark")}; rebuilding windows.");
        _status?.ApplyTheme();
        VolumeKeys.ResetPopup();
        _virtualDesktops?.ResetLook();
        FileSearchWindow.ResetLook();
        if (_clipPanel is not null)
        {
            CloseQuietly(_clipPanel, "clipboard");
            _clipPanel = null;
        }

        var oldStart = _startMenu;
        _startMenu = new StartMenuWindow(_apps);
        CloseQuietly(oldStart, "Start menu");

        _panels?.Close();
        _panels = new Panels(_shellManager.NotificationArea is { IsFailed: false } tray ? tray : null, _status!, _network!);

        if (_previews is not null)
        {
            _previews.AllowClose = true;
            _previews.HidePreview();
            CloseQuietly(_previews, "window previews");
            _previews = null;
        }

        // One screen at a time (the Mac look has two bars on each screen, the others one).
        var oldBars = _taskbars.ToList();
        _taskbars.Clear();
        foreach (var screenBars in oldBars.GroupBy(b => b.Screen.DeviceName))
        {
            var opened = _taskbars.Count;
            try
            {
                OpenTaskbar(screenBars.First().Screen);
            }
            catch (Exception ex)
            {
                Log.Write($"Rebuilding a taskbar failed; keeping the old one: {ex}");
                foreach (var made in _taskbars.Skip(opened).ToList())
                {
                    made.AllowClose = true;
                    CloseQuietly(made, "half-built taskbar");
                    _taskbars.Remove(made);
                }
                _taskbars.AddRange(screenBars);
                continue;
            }
            foreach (var bar in screenBars)
            {
                bar.AllowClose = true;
                CloseQuietly(bar, "old taskbar");
            }
        }

        if (_settings is { } settings)
        {
            var (left, top) = (settings.Left, settings.Top);
            _settings = null;
            settings.Close();
            OpenSettings();
            _settings!.WindowStartupLocation = WindowStartupLocation.Manual;
            _settings.Left = left;
            _settings.Top = top;
        }
    }

    private static void CloseQuietly(Window? window, string what)
    {
        if (window is null) return;
        try
        {
            if (window is StartMenuWindow start) start.AllowClose = true;
            window.Close();
        }
        catch (Exception ex)
        {
            Log.Write($"Closing the {what} failed: {ex.Message}");
        }
    }

    /// <summary>Windows switched light/dark or its accent colour: follow it when NewDesk is set to.</summary>
    private void OnWindowsPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category != Microsoft.Win32.UserPreferenceCategory.General) return;
        Dispatcher.BeginInvoke(() =>
        {
            var s = UiSettings.Current;
            if (s.ColorMode != ColorMode.System && s.Accent is not null) return;
            var now = Theme.Current;
            var wantLight = s.ColorMode switch { ColorMode.Light => true, ColorMode.Dark => false, _ => Theme.WindowsIsLight() };
            var glass = s.GlassOf(s.Style);
            var probe = new ShellTheme(s.Style, wantLight, Theme.ParseColor(s.Accent), glass.On, glass.Level);
            if (probe.IsLight != now.IsLight || probe.AccentColor != now.AccentColor) Theme.Reload();
        });
    }

    public void ToggleStartMenu(nint barHandle) => _startMenu?.Toggle(barHandle);

    /// <summary>"Add to desktop" from the widgets board. False when NewDesk's desktop is turned off.</summary>
    internal bool AddWidgetToDesktop(NewDesk.Core.WidgetKind kind, NewDesk.Core.PlacedWidget? like = null)
    {
        if (_desktop is null) return false;
        _desktop.AddWidget(kind, like: like);
        return true;
    }

    public void HideStartMenu() => _startMenu?.Hide();

    public bool IsStartMenuOpen => _startMenu?.IsVisible == true;

    /// <summary>The pop-up panels (hidden icons, quick settings, calendar).</summary>
    internal Panels Panels => _panels!;

    /// <summary>Whether one of NewDesk's panels or window previews is open (a bar that hides itself stays in view).</summary>
    internal bool PopupShowing => _panels?.OpenKind is { } kind && kind != PanelKind.None || _previews?.IsVisible == true;

    private ThumbnailPreview? _previews;

    /// <summary>The window previews above taskbar buttons (one pop-up for every bar).</summary>
    internal ThumbnailPreview Previews => _previews ??= new ThumbnailPreview();

    /// <summary>The bars of one screen: the taskbar, or (Mac look) the dock and the bar at the top.</summary>
    private void OpenTaskbar(AppBarScreen screen)
    {
        var roles = Theme.Current.IsMac ? new[] { BarRole.Dock, BarRole.TopBar } : [BarRole.Taskbar];
        foreach (var role in roles)
        {
            var bar = new TaskbarWindow(_shellManager!, _network!, _status!, screen, _hotkey?.Description, role);
            bar.Show();
            _taskbars.Add(bar);
            Log.Write($"{role} opened on {screen.DeviceName}{(screen.Primary ? " (primary)" : "")}.");
        }
    }

    private void CloseTaskbars()
    {
        CloseDesktop();
        _volumeKeys?.Dispose();
        _volumeKeys = null;
        _snap?.Dispose();
        _snap = null;
        _gestureWindow?.Dispose();
        _gestureWindow = null;
        CloseQuietly(_snapPreview, "snap preview");
        _snapPreview = null;
        CloseQuietly(_switcher, "window switcher");
        _switcher = null;
        CloseQuietly(_toast, "notification pop-up");
        _toast = null;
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
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnWindowsPreferenceChanged;
        ComponentDispatcher.ThreadFilterMessage -= OnThreadMessage;
        _hotkey?.Dispose();
        _searchKey?.Dispose();
        try { FileIndexService.Stop(); }
        catch (Exception ex) { Log.Write($"File index: could not stop cleanly: {ex.Message}"); }
        // A second copy that found NewDesk running (a startup entry, a double click) changed nothing, and must not
        // give back what the running copy holds (the work area, windows on other virtual desktops).
        if (_ownsInstance) RestoreWindows($"exit code {e.ApplicationExitCode}");
        else Log.Write($"Closing (exit code {e.ApplicationExitCode}); nothing to give back.");
        CloseTaskbars();
        base.OnExit(e);
    }

    public const string SelfCheckFlag = "--self-check";
    public const string ExitFlag = "--exit";
    public const string UninstallFlag = "--uninstall";
    /// <summary>The installer itself starts NewDesk, once the files are in place.</summary>
    public const string FromSetupFlag = "--from-setup";

    /// <summary>
    /// When NewDesk was the only shell, closing it for an update brings Explorer back, and Explorer runs the
    /// Startup folder: NewDesk started again in the middle, and its files could not be replaced.
    /// </summary>
    private static bool SetupIsRunning()
    {
        if (!Mutex.TryOpenExisting(Names.SetupMutex, out var setup)) return false;
        setup.Dispose();
        return true;
    }

    private EventWaitHandle? _exitRequest;
    private RegisteredWaitHandle? _exitWait;

    /// <summary>Closes this NewDesk the clean way when the installer asks (another copy sets the event).</summary>
    private void ListenForExitRequests()
    {
        try
        {
            _exitRequest = new EventWaitHandle(false, EventResetMode.AutoReset, Names.ExitRequestEvent);
            _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitRequest, (_, _) =>
                Dispatcher.BeginInvoke(() => { Log.Write("Asked to exit by another copy (installer)."); RestoreAndExit(); }),
                null, Timeout.Infinite, executeOnlyOnce: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            Log.Write($"Could not listen for exit requests: {ex.Message}");
        }
    }

    /// <summary>
    /// --exit / --uninstall: asks the running NewDesk to close (it restores Windows' taskbar, and Explorer
    /// when it was the only shell) and waits for it. --uninstall first gives this user's sign-in back.
    /// </summary>
    private static int RequestExit(bool uninstall)
    {
        if (uninstall) ShellRegistry.Uninstall("NewDesk is being uninstalled");
        var me = Environment.ProcessId;
        var running = Process.GetProcessesByName("NewDesk.Shell").Where(p => p.Id != me).ToList();
        if (running.Count == 0) return 0;
        try
        {
            if (EventWaitHandle.TryOpenExisting(Names.ExitRequestEvent, out var request))
                using (request) request.Set();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Could not ask NewDesk to exit: {ex.Message}");
        }
        foreach (var process in running)
            using (process)
                process.WaitForExit(15000);
        return 0;
    }
    public const string ScreenshotsFlag = "--screenshots";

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
            // Every window in every look, light and dark (all their XAML), without showing them.
            foreach (var style in new[] { ShellStyle.Windows11, ShellStyle.Material, ShellStyle.Mac })
            foreach (var light in new[] { true, false })
            {
                Theme.Use(new ShellTheme(style, light, null, transparency: true));
                foreach (var role in style == ShellStyle.Mac ? new[] { BarRole.Dock, BarRole.TopBar } : [BarRole.Taskbar])
                {
                    var bar = new TaskbarWindow(shell, network, status, AppBarScreen.FromPrimaryScreen(), "self-check", role);
                    bar.AllowClose = true;
                    bar.Close();
                }
                var start = new StartMenuWindow(new AppCatalog(Dispatcher.CurrentDispatcher)) { AllowClose = true };
                start.Close();
                new Panels(null, status, network).Close();
                new ThumbnailPreview { AllowClose = true }.Close();
                new SettingsWindow().Close();
                Log.Write($"Self-check: {style} {(light ? "light" : "dark")} windows built.");
            }
            var glass = Glass.Strip(new Size(1920, 1080), new Rect(0, 1008, 1920, 72));
            Log.Write($"Self-check: Mac glass {(glass is null ? "NOT made" : $"made ({glass.Width:0}x{glass.Height:0})")}.");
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
            var openWith = ShellVerbs.OpenWithApps(Path.Combine(Path.GetTempPath(), "newdesk-check.txt"));
            Log.Write($"Self-check: \"Open with\" for .txt offers {openWith.Count} program(s): {string.Join(", ", openWith.Select(a => a.Name))}.");
            var signIn = ShellRegistry.UserValue();
            Log.Write($"Self-check: sign-in shell {(signIn is null ? "(none: Explorer)" : signIn)}, NewDesk {(NewDesk.Core.LogonShell.IsNewDesk(signIn) ? "is" : "is not")} it; Explorer running as shell: {ExplorerShell.IsRunning()}; Files {(FilesApp.IsInstalled ? "installed" : "not installed")}.");
            var tip = InfoTips.Read(Environment.ProcessPath!);
            Log.Write($"Self-check: info tip of a file: {tip?.ReplaceLineEndings(" | ") ?? "NONE"}.");
            CheckDailyTools();
            Log.Write($"Self-check passed ({screens.Count} screen(s), {links} shortcut(s) read, {apps} Start app(s), {files} file(s) found by search).");
            return 0;
        }
        catch (Exception ex)
        {
            Log.Write($"Self-check FAILED: {ex}");
            return 1;
        }
    }

    /// <summary>What only a real Windows can answer: a window kept on top, the sound devices, the pictures' folder, launch groups' icons.</summary>
    private static void CheckDailyTools()
    {
        var window = new Window { Width = 200, Height = 100, ShowInTaskbar = false, ShowActivated = false, Left = 0, Top = 0 };
        window.Show();
        var handle = new WindowInteropHelper(window).Handle;
        bool Becomes(bool on)
        {
            WindowOnTop.Set(handle, on);
            // The request is posted to the window: let it be answered.
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            return WindowOnTop.IsOn(handle) == on;
        }
        var kept = Becomes(true);
        var released = Becomes(false);
        window.Close();
        if (!kept || !released) throw new InvalidOperationException($"always on top did not work (on: {kept}, off: {released})");
        var outputs = Task.Run(Audio.Outputs).GetAwaiter().GetResult();
        var sun = AutoDark.Sun() ?? throw new InvalidOperationException("no sunrise and sunset for automatic dark mode");
        var icon = LaunchGroups.IconOf(new NewDesk.Core.LaunchGroup { Name = "check", Items = [new(Environment.ProcessPath!, null, null, "NewDesk"), new("https://example.org/", null, null, "site")] });
        Log.Write($"Self-check: always on top works; {outputs.Count} sound output(s), choosing one is {(Task.Run(Audio.CanChoose).GetAwaiter().GetResult() ? "available" : "NOT available")}; "
                  + $"sun {sun.Sunrise:t}-{sun.Sunset:t}; full screen in front: {WindowOnTop.IsFullScreenInFront()}; launch group icon {icon.Width:0}x{icon.Height:0}.");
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
        // The only shell is closing: Explorer comes back for this sign-in first (NewDesk stays the
        // sign-in shell for next time; settings has the way back for good).
        if (IsOnlyShell) ExplorerShell.Start("NewDesk closed by the user", forGood: false);
        Shutdown(ShellExitCodes.CleanExit);
    }

    /// <summary>"Back to Explorer" for good: the sign-in shell goes back, Explorer starts, NewDesk closes.</summary>
    public void BackToExplorerForGood()
    {
        if (IsExiting) return;
        if (!ShellRegistry.Uninstall("user chose Explorer in settings"))
        {
            MessageBox.Show(Strings.ShellUninstallFailed, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!IsOnlyShell) return;
        IsExiting = true;
        SignalCleanExit();
        RestoreWindows("back to Explorer for good");
        ExplorerShell.Start("back to Explorer for good", forGood: true);
        Shutdown(ShellExitCodes.CleanExit);
    }

    public const string AfterFlag = "--after";

    /// <summary>
    /// Closes NewDesk the clean way and starts it again (after a backup was brought back). The new copy
    /// waits for this one and its watchdog to be gone first. As the only shell, the change waits for the next sign-in.
    /// </summary>
    public void StartAgain()
    {
        if (IsOnlyShell)
        {
            UiSettings.Reload();
            MessageBox.Show(Strings.BackupOnlyShellRestart, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (Environment.ProcessPath is { } exe)
        {
            var again = new ProcessStartInfo(exe) { UseShellExecute = false };
            again.ArgumentList.Add(AfterFlag);
            again.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Process.Start(again)?.Dispose();
        }
        RestoreAndExit();
    }

    /// <summary>Started again by <see cref="StartAgain"/>: waits for the old copy and its watchdog to close.</summary>
    private static void WaitForOldCopy(string[] args)
    {
        var at = Array.IndexOf(args, AfterFlag);
        if (at < 0 || at + 1 >= args.Length || !int.TryParse(args[at + 1], out var pid)) return;
        try
        {
            using var old = Process.GetProcessById(pid);
            old.WaitForExit(20000);
        }
        catch (ArgumentException) { }
        for (var i = 0; i < 100 && Mutex.TryOpenExisting(Names.WatchdogMutex, out var m); i++)
        {
            m.Dispose();
            Thread.Sleep(100);
        }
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

    /// <summary>Registers the file search key from the settings; false when another program already has it.</summary>
    public bool ApplyFileSearchKey()
    {
        _searchKey?.Dispose();
        _searchKey = null;
        var s = UiSettings.Current;
        if (s.FileSearchKey == 0) return true;
        _searchKey = new GlobalHotkey(0x4E46, s.FileSearchModifiers, s.FileSearchKey);
        return _searchKey.Registered;
    }

    private void OnThreadMessage(ref MSG msg, ref bool handled)
    {
        if (_searchKey?.Is(msg.message, msg.wParam) == true)
        {
            handled = true;
            FileSearchWindow.Toggle();
            return;
        }
        if (EmergencyHotkey.IsHotkeyMessage(msg.message, msg.wParam))
        {
            Log.Write($"Emergency hotkey {_hotkey?.Description} pressed.");
            handled = true;
            RestoreAndExit();
        }
    }

    /// <summary>
    /// Windows' own pop-ups stay off: NewDesk shows its own (only while it is the only shell; next to Explorer
    /// NewDesk shows none, so Windows' must stay), or the user asked not to be disturbed.
    /// </summary>
    private static bool HidesWindowsPopups => (UiSettings.Current.OnlyOwnPopups && IsOnlyShell) || DoNotDisturb.IsOn;

    private static readonly object PopupGate = new();

    /// <summary>Windows' own notification pop-ups off, or back on, as chosen in settings and by do not disturb.</summary>
    public static void ApplyPopupChoice()
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                // One at a time, each asking anew: two quick changes end as the last one.
                lock (PopupGate)
                {
                    var hide = HidesWindowsPopups;
                    var count = hide ? WindowsBanners.Hide() : WindowsBanners.Restore();
                    if (count > 0) Log.Write($"Notifications: Windows' own pop-ups {(hide ? "turned off" : "back on")} for {count} app(s).");
                }
            }
            catch (Exception ex) { Log.Write($"Notifications: could not change Windows' pop-ups: {ex.Message}"); }
        });
    }

    private void RestoreWindows(string reason)
    {
        if (_restored) return;
        _restored = true;
        try
        {
            var back = WindowsBanners.Restore();
            if (back > 0) Log.Write($"Notifications: Windows' own pop-ups back on for {back} app(s).");
        }
        catch (Exception ex) { Log.Write($"Notifications: could not give Windows' pop-ups back: {ex.Message}"); }
        // From here on closing bars must not move the work area again (Windows gets its own back).
        TaskbarWindow.ManagesWorkArea = false;
        Log.Write($"Restoring Windows ({reason}).");
        try { TaskbarWindow.ReleaseAllStrips(); }
        catch (Exception ex) { Log.Write($"Giving the bars' strips back failed: {ex.Message}"); }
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
