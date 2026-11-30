using System.Windows;
using ManagedShell.WindowsTray;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// NewDesk's pop-up panels, one of each, shared by the bars on all monitors. At most one is open.
/// </summary>
internal sealed class Panels
{
    private readonly TrayOverflowPanel _overflow;
    private readonly QuickSettingsPanel _quickSettings;
    private readonly CalendarPanel _calendar;
    private readonly WidgetsPanel _widgets;

    public Panels(NotificationArea? tray, SystemStatus status, NetworkStatus network)
    {
        _overflow = new TrayOverflowPanel(tray);
        _quickSettings = new QuickSettingsPanel(status, network);
        _calendar = new CalendarPanel();
        _widgets = new WidgetsPanel(status);
    }

    private IEnumerable<PanelWindow> All => [_overflow, _quickSettings, _calendar, _widgets];

    public PanelKind OpenKind => All.FirstOrDefault(p => p.IsVisible)?.Kind ?? PanelKind.None;

    private PanelWindow Get(PanelKind kind) => kind switch
    {
        PanelKind.TrayOverflow => _overflow,
        PanelKind.QuickSettings => _quickSettings,
        PanelKind.Widgets => _widgets,
        _ => _calendar,
    };

    public void Open(PanelKind kind, nint barHandle, FrameworkElement anchor)
    {
        var panel = Get(kind);
        if (panel.JustClosed) return; // that click is the one that closed it
        CloseAll();
        try
        {
            panel.Open(barHandle, anchor, centered: kind == PanelKind.TrayOverflow);
        }
        catch (Exception ex)
        {
            // A panel that fails to open must never take the bar down with it.
            Log.Write($"Opening {kind} failed: {ex}");
            panel.HidePanel(fromDeactivate: false);
        }
    }

    public void ShowTrayChoices() => _overflow.ShowChoices();

    public void CloseAll()
    {
        foreach (var p in All) p.HidePanel(fromDeactivate: false);
    }

    public void Close()
    {
        foreach (var p in All)
        {
            try
            {
                p.AllowClose = true;
                p.Close();
            }
            catch (Exception ex)
            {
                Log.Write($"Closing a panel failed: {ex.Message}");
            }
        }
    }
}
