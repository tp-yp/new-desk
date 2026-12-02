using System.IO;
using System.IO.Compression;
using System.Windows;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// A backup of NewDesk's settings in one zip file: the looks and choices, the taskbar's and Start's pins,
/// Start's folders, the desktop pages, widgets and folders, reminders, notes and the pictures chosen for
/// programs. Bringing one back replaces those files and starts NewDesk again with them.
/// </summary>
internal static class Backup
{
    private static string DataFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk");

    /// <summary>What a backup leaves out: this PC's state of the moment, not the user's choices.</summary>
    private static readonly HashSet<string> NotKept = new(StringComparer.OrdinalIgnoreCase)
    {
        "workarea.json", "shell-backup.json", "notifications-dismissed.json", "logon-failures.txt", "NewDesk-crash-report.txt",
    };

    private static bool Kept(string relative)
    {
        relative = relative.Replace('\\', '/');
        if (relative.StartsWith("icons/", StringComparison.OrdinalIgnoreCase)) return !relative.Contains("..", StringComparison.Ordinal);
        if (relative.Contains('/')) return false; // logs, cache: not settings
        if (NotKept.Contains(relative)) return false;
        return relative.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || relative.Equals("notes.txt", StringComparison.OrdinalIgnoreCase);
    }

    public static void Save(Window owner)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = Strings.BackupSave,
            FileName = $"NewDesk-{DateTime.Now:yyyy-MM-dd}.zip",
            Filter = Strings.BackupFilter + "|*.zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(owner) != true) return;
        try
        {
            UiSettings.Save(); // what is on screen now
            var temp = dialog.FileName + ".tmp";
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                foreach (var file in Directory.EnumerateFiles(DataFolder, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(DataFolder, file);
                    if (Kept(relative)) zip.CreateEntryFromFile(file, relative.Replace('\\', '/'));
                }
            }
            File.Move(temp, dialog.FileName, overwrite: true);
            Log.Write($"Backup saved to {dialog.FileName}.");
            MessageBox.Show(owner, Strings.BackupSaved, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Write($"Backup failed: {ex.Message}");
            MessageBox.Show(owner, Strings.BackupFailed + ex.Message, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public static void Restore(Window owner)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Strings.BackupRestore,
            Filter = Strings.BackupFilter + "|*.zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(owner) != true) return;
        try
        {
            using var zip = ZipFile.OpenRead(dialog.FileName);
            var entries = zip.Entries.Where(e => e.Length > 0 && Kept(e.FullName)).ToList();
            if (!entries.Any(e => e.FullName.Equals("settings.json", StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(owner, Strings.BackupNotOurs, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (MessageBox.Show(owner, Strings.BackupRestoreConfirm, Strings.AppName, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            foreach (var entry in entries)
            {
                var target = Path.GetFullPath(Path.Combine(DataFolder, entry.FullName));
                if (!target.StartsWith(Path.GetFullPath(DataFolder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
            }
            Log.Write($"Backup {dialog.FileName} brought back ({entries.Count} file(s)); starting again.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Write($"Restoring the backup failed: {ex.Message}");
            MessageBox.Show(owner, Strings.BackupFailed + ex.Message, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ((App)Application.Current).StartAgain();
    }
}
