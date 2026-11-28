using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NewDesk.Shell;

/// <summary>A small "type a name" window (renaming a file or a desktop page).</summary>
internal sealed class InputDialog : Window
{
    private readonly TextBox _box;

    private InputDialog(string title, string prompt, string text, bool selectStemOnly)
    {
        var light = Theme.IsLight();
        Title = title;
        Width = 400;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        // Always on top: it may be opened from the desktop, which stays behind every other window.
        Topmost = true;
        Background = Theme.MenuBackground(light);
        Foreground = Theme.Text(light);
        FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        _box = new TextBox { Text = text, Margin = new Thickness(0, 8, 0, 16), Padding = new Thickness(4) };
        var ok = new Button { Content = Strings.DialogOk, IsDefault = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = Strings.DialogCancel, IsCancel = true, MinWidth = 90 };
        ok.Click += (_, _) => DialogResult = true;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(_box);
        panel.Children.Add(buttons);
        Content = panel;

        Loaded += (_, _) =>
        {
            Activate();
            _box.Focus();
            Keyboard.Focus(_box);
            // Like Explorer: renaming "report.docx" selects "report" only.
            var dot = selectStemOnly ? text.LastIndexOf('.') : -1;
            if (dot > 0) _box.Select(0, dot);
            else _box.SelectAll();
        };
    }

    /// <summary>Asks for a name. Returns null when the user cancels or leaves it empty.</summary>
    public static string? Ask(string title, string prompt, string text, bool selectStemOnly = false)
    {
        var dialog = new InputDialog(title, prompt, text, selectStemOnly);
        return dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog._box.Text) ? dialog._box.Text.Trim() : null;
    }
}
