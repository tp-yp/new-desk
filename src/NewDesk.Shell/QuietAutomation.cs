using System.Windows;
using System.Windows.Automation.Peers;

namespace NewDesk.Shell;

/// <summary>
/// The taskbar and the desktop change all the time (clock, headlines ticker, widgets). WPF tells
/// accessibility listeners (UI Automation) about every change, and does so while it lays the window out:
/// when a listening program is slow to answer, the whole UI thread waits for it (a hang report showed
/// 6 seconds stuck there). These windows describe themselves without their inner parts, so nothing is
/// sent on each change.
/// </summary>
internal sealed class QuietWindowAutomationPeer(Window owner) : WindowAutomationPeer(owner)
{
    protected override List<AutomationPeer>? GetChildrenCore() => null;
}

public partial class TaskbarWindow
{
    protected override AutomationPeer OnCreateAutomationPeer() => new QuietWindowAutomationPeer(this);
}

public partial class DesktopWindow
{
    protected override AutomationPeer OnCreateAutomationPeer() => new QuietWindowAutomationPeer(this);
}
