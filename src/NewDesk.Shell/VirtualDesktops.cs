using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ManagedShell.WindowsTasks;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Virtual desktops while NewDesk is the only shell (Windows' own live in Explorer): Win+Ctrl+D adds one,
/// Win+Ctrl+Left/Right switch, Win+Ctrl+F4 closes the one in view, Win+Ctrl+Shift+Left/Right take the window
/// in front along. Win+Tab shows them under the open windows. The windows of the other desktops are hidden,
/// and every hidden window comes back when NewDesk exits or stops (see <see cref="DesktopWindows"/>).
/// </summary>
internal sealed class VirtualDesktops
{
    private static readonly string NamesFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "virtual-desktops.json");

    private readonly Func<IReadOnlyList<ApplicationWindow>> _windows;
    private readonly VirtualDesktopSet _set;
    private DesktopPopup? _popup;

    public VirtualDesktops(Func<IReadOnlyList<ApplicationWindow>> windows)
    {
        _windows = windows;
        _set = VirtualDesktopSet.FromNames(VirtualDesktopSet.LoadNames(NamesFile));
        // Windows a run before this one hid and could not show again (both NewDesk and its watchdog stopped).
        DesktopWindows.ShowAllHidden();
        Log.Write($"Virtual desktops: {_set.Count}.");
    }

    public int Count => _set.Count;
    public int Current => _set.Current;

    /// <summary>Raised after any change (a switch, a new or closed desktop, a name).</summary>
    public event Action? Changed;

    public string NameOf(int index) => _set.NameOf(index) ?? string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.VdDefaultName, index + 1);

    private List<nint> VisibleWindows() =>
        DesktopWindows.WithOwned(_windows().Select(w => w.Handle).ToList());

    /// <summary>Brings a desktop into view.</summary>
    public void SwitchTo(int index, nint bringAlong = 0)
    {
        if (index < 0 || index >= _set.Count || index == _set.Current) return;
        Forget();
        var along = bringAlong != 0 ? DesktopWindows.WithOwned([bringAlong]) : [];
        var (hide, show) = _set.SwitchTo(index, VisibleWindows().Except(along).ToList());
        DesktopWindows.Hide(hide);
        DesktopWindows.Show(show);
        Log.Write($"Virtual desktops: now {index + 1} of {_set.Count} ({hide.Count} hidden, {show.Count} shown).");
        Popups.AllowAnyForeground();
        var shown = _windows();
        var front = bringAlong != 0 ? bringAlong : show.FirstOrDefault(h => shown.Any(w => w.Handle == h && !w.IsMinimized));
        if (front != 0) Popups.BringToFront(front);
        ShowIndicator();
        Changed?.Invoke();
    }

    /// <summary>Win+Ctrl+Left/Right (with Shift: the window in front goes along).</summary>
    public void Step(int direction, bool takeWindow)
    {
        var target = _set.Current + direction;
        if (target < 0 || target >= _set.Count)
        {
            ShowIndicator(); // at the end: shows where you are, as Windows does with a little bounce
            return;
        }
        SwitchTo(target, takeWindow ? DesktopWindows.ForegroundProgramWindow() : 0);
    }

    /// <summary>Win+Ctrl+D: a new desktop, brought into view.</summary>
    public void AddAndSwitch()
    {
        var index = _set.Add();
        Save();
        SwitchTo(index);
    }

    /// <summary>A new desktop without leaving this one (the "+" in Win+Tab).</summary>
    public void Add()
    {
        _set.Add();
        Save();
        Changed?.Invoke();
    }

    /// <summary>Closes a desktop; its windows go to the neighbouring one, as in Windows.</summary>
    public void Close(int index)
    {
        if (_set.Count <= 1) return;
        Forget();
        var wasCurrent = index == _set.Current;
        var show = _set.Remove(index);
        DesktopWindows.Show(show);
        Save();
        Log.Write($"Virtual desktops: closed {index + 1}; {_set.Count} left.");
        if (wasCurrent) ShowIndicator();
        Changed?.Invoke();
    }

    public void Rename(int index, string? name)
    {
        _set.Rename(index, name);
        Save();
        Changed?.Invoke();
    }

    /// <summary>Sends a window (with its dialogs) to another desktop.</summary>
    public void Move(nint window, int target)
    {
        if (target < 0 || target >= _set.Count || target == _set.Current) return;
        var group = DesktopWindows.WithOwned([window]);
        if (group.Count == 0) group = [window];
        var moved = group.Where(h => _set.Move(h, target)).ToList();
        DesktopWindows.Hide(moved);
        Changed?.Invoke();
    }

    public bool IsEverywhere(nint window) => _set.IsEverywhere(window);

    public void SetEverywhere(nint window, bool on) => _set.SetEverywhere(window, on);

    /// <summary>How many windows a desktop that is not in view has (for Win+Tab).</summary>
    public int WindowCount(int index) =>
        index == _set.Current ? _windows().Count : _set.WindowsOf(index).Count(h => DesktopWindows.Exists(h) && DesktopWindows.TitleOf(h).Length > 0);

    /// <summary>Windows that closed while hidden.</summary>
    private void Forget()
    {
        foreach (var hwnd in _set.Hidden.ToList())
            if (!DesktopWindows.Exists(hwnd)) _set.Closed(hwnd);
    }

    private void Save()
    {
        try { _set.SaveNames(NamesFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Virtual desktops: could not save names: {ex.Message}"); }
    }

    private void ShowIndicator()
    {
        try
        {
            _popup ??= new DesktopPopup();
            _popup.ShowDesktop(NameOf(_set.Current), _set.Current, _set.Count);
        }
        catch (Exception ex) { Log.Write($"Virtual desktops: indicator failed: {ex.Message}"); }
    }

    /// <summary>The look changed: the indicator is made again in the new look.</summary>
    public void ResetLook()
    {
        _popup?.Close();
        _popup = null;
    }

    /// <summary>The desktops as a row of buttons (for Win+Tab): a click switches, ✕ closes, + adds, right-click renames.</summary>
    public UIElement BuildStrip(Action beforeSwitch)
    {
        var theme = Theme.Current;
        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 2) };
        for (var i = 0; i < _set.Count; i++)
        {
            var index = i;
            var current = i == _set.Current;
            var name = new TextBlock { Text = NameOf(i), Foreground = current ? theme.OnAccentSoft : theme.Text, VerticalAlignment = VerticalAlignment.Center, FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal };
            var count = new TextBlock { Text = $"  {WindowCount(i)}", Foreground = theme.SubtleText, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = name.Foreground });
            content.Children.Add(name);
            content.Children.Add(count);
            Button? close = null;
            if (_set.Count > 1)
            {
                close = new Button
                {
                    Content = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 9 },
                    Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = theme.Text, Padding = new Thickness(6, 2, 6, 2),
                    Margin = new Thickness(8, 0, 0, 0), Cursor = System.Windows.Input.Cursors.Hand, Focusable = false, Visibility = Visibility.Hidden,
                    ToolTip = Strings.VdClose,
                };
                close.Click += (_, e) => { e.Handled = true; Close(index); };
                content.Children.Add(close);
            }
            var chip = new Border
            {
                Child = content, Padding = new Thickness(14, 8, 10, 8), Margin = new Thickness(4),
                CornerRadius = new CornerRadius(theme.IsMaterial ? 20 : 8),
                Background = current ? theme.AccentSoft : theme.Hover, Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = Strings.VdChipHint,
            };
            chip.MouseEnter += (_, _) => { if (close is not null) close.Visibility = Visibility.Visible; };
            chip.MouseLeave += (_, _) => { if (close is not null) close.Visibility = Visibility.Hidden; };
            chip.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                beforeSwitch();
                SwitchTo(index);
            };
            chip.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                beforeSwitch();
                if (InputDialog.Ask(Strings.VdRenameTitle, Strings.VdRenamePrompt, NameOf(index)) is { } newName) Rename(index, newName);
            };
            row.Children.Add(chip);
        }
        var add = new Border
        {
            Child = new TextBlock { Text = "+  " + Strings.VdNew, Foreground = theme.Text, VerticalAlignment = VerticalAlignment.Center },
            Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(4), CornerRadius = new CornerRadius(theme.IsMaterial ? 20 : 8),
            BorderBrush = theme.MenuBorder, BorderThickness = new Thickness(1), Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = Strings.VdNewHint,
        };
        add.MouseLeftButtonUp += (_, e) => { e.Handled = true; AddAndSwitch(); beforeSwitch(); };
        row.Children.Add(add);
        return row;
    }

    /// <summary>The "move to desktop" items for a window's menu (Win+Tab card, taskbar button).</summary>
    public IEnumerable<MenuItem> MenuItemsFor(nint window)
    {
        var move = new MenuItem { Header = Strings.VdMoveTo };
        for (var i = 0; i < _set.Count; i++)
        {
            if (i == _set.Current) continue;
            var index = i;
            var item = new MenuItem { Header = NameOf(i) };
            item.Click += (_, _) => Move(window, index);
            move.Items.Add(item);
        }
        var fresh = new MenuItem { Header = Strings.VdMoveToNew };
        fresh.Click += (_, _) => { var index = _set.Add(); Save(); Move(window, index); };
        move.Items.Add(fresh);
        yield return move;
        var everywhere = new MenuItem { Header = Strings.VdEverywhere, IsCheckable = true, IsChecked = IsEverywhere(window) };
        everywhere.Click += (_, _) => SetEverywhere(window, everywhere.IsChecked);
        yield return everywhere;
    }
}

/// <summary>Which virtual desktop is in view, for a moment after a switch: its name and a dot for each desktop.</summary>
internal sealed class DesktopPopup : ShellPopup
{
    private readonly TextBlock _name = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };

    public DesktopPopup() : base(TimeSpan.FromSeconds(1.2))
    {
        _name.Foreground = Theme.Current.Text;
        var body = new StackPanel { MinWidth = 160 };
        body.Children.Add(_name);
        body.Children.Add(_dots);
        Content = Card(body);
    }

    public void ShowDesktop(string name, int index, int count)
    {
        var theme = Theme.Current;
        _name.Text = name;
        _dots.Children.Clear();
        for (var i = 0; i < count; i++)
            _dots.Children.Add(new Border
            {
                Width = i == index ? 18 : 7, Height = 7, CornerRadius = new CornerRadius(3.5), Margin = new Thickness(3, 0, 3, 0),
                Background = i == index ? theme.Accent : theme.SubtleText,
            });
        ShowFor((area, size) => new Point(area.Left + (area.Width - size.Width) / 2, area.Top + (area.Height - size.Height) / 2));
    }
}
