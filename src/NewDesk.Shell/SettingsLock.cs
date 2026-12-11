using System.Globalization;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NewDesk.Shell;

/// <summary>
/// The optional password on NewDesk's settings. Only a salted hash is kept (in settings.json).
/// After the right password the settings stay open only while their window is open.
/// </summary>
internal static class SettingsLock
{
    private const int Iterations = 100_000;
    // Only long enough for NewDesk itself to close and reopen the window (after a change of look):
    // once the user closes the settings, they are locked again.
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(3);

    private static DateTime _unlockedUntil = DateTime.MinValue;
    private static bool _windowOpen;
    private static bool _asking;

    public static bool HasPassword => !string.IsNullOrEmpty(UiSettings.Current.SettingsPasswordHash);

    private static bool IsUnlocked => !HasPassword || _windowOpen || DateTime.UtcNow < _unlockedUntil;

    /// <summary>True when the settings may be shown or changed now; asks for the password if needed.</summary>
    public static bool Unlock()
    {
        if (IsUnlocked) return true;
        if (_asking) return false;
        _asking = true;
        try
        {
            var prompt = Strings.LockPrompt;
            while (PasswordDialog.Ask(Strings.LockTitle, prompt) is { } typed)
            {
                if (Matches(typed))
                {
                    // Long enough to open the window (or finish the bar's editing, which has no window).
                    _unlockedUntil = DateTime.UtcNow + Grace;
                    return true;
                }
                prompt = Strings.LockWrong;
            }
            return false;
        }
        finally { _asking = false; }
    }

    /// <summary>The settings window opened or closed: unlocked while it is open, and for a short while after.</summary>
    public static void WindowOpen(bool open)
    {
        _windowOpen = open;
        if (!open) _unlockedUntil = DateTime.UtcNow + Grace;
    }

    /// <summary>Asks for a new password twice and keeps it. False when cancelled or the two differ.</summary>
    public static bool AskNew(Window? owner)
    {
        var first = PasswordDialog.Ask(Strings.LockNewTitle, Strings.LockNewPrompt);
        if (string.IsNullOrEmpty(first)) return false;
        var second = PasswordDialog.Ask(Strings.LockNewTitle, Strings.LockRepeatPrompt);
        if (second is null) return false;
        if (first != second)
        {
            Show(owner, Strings.LockMismatch, MessageBoxImage.Warning);
            return false;
        }
        var salt = RandomNumberGenerator.GetBytes(16);
        UiSettings.Current.SettingsPasswordSalt = Convert.ToBase64String(salt);
        UiSettings.Current.SettingsPasswordHash = Convert.ToBase64String(Hash(first, salt));
        UiSettings.Save();
        Show(owner, Strings.LockSaved, MessageBoxImage.Information);
        return true;
    }

    public static void Remove()
    {
        UiSettings.Current.SettingsPasswordHash = null;
        UiSettings.Current.SettingsPasswordSalt = null;
        UiSettings.Save();
    }

    private static void Show(Window? owner, string text, MessageBoxImage image)
    {
        if (owner is not null) MessageBox.Show(owner, text, Strings.AppName, MessageBoxButton.OK, image);
        else MessageBox.Show(text, Strings.AppName, MessageBoxButton.OK, image);
    }

    private static bool Matches(string typed)
    {
        try
        {
            var salt = Convert.FromBase64String(UiSettings.Current.SettingsPasswordSalt ?? "");
            var want = Convert.FromBase64String(UiSettings.Current.SettingsPasswordHash ?? "");
            return CryptographicOperations.FixedTimeEquals(Hash(typed, salt), want);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static byte[] Hash(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
}

/// <summary>A small window that asks for a password (the letters are not shown).</summary>
internal sealed class PasswordDialog : Window
{
    private readonly PasswordBox _box;

    private PasswordDialog(string title, string prompt)
    {
        Title = title;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Theme.Current.SolidMenu;
        Foreground = Theme.Current.Text;
        FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        _box = new PasswordBox { Margin = new Thickness(0, 8, 0, 16), Padding = new Thickness(4), FlowDirection = FlowDirection.LeftToRight };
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
        };
    }

    /// <summary>The typed password, or null when cancelled.</summary>
    public static string? Ask(string title, string prompt)
    {
        var dialog = new PasswordDialog(title, prompt);
        return dialog.ShowDialog() == true ? dialog._box.Password : null;
    }
}
