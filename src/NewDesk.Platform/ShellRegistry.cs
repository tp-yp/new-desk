using System.Text.Json;
using Microsoft.Win32;
using NewDesk.Core;

namespace NewDesk.Platform;

/// <summary>
/// The user's own sign-in shell: the "Shell" value under HKCU\...\Winlogon. Only this user's value is
/// ever written (no admin rights, other users and the machine-wide value are untouched). Before NewDesk
/// writes it, whatever was there is kept in a small file, and every way back puts exactly that back
/// (or removes the value, so Windows uses Explorer again).
/// </summary>
public static class ShellRegistry
{
    private const string KeyPath = @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon";
    private const string ValueName = "Shell";

    private static string BackupFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "shell-backup.json");

    private sealed record Backup(bool HadValue, string? Value);

    /// <summary>The user's own Shell value, or null when there is none (Windows then uses the machine's, normally Explorer).</summary>
    public static string? UserValue()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: false);
            return key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Log.Write($"Shell value could not be read: {ex.Message}");
            return null;
        }
    }

    /// <summary>True when NewDesk starts at the next sign-in.</summary>
    public static bool IsNewDeskSet => LogonShell.IsNewDesk(UserValue());

    /// <summary>
    /// Makes NewDesk's watchdog this user's sign-in shell (from the next sign-in). Returns null on
    /// success, otherwise why not.
    /// </summary>
    public static string? Install(string watchdogPath)
    {
        if (!File.Exists(watchdogPath)) return $"not found: {watchdogPath}";
        var shellPath = Path.Combine(Path.GetDirectoryName(watchdogPath)!, "NewDesk.Shell.exe");
        if (!File.Exists(shellPath)) return $"not found: {shellPath}";
        try
        {
            var current = UserValue();
            if (!LogonShell.IsNewDesk(current))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(BackupFile)!);
                File.WriteAllText(BackupFile, JsonSerializer.Serialize(new Backup(current is not null, current)));
            }
            Write(LogonShell.Command(watchdogPath));
            Log.Write($"Sign-in shell set to NewDesk ({watchdogPath}); before it: {current ?? "(none: Explorer)"}.");
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Write($"Setting the sign-in shell failed: {ex.Message}");
            return ex.Message;
        }
    }

    /// <summary>
    /// Gives the sign-in back to what it was before NewDesk (normally Explorer). Safe to call any number
    /// of times. Returns true when the value no longer starts NewDesk.
    /// </summary>
    public static bool Uninstall(string reason)
    {
        try
        {
            Backup? backup = null;
            try
            {
                if (File.Exists(BackupFile)) backup = JsonSerializer.Deserialize<Backup>(File.ReadAllText(BackupFile));
            }
            catch (Exception ex) when (ex is IOException or JsonException) { }

            if (backup is { HadValue: true, Value: { } previous } && !LogonShell.IsNewDesk(previous)) Write(previous);
            else if (LogonShell.IsNewDesk(UserValue())) Write(null);
            try { File.Delete(BackupFile); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Log.Write($"Sign-in shell given back ({reason}): now {UserValue() ?? "(none: Explorer)"}.");
            return !IsNewDeskSet;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Write($"Giving the sign-in shell back failed ({reason}): {ex.Message}");
            return false;
        }
    }

    /// <summary>Writes the user's value, or removes it when <paramref name="value"/> is null.</summary>
    internal static void Write(string? value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true);
        if (value is null) key.DeleteValue(ValueName, throwOnMissingValue: false);
        else key.SetValue(ValueName, value, RegistryValueKind.String);
    }
}
