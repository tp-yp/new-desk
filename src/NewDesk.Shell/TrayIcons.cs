using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using ManagedShell.WindowsTray;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Splits the tray icons like Windows 11: the ones the user chose stay on the bar, all the others
/// live in the overflow pop-up behind the arrow. Windows' volume, battery and network icons are not
/// in either list: NewDesk draws its own in the quick settings button.
/// </summary>
internal static class TrayIcons
{
    private static HashSet<string>? _onBar;
    private static readonly List<WeakReference<ICollectionView>> Views = [];

    /// <summary>Drawn by NewDesk itself (quick settings button), so Windows' copies are left out.</summary>
    private static readonly HashSet<Guid> Replaced =
    [
        Guid.Parse(NotificationArea.VOLUME_GUID),
        Guid.Parse(NotificationArea.POWER_GUID),
        Guid.Parse(NotificationArea.NETWORK_GUID),
    ];

    /// <summary>"In use" indicators (microphone, location): always on the bar, as on Windows.</summary>
    private static readonly HashSet<Guid> Indicators =
    [
        Guid.Parse(NotificationArea.MICROPHONE_GUID),
        Guid.Parse(NotificationArea.LOCATION_GUID),
    ];

    public static event Action? Changed;

    private static HashSet<string> OnBar => _onBar ??= LoadOrImport();

    private static HashSet<string> LoadOrImport()
    {
        try
        {
            if (TrayLayout.Load(TraySettings.LayoutFile) is { } saved) return saved;
            var imported = new HashSet<string>(TraySettings.WindowsPromoted(), StringComparer.Ordinal);
            Log.Write($"Tray: first start, {imported.Count} icon(s) on the bar copied from Windows' settings.");
            TrayLayout.Save(TraySettings.LayoutFile, imported);
            return imported;
        }
        catch (Exception ex)
        {
            Log.Write($"Tray: could not load the icon layout ({ex.GetType().Name}: {ex.Message}); all icons go to the overflow.");
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    private static string? KeyOf(NotifyIcon icon) => TrayLayout.KeyOf(icon.Path, icon.GUID, icon.Title);

    public static bool IsIndicator(NotifyIcon icon) => Indicators.Contains(icon.GUID);

    private static bool IsOrdinary(NotifyIcon icon) => !icon.IsHidden && !Replaced.Contains(icon.GUID) && !Indicators.Contains(icon.GUID);

    public static bool IsOnBar(NotifyIcon icon) => KeyOf(icon) is { } key && OnBar.Contains(key);

    public static void SetOnBar(NotifyIcon icon, bool onBar)
    {
        if (KeyOf(icon) is not { } key)
        {
            Log.Write($"Tray: icon \"{icon.Title}\" has no program, GUID or title; its place can't be remembered.");
            return;
        }
        Log.Write($"Tray: {(onBar ? "show on bar" : "move to overflow")}: {key}");
        if (onBar ? !OnBar.Add(key) : !OnBar.Remove(key)) return;
        try
        {
            TrayLayout.Save(TraySettings.LayoutFile, OnBar);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Tray: could not save the icon layout: {ex.Message}");
        }
        RefreshViews();
        Changed?.Invoke();
    }

    private static void RefreshViews()
    {
        foreach (var weak in Views.ToList())
        {
            if (weak.TryGetTarget(out var view)) view.Refresh();
            else Views.Remove(weak);
        }
    }

    /// <summary>App icons the user keeps on the bar.</summary>
    public static ICollectionView BarIcons(NotificationArea tray) => View(tray, i => IsOrdinary(i) && IsOnBar(i));

    /// <summary>Microphone and location "in use" icons.</summary>
    public static ICollectionView IndicatorIcons(NotificationArea tray) => View(tray, i => !i.IsHidden && IsIndicator(i));

    /// <summary>Icons in the pop-up behind the arrow.</summary>
    public static ICollectionView OverflowIcons(NotificationArea tray) => View(tray, i => IsOrdinary(i) && !IsOnBar(i));

    /// <summary>Every app icon, for the "choose icons" list.</summary>
    public static IEnumerable<NotifyIcon> AllIcons(NotificationArea tray) => tray.TrayIcons.Where(IsOrdinary).ToList();

    private static ICollectionView View(NotificationArea tray, Func<NotifyIcon, bool> filter)
    {
        var view = new ListCollectionView(tray.TrayIcons) { Filter = o => o is NotifyIcon icon && filter(icon) };
        view.IsLiveFiltering = true;
        view.LiveFilteringProperties.Add(nameof(NotifyIcon.IsHidden));
        view.LiveFilteringProperties.Add(nameof(NotifyIcon.Path));
        Views.Add(new WeakReference<ICollectionView>(view));
        return view;
    }

    // ---- Mouse input: forwarded to the program that owns the icon, from the bar and from the pop-up ----

    /// <summary>What to open for known tray icons that cannot receive clicks.</summary>
    private static readonly Dictionary<string, string> Fallbacks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SecurityHealthSystray.exe"] = "windowsdefender:",
    };

    public static NotifyIcon? IconOf(object sender) => (sender as FrameworkElement)?.DataContext as NotifyIcon;

    public static void MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (IconOf(sender) is not { } icon) return;
        if (IsIndicator(icon) || icon.CallbackMessage == 0) return;
        icon.Placement = PlacementOf((FrameworkElement)sender);
        icon.IconMouseDown(e.ChangedButton, Input.CursorPositionParam(), Input.DoubleClickTime);
    }

