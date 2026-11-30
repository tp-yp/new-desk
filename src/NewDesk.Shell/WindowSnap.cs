using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>The light box that shows where a dragged window will snap. Never takes clicks or focus.</summary>
internal sealed class SnapPreview : Window
{
    private nint _handle;

    public SnapPreview()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        var accent = Theme.Current.Accent is SolidColorBrush b ? b.Color : Colors.SteelBlue;
        Content = new Border
        {
            Margin = new Thickness(6),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(0x40, accent.R, accent.G, accent.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xA0, accent.R, accent.G, accent.B)),
            BorderThickness = new Thickness(2),
        };
        SourceInitialized += (_, _) =>
        {
            _handle = new WindowInteropHelper(this).Handle;
            const int GWL_EXSTYLE = -20;
            const long WS_EX_TRANSPARENT = 0x20, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;
            var style = (long)GetWindowLongPtr(_handle, GWL_EXSTYLE);
            SetWindowLongPtr(_handle, GWL_EXSTYLE, (nint)(style | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
        };
    }

    public void ShowAt((int Left, int Top, int Right, int Bottom) box)
    {
        if (!IsVisible) Show();
        _handle = new WindowInteropHelper(this).EnsureHandle();
        Popups.Place(_handle, box.Left, box.Top, box.Right - box.Left, box.Bottom - box.Top);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
}
