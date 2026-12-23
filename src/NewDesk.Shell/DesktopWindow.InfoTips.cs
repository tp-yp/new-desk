using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using ManagedShell.ShellFolders;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Resting the mouse on an icon shows what Windows' own desktop shows: the file's type, size, date and so on.
/// Windows writes the text (<see cref="InfoTips"/>); it is read on a thread of its own, because a file on a
/// slow drive may take its time.
/// </summary>
public partial class DesktopWindow
{
    private readonly DispatcherTimer _tipTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _tipEnd = new() { Interval = TimeSpan.FromSeconds(15) };
    private (FrameworkElement Element, ShellItem Item)? _tipFor;
    private ToolTip? _tip;

    private void InitInfoTips()
    {
        _tipTimer.Tick += (_, _) => ReadTip();
        _tipEnd.Tick += (_, _) => HideTip();
        PreviewMouseDown += (_, _) => HideTip();
        PreviewKeyDown += (_, _) => HideTip();
        PreviewMouseWheel += (_, _) => HideTip();
        DragEnter += (_, _) => HideTip();
    }

    private void OnIconMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ShellItem item } element) TipSoon(element, item);
    }

    private void OnIconMouseLeave(object sender, MouseEventArgs e) => HideTip();

    private void TipSoon(FrameworkElement element, ShellItem item)
    {
        HideTip();
        if (_renaming is not null || Mouse.LeftButton == MouseButtonState.Pressed) return;
        _tipFor = (element, item);
        _tipTimer.Start();
    }

    private void HideTip()
    {
        _tipTimer.Stop();
        _tipEnd.Stop();
        _tipFor = null;
        if (_tip is not null) _tip.IsOpen = false;
        _tip = null;
    }

    private void ReadTip()
    {
        _tipTimer.Stop();
        if (_tipFor is not { } wanted || !InfoTips.Wanted) return;
        var path = wanted.Item.Path;
        var reader = new Thread(() =>
        {
            var text = InfoTips.Read(path);
            Dispatcher.BeginInvoke(() =>
            {
                // Only if the mouse still rests on the same icon.
                if (text is null || _tipFor != wanted || !wanted.Element.IsMouseOver || _renaming is not null) return;
                _tip = new ToolTip
                {
                    Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
                    PlacementTarget = wanted.Element,
                    Placement = PlacementMode.Mouse,
                    FlowDirection = _rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                };
                _tip.IsOpen = true;
                _tipEnd.Start();
            });
        }) { IsBackground = true, Name = "NewDesk info tip" };
        reader.SetApartmentState(ApartmentState.STA);
        reader.Start();
    }
}