    public static void MouseUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (IconOf(sender) is not { } icon) return;
        // Windows' own "in use" icons ignore clicks forwarded from another taskbar; open their settings.
        if (IsIndicator(icon))
        {
            Shell.Open(SystemIconConverter.SettingsPage(icon));
            return;
        }
        // Some icons (Windows Security among them) reach NewDesk without a callback message, so
        // there is no way to send them a click. Open what they stand for instead, where known.
        if (icon.CallbackMessage == 0)
        {
            if (Fallbacks.TryGetValue(Path.GetFileName(icon.Path ?? ""), out var target)) Shell.Open(target);
            else Log.Write($"Tray icon \"{icon.Title}\" ({icon.Path}) has no callback message; the click cannot be delivered.");
            return;
        }
        icon.Placement = PlacementOf((FrameworkElement)sender);
        icon.IconMouseUp(e.ChangedButton, Input.CursorPositionParam(), Input.DoubleClickTime);
    }

    public static void MouseEnter(object sender)
    {
        if (IconOf(sender) is not { } icon) return;
        icon.Placement = PlacementOf((FrameworkElement)sender);
        icon.IconMouseEnter(Input.CursorPositionParam());
    }

    public static void MouseLeave(object sender) => IconOf(sender)?.IconMouseLeave(Input.CursorPositionParam());

    public static void MouseMove(object sender) => IconOf(sender)?.IconMouseMove(Input.CursorPositionParam());

    /// <summary>The icon's rectangle on screen, in physical pixels, so apps can place their menus next to it.</summary>
    private static ManagedShell.Interop.NativeMethods.Rect PlacementOf(FrameworkElement element)
    {
        var topLeft = element.PointToScreen(new Point(0, 0));
        var bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
        return new ManagedShell.Interop.NativeMethods.Rect
        {
            Left = (int)Math.Min(topLeft.X, bottomRight.X),
            Top = (int)Math.Min(topLeft.Y, bottomRight.Y),
            Right = (int)Math.Max(topLeft.X, bottomRight.X),
            Bottom = (int)Math.Max(topLeft.Y, bottomRight.Y),
        };
    }
}

/// <summary>Opening things (settings pages, programs) with the shell, logging failures.</summary>
internal static class Shell
{
    public static void Open(string target)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write($"Could not open {target}: {ex.Message}");
        }
    }
}
