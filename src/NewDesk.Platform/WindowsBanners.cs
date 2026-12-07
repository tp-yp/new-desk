using System.Text.Json;
using Microsoft.Win32;

namespace NewDesk.Platform;

/// <summary>
/// Windows' own notification pop-ups ("banners"), turned off app by app while NewDesk shows its own.
/// It is the same switch as Settings > Notifications > an app > "Show notification banners": the
/// notifications still go to Windows' notification list (which NewDesk reads), only the pop-up is not shown.
/// What each app had before is kept in a file and put back when NewDesk gives Windows its pop-ups back.
/// </summary>
public static class WindowsBanners
{
    private const string SettingsKey = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    private const string Value = "ShowBanner";

    private static readonly string BackupFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "windows-banners.json");

    private static readonly object Gate = new();

    /// <summary>Turns Windows' pop-ups off for every app that has notification settings. Returns how many were changed.</summary>
    public static int Hide()
    {
        lock (Gate)
        {
            var backup = ReadBackup();
            var changed = 0;
            using var settings = Registry.CurrentUser.OpenSubKey(SettingsKey, writable: false);
            if (settings is null) return 0;
            foreach (var app in settings.GetSubKeyNames())
            {
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey($@"{SettingsKey}\{app}", writable: true);
                    if (key is null) continue;
                    var now = key.GetValue(Value) as int?;
                    if (now == 0) continue;
                    // Only the first time: what the user had, not what NewDesk set.
                    if (!backup.ContainsKey(app)) backup[app] = now;
                    key.SetValue(Value, 0, RegistryValueKind.DWord);
                    changed++;
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
            }
            if (changed > 0) WriteBackup(backup);
            return changed;
        }
    }

    /// <summary>Puts back what every app had before (Windows shows its pop-ups again).</summary>
    public static int Restore()
    {
        lock (Gate)
        {
            var backup = ReadBackup();
            if (backup.Count == 0) return 0;
            var restored = 0;
            foreach (var (app, before) in backup)
            {
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey($@"{SettingsKey}\{app}", writable: true);
                    if (key is null) continue;
                    if (before is { } value) key.SetValue(Value, value, RegistryValueKind.DWord);
                    else key.DeleteValue(Value, throwOnMissingValue: false);
                    restored++;
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
            }
            try { File.Delete(BackupFile); }
            catch (IOException) { }
            return restored;
        }
    }

    private static Dictionary<string, int?> ReadBackup()
    {
        try
        {
            if (File.Exists(BackupFile))
                return JsonSerializer.Deserialize<Dictionary<string, int?>>(File.ReadAllText(BackupFile)) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return [];
    }

    private static void WriteBackup(Dictionary<string, int?> backup)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(BackupFile)!);
            File.WriteAllText(BackupFile, JsonSerializer.Serialize(backup));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
