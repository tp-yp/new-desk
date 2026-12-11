using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// The bar's edit mode ("עריכה" on a right-click of an empty spot): the screen goes dark except the bar,
/// every part of the bar gets a frame, and parts are dragged to another place (in the same part of the bar
/// or another one). A small panel above the bar brings hidden parts back, sets where the programs sit and
/// the bar's height, and ends the editing. Changes are saved at once, the same settings as in NewDesk's settings.
/// </summary>
public partial class TaskbarWindow
{
    private readonly Dictionary<UIElement, BarItem[]> _segmentItems = [];
    private readonly Dictionary<UIElement, BarZone> _segmentZone = [];
    private static bool _editingBars;
    private static readonly List<Window> EditShades = [];
    private static Window? _editPanel;
    private UIElement? _editDragging;
    private Point _pressAt;
    private readonly Border _editMark = new() { CornerRadius = new CornerRadius(2), IsHitTestVisible = false };

    /// <summary>True while the bars are being edited.</summary>
    public static bool EditingBars => _editingBars;

    /// <summary>Right-click on an empty spot of the bar: edit it, or its settings.</summary>
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (e.Handled) return;
        // Only an empty spot: not a button, a program or an icon.
        for (var d = e.OriginalSource as DependencyObject; d is not null && d != this; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is System.Windows.Controls.Primitives.ButtonBase or ListBoxItem or ContentPresenter { Content: TaskGroup } || (d is UIElement u && _segmentItems.ContainsKey(u) && u != TaskList))
                return;
        e.Handled = true;
        var menu = new ContextMenu { PlacementTarget = this, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint, FlowDirection = FlowDirection.RightToLeft };
        menu.Items.Add(MenuItem(_editingBars ? Strings.BarEditDone : Strings.BarEdit, () => { if (_editingBars) EndEditing(); else StartEditing(); }));
        menu.Items.Add(MenuItem(Strings.TaskbarSettings, () => App.OpenSettings()));
        menu.IsOpen = true;
    }

    private static App App2 => (App)Application.Current;

    /// <summary>Darkens every screen but the bars, and lets the bars' parts be dragged.</summary>
    public static void StartEditing()
    {
        if (_editingBars) return;
        // Editing the bar changes the settings: with a password, only after it was typed.
        if (!SettingsLock.Unlock()) return;
        _editingBars = true;
        App2.Panels.CloseAll();
        App2.Previews.HidePreview();
        var bars = Application.Current.Windows.OfType<TaskbarWindow>().ToList();
        foreach (var screen in Popups.AllScreens())
        {
            var shade = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                Topmost = true, ShowActivated = false, Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
                WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, Width = 10, Height = 10,
            };
            shade.SourceInitialized += (_, _) =>
            {
                var handle = new WindowInteropHelper(shade).Handle;
                NoActivate.Apply(handle);
                Popups.Place(handle, screen.Left, screen.Top, screen.Width, screen.Height);
            };
            shade.MouseLeftButtonUp += (_, _) => EndEditing();
            shade.Show();
            EditShades.Add(shade);
        }
        foreach (var bar in bars)
        {
            // The bars above the dark screens.
            Popups.KeepOnTop(bar.Handle);
            bar.ShowEditFrames(true);
        }
        ShowEditPanel(bars.FirstOrDefault(b => b.Screen.Primary) ?? bars.FirstOrDefault());
        Log.Write("Taskbar: editing.");
    }

    public static void EndEditing()
    {
        if (!_editingBars) return;
        _editingBars = false;
        foreach (var shade in EditShades) shade.Close();
        EditShades.Clear();
        _editPanel?.Close();
        _editPanel = null;
        foreach (var bar in Application.Current.Windows.OfType<TaskbarWindow>()) bar.ShowEditFrames(false);
        Log.Write("Taskbar: editing done.");
    }

    /// <summary>A dashed frame around every part (and the programs), so it is clear what can be moved.</summary>
    private void ShowEditFrames(bool on)
    {
        foreach (var (element, _) in _segmentItems)
        {
            if (element is not FrameworkElement part) continue;
            var layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(part);
            if (layer is null) continue;
            foreach (var old in layer.GetAdorners(part)?.OfType<EditFrame>() ?? []) layer.Remove(old);
            if (on) layer.Add(new EditFrame(part, AccentBrush, canHide: !_segmentItems[element].Contains(BarItem.Apps)));
        }
    }

    /// <summary>After the parts were placed again (a change was saved), the frames go on the new places.</summary>
    private void RefreshEditFrames()
    {
        if (_editingBars) Dispatcher.BeginInvoke(() => ShowEditFrames(true), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // ---- Dragging a part ----

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!_editingBars)
        {
            base.OnPreviewMouseLeftButtonDown(e);
            return;
        }
        // While editing nothing on the bar opens or starts: a press picks a part up (or its x hides it).
        e.Handled = true;
        if (e.OriginalSource is EditFrame { CanHide: true } frame && frame.OnClose(e.GetPosition(frame)))
        {
            HideParts(_segmentItems[frame.AdornedElement]);
            return;
        }
        _editDragging = SegmentUnder(e.OriginalSource as DependencyObject);
        _pressAt = e.GetPosition(this);
        if (_editDragging is not null) CaptureMouse();
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (!_editingBars || _editDragging is null || e.LeftButton != MouseButtonState.Pressed) return;
        var at = e.GetPosition(this);
        if (Math.Abs(at.X - _pressAt.X) < 4 && Math.Abs(at.Y - _pressAt.Y) < 4) return;
        _editDragging.Opacity = 0.45;
        ShowEditMark(Target(at));
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_editingBars)
        {
            base.OnPreviewMouseLeftButtonUp(e);
            return;
        }
        e.Handled = true;
        ReleaseMouseCapture();
        HideEditMark();
        if (_editDragging is not { } dragged) return;
        _editDragging = null;
        dragged.Opacity = 1;
        var at = e.GetPosition(this);
        if (Math.Abs(at.X - _pressAt.X) < 4 && Math.Abs(at.Y - _pressAt.Y) < 4) return;
        var (zone, before) = Target(at);
        var items = _segmentItems[dragged];
        var layout = TaskbarLayout.MoveBefore(UiSettings.Current.Layout, items, zone, before);
        if (layout.SequenceEqual(UiSettings.Current.Layout)) return;
        UiSettings.Current.SetLayout(layout);
        UiSettings.Save();
    }

    protected override void OnPreviewMouseRightButtonDown(MouseButtonEventArgs e)
    {
        // While editing, the bar's own right-click menus stay closed.
        if (_editingBars && SegmentUnder(e.OriginalSource as DependencyObject) is not null)
        {
            e.Handled = true;
            return;
        }
        base.OnPreviewMouseRightButtonDown(e);
    }

    protected override void OnPreviewMouseRightButtonUp(MouseButtonEventArgs e)
    {
        // While editing: right-click on a part hides it (the panel above the bar brings it back).
        if (_editingBars && SegmentUnder(e.OriginalSource as DependencyObject) is { } part && _segmentItems[part] is var items && !items.Contains(BarItem.Apps))
        {
            e.Handled = true;
            var menu = new ContextMenu { PlacementTarget = this, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint, FlowDirection = FlowDirection.RightToLeft };
            menu.Items.Add(MenuItem(Strings.BarEditHide, () => HideParts(items)));
            menu.IsOpen = true;
            return;
        }
        base.OnPreviewMouseRightButtonUp(e);
    }

    private static void HideParts(BarItem[] items)
    {
        var layout = UiSettings.Current.Layout.ToList();
        foreach (var item in items) layout = TaskbarLayout.SetVisible(layout, item, false);
        UiSettings.Current.SetLayout(layout);
        UiSettings.Save();
    }

    private UIElement? SegmentUnder(DependencyObject? source)
    {
        // The frame drawn over a part catches the mouse: it stands for its part.
        if (source is EditFrame frame) return _segmentItems.ContainsKey(frame.AdornedElement) ? frame.AdornedElement : null;
        for (var d = source; d is not null && d != this; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is UIElement u && _segmentItems.ContainsKey(u)) return u;
        return null;
    }

    /// <summary>Where a part dropped at this point goes: the part of the bar, and the item it lands before.</summary>
    private (BarZone Zone, BarItem? Before) Target(Point at)
    {
        var zones = ZonesShown;
        var panels = Role == BarRole.Dock ? new[] { MainZone } : new[] { StartZone, MainZone, CornerZone };
        // The part of the bar under the point, or the nearest one.
        StackPanel? best = null;
        var bestDistance = double.MaxValue;
        foreach (var panel in panels)
        {
            if (!panel.IsVisible) continue;
            var topLeft = panel.TranslatePoint(new Point(0, 0), this);
            var rect = new Rect(topLeft, new Size(Math.Max(panel.ActualWidth, 24), Math.Max(panel.ActualHeight, 24)));
            var distance = IsVertical
                ? (at.Y < rect.Top ? rect.Top - at.Y : at.Y > rect.Bottom ? at.Y - rect.Bottom : 0)
                : (at.X < rect.Left ? rect.Left - at.X : at.X > rect.Right ? at.X - rect.Right : 0);
            if (distance < bestDistance) { bestDistance = distance; best = panel; }
        }
        best ??= MainZone;
        var zone = zones[Array.IndexOf(panels, best)];
        // Before the first part whose middle is past the point (in the bar's reading direction).
        var rtl = FlowDirection == FlowDirection.RightToLeft;
        foreach (UIElement child in best.Children)
        {
            if (!_segmentItems.TryGetValue(child, out var items) || child is not FrameworkElement part || !part.IsVisible) continue;
            var middle = part.TranslatePoint(new Point(part.ActualWidth / 2, part.ActualHeight / 2), this);
            var past = IsVertical ? at.Y < middle.Y : rtl ? at.X > middle.X : at.X < middle.X;
            if (past) return (zone, items[0]);
        }
        return (zone, null);
    }

    private void ShowEditMark((BarZone Zone, BarItem? Before) target)
    {
        HideEditMark();
        var panels = Role == BarRole.Dock ? new[] { MainZone } : new[] { StartZone, MainZone, CornerZone };
        var panel = panels[Array.IndexOf(ZonesShown, target.Zone)];
        var index = panel.Children.Count;
        if (target.Before is { } before)
            for (var i = 0; i < panel.Children.Count; i++)
                if (_segmentItems.TryGetValue(panel.Children[i], out var items) && items.Contains(before)) { index = i; break; }
        _editMark.Background = AccentBrush;
        _editMark.Width = IsVertical ? Math.Max(16, ActualWidth - 16) : 4;
        _editMark.Height = IsVertical ? 4 : Math.Max(16, Metrics.ButtonHeight - 8);
        _editMark.Margin = new Thickness(2);
        panel.Children.Insert(index, _editMark);
    }

    private void HideEditMark()
    {
        if (_editMark.Parent is Panel parent) parent.Children.Remove(_editMark);
    }

    // ---- The panel above the bar ----

    private static void ShowEditPanel(TaskbarWindow? bar)
    {
        if (bar is null) return;
        var theme = Theme.Current;
        var window = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true, ShowActivated = false,
            SizeToContent = SizeToContent.WidthAndHeight, Background = theme.SolidMenu, Foreground = theme.Text,
            BorderBrush = theme.MenuBorder, BorderThickness = new Thickness(1), FlowDirection = FlowDirection.RightToLeft,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), WindowStartupLocation = WindowStartupLocation.Manual,
        };
        var content = new StackPanel { Margin = new Thickness(14, 10, 14, 12), MaxWidth = 640 };
        window.Content = content;

        void Fill()
        {
            content.Children.Clear();
            var settings = UiSettings.Current;
            var top = new DockPanel { LastChildFill = true };
            var done = new Button { Content = Strings.BarEditDone, Padding = new Thickness(16, 5, 16, 5), Margin = new Thickness(12, 0, 0, 0) };
            done.Click += (_, _) => EndEditing();
            DockPanel.SetDock(done, Dock.Right);
            top.Children.Add(done);
            top.Children.Add(new TextBlock { Text = Strings.BarEditHint, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 });
            content.Children.Add(top);

            // Parts that are hidden, to bring back.
            var hidden = settings.Layout.Where(s => !s.Visible && s.Item != BarItem.Apps).ToList();
            if (hidden.Count > 0)
            {
                content.Children.Add(new TextBlock { Text = Strings.BarEditHidden, Foreground = theme.SubtleText, FontSize = 12, Margin = new Thickness(0, 10, 0, 4) });
                var chips = new WrapPanel();
                foreach (var slot in hidden)
                {
                    var chip = new Button { Content = "+  " + SettingsWindow.ItemName(slot.Item), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6) };
                    var item = slot.Item;
                    chip.Click += (_, _) =>
                    {
                        UiSettings.Current.SetLayout(TaskbarLayout.SetVisible(UiSettings.Current.Layout, item, true));
                        UiSettings.Save();
                    };
                    chips.Children.Add(chip);
                }
                content.Children.Add(chips);
            }

            // Where the programs sit, and how tall the bar is (not in the Mac look, which has its own).
            if (!theme.IsMac)
            {
                var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
                row.Children.Add(new TextBlock { Text = Strings.BarEditAlign, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
                foreach (var (value, text) in new[] { (AppsAlignment.Center, Strings.BarEditCenter), (AppsAlignment.Start, Strings.BarEditSide) })
                {
                    var choice = new System.Windows.Controls.Primitives.ToggleButton { Content = text, IsChecked = settings.AppsAlignment == value, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0) };
                    choice.Click += (_, _) => { UiSettings.Current.AppsAlignment = value; UiSettings.Save(); };
                    row.Children.Add(choice);
                }
                row.Children.Add(new TextBlock { Text = Strings.BarEditHeight, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 8, 0) });
                var heights = TaskbarLayout.Heights;
                var now = TaskbarLayout.ClampHeight(settings.TaskbarHeight);
                foreach (var (glyph, step) in new[] { ("−", -1), ("+", +1) })
                {
                    var button = new Button { Content = glyph, Width = 32, Padding = new Thickness(0, 2, 0, 2), Margin = new Thickness(0, 0, 4, 0) };
                    var index = heights.ToList().IndexOf(now) + step;
                    button.IsEnabled = index >= 0 && index < heights.Count;
                    button.Click += (_, _) =>
                    {
                        if (index < 0 || index >= heights.Count) return;
                        UiSettings.Current.TaskbarHeight = heights[index];
                        UiSettings.Save();
                    };
                    row.Children.Add(button);
                }
                content.Children.Add(row);
            }
        }

        Fill();
        void OnChanged() => window.Dispatcher.BeginInvoke(() =>
        {
            if (!_editingBars) return;
            Fill();
            window.Dispatcher.BeginInvoke(() => Place(window, bar), System.Windows.Threading.DispatcherPriority.Loaded);
        });
        UiSettings.Changed += OnChanged;
        window.Closed += (_, _) => UiSettings.Changed -= OnChanged;
        window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            NoActivate.Apply(handle);
            Popups.RoundCorners(handle);
        };
        window.Show();
        Place(window, bar);
        _editPanel = window;
    }

    /// <summary>The panel in the middle of the screen, just inside from the bar's edge.</summary>
    private static void Place(Window window, TaskbarWindow bar)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var source = HwndSource.FromHwnd(handle);
        var scale = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        var width = (int)(window.ActualWidth * scale);
        var height = (int)(window.ActualHeight * scale);
        var barRect = Popups.WindowRect(bar.Handle);
        var screen = Popups.ScreenOf(bar.Handle);
        var x = screen.Left + (screen.Width - width) / 2;
        var gap = (int)(16 * scale);
        var y = bar.Edge switch
        {
            BarEdge.Top => barRect.Bottom + gap,
            BarEdge.Bottom => barRect.Top - gap - height,
            _ => screen.Top + (screen.Height - height) / 2,
        };
        Popups.Place(handle, x, y, width, height);
    }

    /// <summary>A dashed rounded frame drawn over a part of the bar while editing, with a small x in its corner that hides the part.</summary>
    private sealed class EditFrame(UIElement adorned, Brush brush, bool canHide) : System.Windows.Documents.Adorner(adorned)
    {
        private const double CloseSize = 15;
        private readonly Pen _pen = new(brush, 1.5) { DashStyle = new DashStyle([3, 2], 0) };
        private static readonly Brush CloseBack = Freeze(new SolidColorBrush(Color.FromRgb(196, 43, 28)));
        private static readonly Pen CloseRing = Freeze(new Pen(Brushes.White, 1.2));
        private static readonly Pen CloseLines = Freeze(new Pen(Brushes.White, 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

        public bool CanHide => canHide;

        private Rect CloseRect => new(0, 0, CloseSize, CloseSize);

        /// <summary>True when the point (in the frame) is on its x.</summary>
        public bool OnClose(Point at)
        {
            var r = CloseRect;
            r.Inflate(3, 3);
            return r.Contains(at);
        }

        protected override void OnRender(DrawingContext context)
        {
            var size = AdornedElement.RenderSize;
            context.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)), _pen, new Rect(1, 1, Math.Max(0, size.Width - 2), Math.Max(0, size.Height - 2)), 5, 5);
            if (!canHide) return;
            var r = CloseRect;
            var center = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
            context.DrawEllipse(CloseBack, CloseRing, center, r.Width / 2, r.Height / 2);
            const double arm = 3.2;
            context.DrawLine(CloseLines, new Point(center.X - arm, center.Y - arm), new Point(center.X + arm, center.Y + arm));
            context.DrawLine(CloseLines, new Point(center.X + arm, center.Y - arm), new Point(center.X - arm, center.Y + arm));
        }

        private static T Freeze<T>(T value) where T : Freezable
        {
            value.Freeze();
            return value;
        }
    }
}
