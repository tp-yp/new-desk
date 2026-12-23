using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using NewDesk.Platform;
using NewDesk.Shell.Translation;

namespace NewDesk.Shell;

/// <summary>
/// NewDesk's own snipping tool (Win+Shift+S, and PrintScreen when Windows is set so): the screens freeze,
/// the user drags over a part of them, and that part is copied (and can be saved). In text mode the
/// text in the part is read with Windows' own text recognition and copied as text.
/// Works whether Explorer runs or not, since it needs nothing of Explorer's.
/// </summary>
internal sealed class SnipWindow : Window
{
    private static SnipWindow? _open;

    private readonly BitmapSource _screen;
    private readonly double _scale;
    private readonly Rect _area;
    private readonly ShellTheme _theme = Theme.Current;
    private readonly Canvas _canvas = new();
    private readonly Path _dim = new() { Fill = new SolidColorBrush(Color.FromArgb(0x88, 0, 0, 0)), IsHitTestVisible = false };
    private readonly Rectangle _frame = new() { Stroke = Brushes.White, StrokeThickness = 1.5, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Border _actions;
    private readonly TextBlock _status = new() { Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly ToggleButton _imageMode;
    private readonly ToggleButton _textMode;
    private Point _start;
    private Rect _selection = Rect.Empty;
    private bool _dragging;
    private BitmapSource? _snip;
    private readonly StackPanel _actionItems = new() { Orientation = Orientation.Horizontal };
    private UIElement[] _snipActions = [];
    private Canvas? _overlay;
    private string _translation = "";

    // Marking: what was drawn over the part, the part as it was taken, and when.
    private SnipMarks? _marks;
    private BitmapSource? _clean;
    private DateTimeOffset _taken;
    private bool _marking;

    /// <summary>Opens the snipping tool (again in front when it is already open). Text mode starts in text mode.</summary>
    public static void Start(bool textMode = false)
    {
        if (_open is not null)
        {
            _open.Activate();
            return;
        }
        if (ShellScreenshot.CaptureScreens(out var area) is not { } screen) return;
        _open = new SnipWindow(screen, area, textMode);
        _open.Closed += (_, _) => _open = null;
        Popups.AllowAnyForeground();
        _open.Show();
        _open.Activate();
    }

    private SnipWindow(BitmapSource screen, Rect area, bool textMode)
    {
        _screen = screen;
        _area = area;
        _scale = screen.PixelWidth / Math.Max(1, area.Width);
        Title = Strings.SnipTitle;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Left = area.Left;
        Top = area.Top;
        Width = area.Width;
        Height = area.Height;
        Background = Brushes.Black;
        Cursor = Cursors.Cross;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FlowDirection = FlowDirection.LeftToRight; // screen coordinates; the bars inside are right to left

        var picture = new Image { Source = screen, Width = area.Width, Height = area.Height, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.NearestNeighbor);
        _canvas.Children.Add(picture);
        _canvas.Children.Add(_dim);
        _canvas.Children.Add(_frame);

        // The bar at the top: what to take, and close.
        _imageMode = ModeButton("", Strings.SnipModeImage);
        _textMode = ModeButton("", Strings.SnipModeText);
        _imageMode.IsChecked = !textMode;
        _textMode.IsChecked = textMode;
        _imageMode.Click += (_, _) => SetMode(text: false);
        _textMode.Click += (_, _) => SetMode(text: true);
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        top.Children.Add(_imageMode);
        top.Children.Add(_textMode);
        top.Children.Add(Tool("", Strings.SnipWholeScreen, () => Take(new Rect(0, 0, _area.Width, _area.Height))));
        top.Children.Add(Tool("", Strings.SnipClose, Close));
        var hint = new TextBlock { Text = Strings.SnipHint, Foreground = _theme.SubtleText, Margin = new Thickness(10, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        top.Children.Add(hint);
        var bar = Bar(top);
        _canvas.Children.Add(bar);
        bar.Loaded += (_, _) =>
        {
            // The middle of the main screen (the screens' area can start left of it).
            var main = new Point(-_area.Left + SystemParameters.PrimaryScreenWidth / 2, -_area.Top + 16);
            Canvas.SetLeft(bar, main.X - bar.ActualWidth / 2);
            Canvas.SetTop(bar, main.Y);
        };

        // The bar under a taken part: save, read its text, close.
        var actions = _actionItems;
        actions.Children.Add(_status);
        actions.Children.Add(Tool("", Strings.SnipCopy, CopyAgain));
        actions.Children.Add(Tool("", Strings.SnipSave, SaveAs));
        actions.Children.Add(Tool("", Strings.SnipReadText, () => _ = ReadText()));
        actions.Children.Add(Tool("\uE70F", Strings.SnipMark, StartMarking));
        actions.Children.Add(Tool("\uF2B7", Strings.TrButton, () => _ = ReadText(translate: true)));
        actions.Children.Add(Tool("", Strings.SnipDone, Close));
        _snipActions = [.. actions.Children.Cast<UIElement>()];
        _actions = Bar(actions);
        _actions.Visibility = Visibility.Collapsed;
        _canvas.Children.Add(_actions);

        Content = _canvas;
        UpdateDim();

        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
        MouseRightButtonUp += (_, _) => { if (!_marking) Close(); };
        KeyDown += OnKey;
        Deactivated += (_, _) => { if (_snip is null && !_dragging && IsLoaded) Activate(); };
        Log.Write("Snip: opened.");
    }

    private bool TextMode => _textMode.IsChecked == true;

    private void SetMode(bool text)
    {
        _textMode.IsChecked = text;
        _imageMode.IsChecked = !text;
    }

    // ---- Choosing the part ----

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        // While marking, a click beside the part must not throw the drawing away.
        if (_marking || IsOnBar(e.OriginalSource as DependencyObject)) return;
        _start = e.GetPosition(_canvas);
        _dragging = true;
        _snip = null;
        RemoveMarks();
        RemoveOverlay();
        _actions.Visibility = Visibility.Collapsed;
        _selection = new Rect(_start, _start);
        _frame.Visibility = Visibility.Visible;
        UpdateDim();
        CaptureMouse();
        e.Handled = true;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        _selection = new Rect(_start, e.GetPosition(_canvas));
        UpdateDim();
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        if (_selection.Width < 4 || _selection.Height < 4)
        {
            _selection = Rect.Empty;
            _frame.Visibility = Visibility.Collapsed;
            UpdateDim();
            return;
        }
        Take(_selection);
    }

    private bool IsOnBar(DependencyObject? element)
    {
        for (var e = element; e is not null; e = e is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(e) : LogicalTreeHelper.GetParent(e))
            if (e is Border b && b.Tag as string == "bar") return true;
        return false;
    }

    private void UpdateDim()
    {
        var all = new RectangleGeometry(new Rect(0, 0, _area.Width, _area.Height));
        _dim.Data = _selection.IsEmpty ? all : new CombinedGeometry(GeometryCombineMode.Exclude, all, new RectangleGeometry(_selection));
        if (!_selection.IsEmpty)
        {
            Canvas.SetLeft(_frame, _selection.X - 1);
            Canvas.SetTop(_frame, _selection.Y - 1);
            _frame.Width = _selection.Width + 2;
            _frame.Height = _selection.Height + 2;
        }
    }

    // ---- The taken part ----

    private void Take(Rect part)
    {
        _selection = part;
        _frame.Visibility = Visibility.Visible;
        UpdateDim();
        var x = (int)Math.Round(part.X * _scale);
        var y = (int)Math.Round(part.Y * _scale);
        var w = Math.Min((int)Math.Round(part.Width * _scale), _screen.PixelWidth - x);
        var h = Math.Min((int)Math.Round(part.Height * _scale), _screen.PixelHeight - y);
        if (w <= 0 || h <= 0) return;
        var snip = new CroppedBitmap(_screen, new Int32Rect(x, y, w, h));
        snip.Freeze();
        RemoveMarks();
        _snip = _clean = snip;
        _taken = DateTimeOffset.Now;
        if (TextMode)
        {
            _ = ReadText();
            return;
        }
        CopyAgain();
        ShowActions();
    }

    private void ShowActions()
    {
        _actions.Visibility = Visibility.Visible;
        _actions.UpdateLayout();
        var left = Math.Clamp(_selection.Right - _actions.ActualWidth, 8, _area.Width - _actions.ActualWidth - 8);
        var below = _selection.Bottom + 10;
        var top = below + _actions.ActualHeight < _area.Height - 8 ? below : Math.Max(8, _selection.Top - _actions.ActualHeight - 10);
        if (top < 8) top = _selection.Bottom - _actions.ActualHeight - 10;
        Canvas.SetLeft(_actions, left);
        Canvas.SetTop(_actions, top);
    }

    private void CopyAgain()
    {
        if (_snip is null) return;
        try
        {
            Clipboard.SetImage(_snip);
            _status.Text = Strings.SnipCopied;
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            Log.Write($"Snip: copying failed: {ex.Message}");
            _status.Text = "";
        }
    }

    private void SaveAs()
    {
        if (_snip is null) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = Strings.SnipSave,
            FileName = string.Format(CultureInfo.InvariantCulture, "Screenshot {0:yyyy-MM-dd HHmmss}.png", DateTime.Now),
            Filter = "PNG|*.png",
            InitialDirectory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots"),
        };
        Topmost = false;
        try
        {
            if (dialog.ShowDialog(this) != true) return;
            ShellScreenshot.SavePng(_snip, dialog.FileName);
            Log.Write($"Snip: saved {dialog.FileName}");
            Close();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
        {
            Log.Write($"Snip: saving failed: {ex.Message}");
            MessageBox.Show(this, ex.Message, Strings.SnipTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (IsLoaded) Topmost = true;
        }
    }

    // ---- Marking ----

    /// <summary>Draw on the part: the bar shows the drawing tools until the user is done.</summary>
    private void StartMarking()
    {
        if (_clean is null || _marking) return;
        if (_marks is null)
        {
            _marks = new SnipMarks(_clean, _scale, _selection, _canvas);
            _canvas.Children.Insert(_canvas.Children.IndexOf(_frame) + 1, _marks);
        }
        _marks.IsHitTestVisible = true;
        _marking = true;

        _actionItems.Children.Clear();
        var tools = new List<(ToggleButton Button, MarkTool Tool)>();
        var colors = new List<(Border Dot, Color Color)>();
        void Refresh()
        {
            foreach (var (button, tool) in tools) button.IsChecked = _marks.Tool == tool;
            foreach (var (dot, color) in colors)
            {
                dot.BorderBrush = _marks.Color == color ? _theme.Text : Brushes.Transparent;
                dot.Opacity = _marks.Tool == MarkTool.Blur ? 0.35 : 1;
            }
        }
        foreach (var (tool, glyph, text) in new[]
                 {
                     (MarkTool.Arrow, "\uE72A", Strings.MarkArrow), (MarkTool.Frame, "\uE739", Strings.MarkFrame), (MarkTool.Marker, "\uE7E6", Strings.MarkMarker),
                     (MarkTool.Text, "\uE8D2", Strings.MarkText), (MarkTool.Blur, "\uE727", Strings.MarkBlur),
                 })
        {
            var button = ModeButton(glyph, text);
            button.Click += (_, _) => { _marks.Use(tool); Refresh(); };
            tools.Add((button, tool));
            _actionItems.Children.Add(button);
        }
        foreach (var color in new[] { Color.FromRgb(0xE5, 0x39, 0x35), Colors.Yellow, Color.FromRgb(0x43, 0xA0, 0x47), Color.FromRgb(0x1E, 0x88, 0xE5), Colors.Black, Colors.White })
        {
            var dot = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2), Padding = new Thickness(2), Margin = new Thickness(1, 0, 1, 0),
                Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, ToolTip = Strings.MarkColor,
                Child = new Ellipse { Fill = new SolidColorBrush(color), Stroke = Brushes.Gray, StrokeThickness = 0.8 },
            };
            dot.MouseLeftButtonDown += (_, e) => { e.Handled = true; _marks.Use(color); Refresh(); };
            colors.Add((dot, color));
            _actionItems.Children.Add(dot);
        }
        var undo = Tool("\uE7A7", "", _marks.Undo);
        undo.ToolTip = Strings.MarkUndo;
        _actionItems.Children.Add(undo);
        _actionItems.Children.Add(Tool("\uE74E", Strings.SnipSave, () => { FinishMarks(); SaveAs(); }));
        _actionItems.Children.Add(Tool("\uE8FB", Strings.MarkDone, StopMarking));
        Refresh();
        ShowActions();
    }

    /// <summary>The picture to copy, save and read text from is now the one with the marks.</summary>
    private void FinishMarks()
    {
        if (_marks is null) return;
        try { _snip = _marks.Flatten(); }
        catch (Exception ex) when (ex is OutOfMemoryException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Log.Write($"Snip: drawing the marks into the picture failed: {ex.Message}");
            return;
        }
        // Details were hidden: the picture that still shows them must not wait in the clipboard history.
        if (_marks.HidesDetails && _clean is not null) ClipboardService.Current?.ForgetPictures(_taken, _clean.PixelWidth, _clean.PixelHeight);
        CopyAgain();
    }

    /// <summary>Back to the usual actions, with the marked picture copied.</summary>
    private void StopMarking()
    {
        if (_marks is null || !_marking) return;
        FinishMarks();
        _marking = false;
        _marks.IsHitTestVisible = false;
        ShowSnipActions();
        if (_marks.Any && _status.Text.Length > 0) _status.Text = Strings.MarkCopied;
        ShowActions();
    }

    private void RemoveMarks()
    {
        if (_marks is null) return;
        _marks.EndTyping(keep: false);
        _canvas.Children.Remove(_marks);
        _marks = null;
        if (_marking) ShowSnipActions();
        _marking = false;
    }

    private void ShowSnipActions()
    {
        _actionItems.Children.Clear();
        foreach (var item in _snipActions) _actionItems.Children.Add(item);
    }

    /// <summary>For the screenshots: a taken part with one of each mark, and the drawing tools.</summary>
    internal static SnipWindow Sample(BitmapSource screen, Rect part)
    {
        var window = new SnipWindow(screen, new Rect(0, 0, screen.PixelWidth, screen.PixelHeight), textMode: false) { ShowActivated = false };
        window.Show();
        window._selection = part;
        window._frame.Visibility = Visibility.Visible;
        window.UpdateDim();
        window._clean = window._snip = new CroppedBitmap(screen, new Int32Rect((int)part.X, (int)part.Y, (int)part.Width, (int)part.Height));
        window.StartMarking();
        window._marks!.DrawSamples("כאן לוחצים");
        return window;
    }

    /// <summary>For the screenshots: the picture that would be copied.</summary>
    internal BitmapSource Marked() => _marks!.Flatten();

    private async Task ReadText(bool translate = false)
    {
        if (_snip is null) return;
        var snip = _snip;
        if (translate && UiSettings.Current.SnipTranslateOnScreen && OfflineTranslator.IsInstalled && await TranslateOnScreen(snip)) return;
        _status.Text = Strings.SnipReading;
        if (_actions.Visibility != Visibility.Visible) ShowActions();
        string? text;
        try
        {
            text = await TextFromImage.ReadAsync(snip);
        }
        catch (Exception ex)
        {
            Log.Write($"Snip: reading text failed: {ex.Message}");
            text = null;
        }
        Close();
        SnipTextWindow.Show(text, translate);
    }

    // ---- Translation drawn over the picture ----

    /// <summary>
    /// Reads the paragraphs of the snip with where each one is, translates them, and covers each original with its
    /// translation, on a patch of the background's color. False when the text's places cannot be read here.
    /// </summary>
    private async Task<bool> TranslateOnScreen(BitmapSource snip)
    {
        _status.Text = Strings.TrReadingTranslating;
        if (_actions.Visibility != Visibility.Visible) ShowActions();
        List<TextFromImage.Area>? areas;
        try { areas = await TextFromImage.ReadAreasAsync(snip); }
        catch (Exception ex)
        {
            Log.Write($"Snip: reading text with places failed: {ex.Message}");
            areas = null;
        }
        if (areas is null) return false; // no Tesseract here: the text window shows the translation instead
        if (!ReferenceEquals(snip, _snip)) return true; // another part was taken meanwhile
        if (areas.Count == 0)
        {
            _status.Text = Strings.SnipNoText;
            return true;
        }

        // One direction for the whole snip (by all its letters), so only one model is loaded; paragraphs without
        // letters of that language (numbers, icons read as letters) keep their original.
        var direction = OfflineTranslator.DirectionFor(string.Join(" ", areas.Select(a => a.Text)));
        var worth = areas.Where(a => OfflineTranslator.SourceLetters(a.Text, direction) >= 2).ToList();
        var pixels = Pixels(snip, out var stride);
        _overlay = new Canvas { IsHitTestVisible = false };
        Canvas.SetLeft(_overlay, _selection.X);
        Canvas.SetTop(_overlay, _selection.Y);
        _canvas.Children.Insert(_canvas.Children.IndexOf(_frame) + 1, _overlay);
        var overlay = _overlay;

        var translated = new List<(TextFromImage.Area Area, string Text, string Direction)>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            foreach (var area in worth)
            {
                _status.Text = string.Format(CultureInfo.CurrentCulture, Strings.TrProgress, translated.Count + 1, worth.Count);
                var (text, _) = await OfflineTranslator.TranslateAsync(area.Text, direction);
                if (!ReferenceEquals(snip, _snip) || overlay != _overlay) return true;
                if (text.Length == 0) continue;
                translated.Add((area, text, direction));
                // Each paragraph shows as soon as it is translated.
                overlay.Children.Add(Patch(area, text, direction, pixels, stride, snip.PixelWidth, snip.PixelHeight));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Write($"Snip: translating on screen failed: {ex}");
            _status.Text = string.Format(CultureInfo.CurrentCulture, Strings.TrFailed, ex.Message);
            return true;
        }
        Log.Write($"Snip: {areas.Count} paragraphs read, {worth.Count} translated ({direction}) in {clock.ElapsedMilliseconds} ms.");

        _translation = string.Join(Environment.NewLine, translated.Select(t => t.Text));
        try { Clipboard.SetText(_translation); }
        catch (System.Runtime.InteropServices.COMException) { }

        // The bar now works on the translation.
        _status.Text = Strings.TrOnScreenCopied;
        _actionItems.Children.Clear();
        _actionItems.Children.Add(_status);
        Button? toggle = null;
        toggle = Tool("\uE7B3", Strings.TrShowOriginal, () =>
        {
            if (_overlay is null) return;
            var showing = _overlay.Visibility == Visibility.Visible;
            _overlay.Visibility = showing ? Visibility.Collapsed : Visibility.Visible;
            toggle!.Content = Label("\uE7B3", showing ? Strings.TrShowTranslation : Strings.TrShowOriginal);
        });
        _actionItems.Children.Add(toggle);
        _actionItems.Children.Add(Tool("\uE8C8", Strings.TrCopy, () =>
        {
            try { Clipboard.SetText(_translation); _status.Text = Strings.TrOnScreenCopied; }
            catch (System.Runtime.InteropServices.COMException) { }
        }));
        _actionItems.Children.Add(Tool("\uE8A7", Strings.TrInWindow, () =>
        {
            var original = string.Join(Environment.NewLine + Environment.NewLine, areas.Select(a => a.Text));
            Close();
            SnipTextWindow.Show(original, translate: true);
        }));
        _actionItems.Children.Add(Tool("\uE8FB", Strings.SnipDone, Close));
        ShowActions();
        return true;
    }

    private void RemoveOverlay()
    {
        if (_overlay is not null) _canvas.Children.Remove(_overlay);
        _overlay = null;
        _translation = "";
        if (_snipActions.Length == 0 || _actionItems.Children.Count == _snipActions.Length && _actionItems.Children[0] == _snipActions[0]) return;
        _actionItems.Children.Clear();
        foreach (var item in _snipActions) _actionItems.Children.Add(item);
    }

    private static byte[] Pixels(BitmapSource picture, out int stride)
    {
        var bgra = picture.Format == PixelFormats.Bgra32 ? picture : new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
        stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    /// <summary>One translated paragraph: a patch of the background's color over the original, with the translation fitted in.</summary>
    private Border Patch(TextFromImage.Area area, string text, string direction, byte[] pixels, int stride, int width, int height)
    {
        // The background: the most common color along the paragraph's edge (a little outside it).
        var box = area.Box;
        var counts = new Dictionary<int, int>();
        void Sample(int x, int y)
        {
            x = Math.Clamp(x, 0, width - 1);
            y = Math.Clamp(y, 0, height - 1);
            var i = y * stride + x * 4;
            var key = (pixels[i + 2] & 0xF8) << 16 | (pixels[i + 1] & 0xF8) << 8 | (pixels[i] & 0xF8);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        for (var x = box.X - 2; x <= box.X + box.Width + 2; x += 2) { Sample(x, box.Y - 2); Sample(x, box.Y + box.Height + 1); }
        for (var y = box.Y - 2; y <= box.Y + box.Height + 2; y += 2) { Sample(box.X - 2, y); Sample(box.X + box.Width + 1, y); }
        var common = counts.Count == 0 ? 0xF8F8F8 : counts.MaxBy(kv => kv.Value).Key;
        var back = Color.FromRgb((byte)((common >> 16) | 4), (byte)(((common >> 8) & 0xFF) | 4), (byte)((common & 0xFF) | 4));
        var light = 0.299 * back.R + 0.587 * back.G + 0.114 * back.B > 140;

        // In the screen's units (the snip is in the screen's pixels).
        var left = box.X / _scale - 2;
        var top = box.Y / _scale - 1;
        var boxWidth = box.Width / _scale + 4;
        var boxHeight = box.Height / _scale + 2;
        var hebrew = direction == OfflineTranslator.EnglishToHebrew;
        var block = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Foreground = light ? Brushes.Black : Brushes.White,
            FlowDirection = hebrew ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            TextAlignment = TextAlignment.Left,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
        };
        // The biggest letters that fit the original's place, starting from about the original's own size.
        var size = Math.Clamp(boxHeight / area.Lines * 0.72, 8, 40);
        for (; size > 8; size -= 0.5)
        {
            block.FontSize = size;
            block.Measure(new Size(boxWidth - 4, double.PositiveInfinity));
            if (block.DesiredSize.Height <= boxHeight) break;
        }
        block.FontSize = size;
        block.Measure(new Size(boxWidth - 4, double.PositiveInfinity));
        var patch = new Border
        {
            Background = new SolidColorBrush(back),
            Padding = new Thickness(2, 0, 2, 0),
            Width = boxWidth,
            MinHeight = boxHeight,
            Child = block,
        };
        Canvas.SetLeft(patch, left);
        Canvas.SetTop(patch, top);
        return patch;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        // Letters belong to the text being typed on the picture, not to the shortcuts.
        if (_marks?.IsTyping == true) return;
        switch (e.Key)
        {
            case Key.Z when _marking && Keyboard.Modifiers == ModifierKeys.Control:
                _marks?.Undo();
                break;
            case Key.Escape or Key.Enter when _marking:
                StopMarking();
                break;
            case Key.C when _marking && Keyboard.Modifiers == ModifierKeys.Control:
                StopMarking();
                break;
            case Key.S when _marking && Keyboard.Modifiers == ModifierKeys.Control:
                FinishMarks();
                SaveAs();
                break;
            case Key.T when _marking:
                break;
            case Key.Escape:
                Close();
                break;
            case Key.Enter when _snip is not null:
                Close();
                break;
            case Key.C when Keyboard.Modifiers == ModifierKeys.Control:
                CopyAgain();
                break;
            case Key.S when Keyboard.Modifiers == ModifierKeys.Control:
                SaveAs();
                break;
            case Key.T when Keyboard.Modifiers == ModifierKeys.None:
                SetMode(!TextMode);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // ---- Look ----

    private Border Bar(UIElement child)
    {
        var bar = new Border
        {
        Tag = "bar",
        Background = _theme.SolidMenu,
        BorderBrush = _theme.MenuBorder,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(_theme.IsMaterial ? 22 : 10),
        Padding = new Thickness(6),
        Cursor = Cursors.Arrow,
        FlowDirection = FlowDirection.RightToLeft,
        Child = child,
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = 0.35 },
        };
        TextElement.SetForeground(bar, _theme.Text);
        return bar;
    }

    private Button Tool(string glyph, string text, Action action)
    {
        var button = new Button { Content = Label(glyph, text), Template = FlatTemplate(), Focusable = false, Foreground = _theme.Text };
        button.Click += (_, e) =>
        {
            e.Handled = true;
            action();
        };
        return button;
    }

    private ToggleButton ModeButton(string glyph, string text) =>
        new() { Content = Label(glyph, text), Template = FlatTemplate(), Focusable = false, Foreground = _theme.Text };

    private static StackPanel Label(string glyph, string text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = text, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private ControlTemplate FlatTemplate()
    {
        var template = new ControlTemplate(typeof(ButtonBase));
        var border = new FrameworkElementFactory(typeof(Border), "Back");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(_theme.IsMaterial ? 16 : 6));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetValue(Border.PaddingProperty, new Thickness(10, 6, 10, 6));
        border.SetValue(MarginProperty, new Thickness(2, 0, 2, 0));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        template.VisualTree = border;
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, _theme.Hover, "Back"));
        template.Triggers.Add(hover);
        var on = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        on.Setters.Add(new Setter(Border.BackgroundProperty, _theme.Accent, "Back"));
        on.Setters.Add(new Setter(ForegroundProperty, _theme.OnAccent));
        template.Triggers.Add(on);
        return template;
    }
}

/// <summary>
/// The text read from a snip: already copied, shown so it can be checked, changed and copied again, and translated
/// (Hebrew &lt;-&gt; English, on the computer) into a second box under it.
/// </summary>
internal sealed class SnipTextWindow : Window
{
    private readonly ShellTheme _theme = Theme.Current;
    private readonly TextBox _box;
    private readonly TextBox _translation;
    private readonly TextBlock _translationNote;
    private readonly Border _translationArea;
    private readonly StackPanel _translationHead;
    private readonly ContentControl _packHolder = new();
    private readonly Button _translate;
    private readonly Button _swap;
    private readonly Button _copyTranslation;
    private string? _direction;
    private CancellationTokenSource? _running;

    public static void Show(string? text, bool translate = false)
    {
        if (text is { Length: > 0 } && !translate)
        {
            try { Clipboard.SetText(text); }
            catch (System.Runtime.InteropServices.COMException) { }
        }
        var window = new SnipTextWindow(text, translate);
        Popups.AllowAnyForeground();
        window.Show();
        window.Activate();
        if (translate && text is { Length: > 0 }) _ = window.Translate();
    }

    private SnipTextWindow(string? text, bool translate)
    {
        var theme = _theme;
        Title = Strings.SnipTextTitle;
        Width = 560;
        Height = translate ? 560 : 380;
        MinWidth = 340;
        MinHeight = 220;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        Background = theme.SolidMenu;
        Foreground = theme.Text;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FlowDirection = FlowDirection.RightToLeft;

        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = theme.SubtleText, Margin = new Thickness(0, 0, 0, 8) };
        _box = TextArea(text ?? "");
        if (text is null)
        {
            note.Text = Strings.SnipNoOcr;
            _box.Visibility = Visibility.Collapsed;
            Log.Write("Snip: Windows has no text recognition installed.");
        }
        else if (text.Length == 0)
        {
            note.Text = Strings.SnipNoText + " " + string.Format(CultureInfo.CurrentCulture, Strings.SnipLanguages, string.Join(", ", TextFromImage.Languages()));
            _box.Visibility = Visibility.Collapsed;
        }
        else note.Text = translate ? Strings.TrNote : Strings.SnipTextCopied;
        _box.TextChanged += (_, _) => FitDirection(_box);
        FitDirection(_box);

        // The translation: a second box under the text, shown once "translate" is pressed.
        _translation = TextArea("");
        _translation.IsReadOnly = true;
        _translationNote = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = theme.SubtleText, VerticalAlignment = VerticalAlignment.Center };
        _swap = SmallButton(Strings.TrSwap, () =>
        {
            _direction = _direction == OfflineTranslator.HebrewToEnglish ? OfflineTranslator.EnglishToHebrew : OfflineTranslator.HebrewToEnglish;
            _ = Translate(_direction);
        });
        _copyTranslation = SmallButton(Strings.TrCopy, () =>
        {
            try { Clipboard.SetText(_translation.Text); }
            catch (System.Runtime.InteropServices.COMException) { }
        });
        _translationHead = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        _translationHead.Children.Add(_translationNote);
        _translationHead.Children.Add(_swap);
        _translationHead.Children.Add(_copyTranslation);
        var translationLayout = new DockPanel();
        DockPanel.SetDock(_translationHead, Dock.Top);
        DockPanel.SetDock(_packHolder, Dock.Top);
        translationLayout.Children.Add(_translationHead);
        translationLayout.Children.Add(_packHolder);
        translationLayout.Children.Add(_translation);
        _translationArea = new Border { Child = translationLayout, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };

        var copy = new Button { Content = Strings.SnipCopy, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0), IsEnabled = text is { Length: > 0 } };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(_box.Text); }
            catch (System.Runtime.InteropServices.COMException) { }
        };
        _translate = new Button { Content = Strings.TrButton, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0), IsEnabled = text is { Length: > 0 } };
        _translate.Click += (_, _) => _ = Translate();
        var close = new Button { Content = Strings.SnipClose, MinWidth = 90, IsCancel = true };
        close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(copy);
        buttons.Children.Add(_translate);
        buttons.Children.Add(close);

        // Text and translation share the room evenly once both are shown.
        var boxes = new Grid();
        boxes.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        boxes.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_translationArea, 1);
        boxes.Children.Add(_box);
        boxes.Children.Add(_translationArea);
        _translationArea.IsVisibleChanged += (_, _) =>
            boxes.RowDefinitions[1].Height = _translationArea.IsVisible ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;

        var layout = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(note, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(note);
        layout.Children.Add(buttons);
        layout.Children.Add(boxes);
        Content = layout;
        Closed += (_, _) => _running?.Cancel();
    }

    private TextBox TextArea(string text) => new()
    {
        Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 14, Padding = new Thickness(6),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = _theme.SolidMenu, Foreground = _theme.Text, BorderBrush = _theme.MenuBorder,
    };

    private Button SmallButton(string text, Action click)
    {
        var button = new Button { Content = text, Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>English text reads left to right, Hebrew right to left.</summary>
    private static void FitDirection(TextBox box) =>
        box.FlowDirection = OfflineTranslator.DirectionFor(box.Text) == OfflineTranslator.EnglishToHebrew
            ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;

    private async Task Translate(string? direction = null)
    {
        var text = _box.Text;
        _translationArea.Visibility = Visibility.Visible;
        if (Height < 480) Height = 560;
        if (string.IsNullOrWhiteSpace(text))
        {
            _translationNote.Text = Strings.TrNothing;
            return;
        }
        if (!OfflineTranslator.IsInstalled)
        {
            // No pack yet: offer it right here; translate as soon as it is in.
            _translationNote.Text = "";
            _translation.Visibility = Visibility.Collapsed;
            if (_packHolder.Content is null)
            {
                var pack = new TranslationPackPanel { Margin = new Thickness(0, 0, 0, 6) };
                pack.Installed += () =>
                {
                    _packHolder.Content = null;
                    _translation.Visibility = Visibility.Visible;
                    _ = Translate(direction);
                };
                _packHolder.Content = pack;
            }
            return;
        }

        _running?.Cancel();
        var running = _running = new CancellationTokenSource();
        direction ??= OfflineTranslator.DirectionFor(text);
        _direction = direction;
        _translate.IsEnabled = false;
        _swap.Visibility = _copyTranslation.Visibility = Visibility.Collapsed;
        _translationNote.Text = Strings.TrTranslating;
        _translation.Text = "";
        _translation.FlowDirection = direction == OfflineTranslator.HebrewToEnglish ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var (translated, _) = await OfflineTranslator.TranslateAsync(text, direction, running.Token);
            if (running.IsCancellationRequested) return;
            _translation.Text = translated;
            _translationNote.Text = direction == OfflineTranslator.HebrewToEnglish ? Strings.TrToEnglish : Strings.TrToHebrew;
            _swap.Visibility = _copyTranslation.Visibility = Visibility.Visible;
            Log.Write($"Translation: {direction}, {text.Length} letters in {clock.ElapsedMilliseconds} ms.");
            try { Clipboard.SetText(translated); }
            catch (System.Runtime.InteropServices.COMException) { }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException or BadImageFormatException)
        {
            Log.Write($"Translation: the ONNX runtime could not load: {ex}");
            _translationNote.Text = Strings.TrNoNative;
        }
        catch (Exception ex)
        {
            // A broken pack, too little memory, a model error: say so instead of closing the window.
            Log.Write($"Translation failed: {ex}");
            _translationNote.Text = string.Format(CultureInfo.CurrentCulture, Strings.TrFailed, ex.Message);
        }
        finally
        {
            if (_running == running) _running = null;
            running.Dispose();
            _translate.IsEnabled = true;
        }
    }
}
