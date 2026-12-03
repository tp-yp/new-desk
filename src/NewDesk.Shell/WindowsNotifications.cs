using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>One notification read from Windows' notification store.</summary>
internal sealed record StoredToast(long Id, string AppId, ToastContent Content, DateTime Arrived);

/// <summary>
/// Reads the notifications Windows keeps for its notification centre, so NewDesk's clock panel can
/// show all of them. Strictly read only: Windows' database files are copied (with full sharing, so
/// Windows is never blocked) to NewDesk's own temporary folder, and only the copy is opened.
/// The database format is not documented by Microsoft; if a Windows update changes it, reading simply
/// fails (logged) and the panel falls back to the tray programs' notifications.
/// </summary>
internal static class WindowsNotifications
{
    private static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Notifications");

    private static readonly string Database = Path.Combine(Folder, "wpndatabase.db");

    private static readonly string CopyFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "cache", "notifications");

    private static readonly string DismissedFile =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "notifications-dismissed.json");

    private static HashSet<long>? _dismissed;

    /// <summary>Every toast id in Windows' store at the last read, including the ones dismissed in NewDesk.</summary>
    private static HashSet<long>? _allInStore;
    private static bool _loggedFailure;

    public static bool Exists => File.Exists(Database);

    /// <summary>Watches the store's folder and calls back (on a worker thread) when Windows writes to it.</summary>
    public static FileSystemWatcher? Watch(Action changed)
    {
        try
        {
            if (!Directory.Exists(Folder)) return null;
            var watcher = new FileSystemWatcher(Folder, "wpndatabase.db*") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size };
            watcher.Changed += (_, _) => changed();
            watcher.Created += (_, _) => changed();
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Write($"Notifications: cannot watch Windows' store: {ex.Message}");
            return null;
        }
    }

    /// <summary>The toasts in Windows' notification centre, newest first, minus the ones dismissed in NewDesk. Null if unreadable.</summary>
    public static List<StoredToast>? Read(int limit = 100)
    {
        if (!Exists) return null;
        try
        {
            Directory.CreateDirectory(CopyFolder);
            var copy = Path.Combine(CopyFolder, "wpndatabase.db");
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var source = Database + suffix;
                var target = copy + suffix;
                if (File.Exists(source)) CopyShared(source, target);
                else if (File.Exists(target)) File.Delete(target);
            }

            var result = new List<StoredToast>();
            var all = new HashSet<long>();
            HashSet<long> dismissed;
            lock (Gate) dismissed = [.. Dismissed];
            var builder = new SqliteConnectionStringBuilder { DataSource = copy, Mode = SqliteOpenMode.ReadWrite, Pooling = false };
            using (var connection = new SqliteConnection(builder.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                using (var ids = connection.CreateCommand())
                {
                    ids.CommandText = "SELECT Id FROM Notification WHERE Type = 'toast'";
                    using var idReader = ids.ExecuteReader();
                    while (idReader.Read()) all.Add(idReader.GetInt64(0));
                }
                command.CommandText = """
                    SELECT n.Id, n.Payload, n.ArrivalTime, h.PrimaryId
                    FROM Notification n JOIN NotificationHandler h ON h.RecordId = n.HandlerId
                    WHERE n.Type = 'toast'
                    ORDER BY n.ArrivalTime DESC
                    LIMIT $limit
                    """;
                // Dismissed ones are skipped below, so read enough rows to still fill the list.
                command.Parameters.AddWithValue("$limit", limit + dismissed.Count);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var id = reader.GetInt64(0);
                    if (dismissed.Contains(id)) continue;
                    var payload = reader.IsDBNull(1) ? null
                        : reader.GetValue(1) is byte[] bytes ? Encoding.UTF8.GetString(bytes) : reader.GetValue(1)?.ToString();
                    if (ToastPayload.Parse(payload) is not { } content) continue;
                    var arrived = reader.IsDBNull(2) ? DateTime.Now : ToastPayload.FromFileTime(reader.GetInt64(2));
                    var app = reader.IsDBNull(3) ? "" : reader.GetString(3);
                    result.Add(new StoredToast(id, app, content, arrived));
                    if (result.Count >= limit) break;
                }
            }
            lock (Gate) _allInStore = all;
            _loggedFailure = false;
            return result;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or InvalidCastException or InvalidOperationException)
        {
            if (!_loggedFailure) Log.Write($"Notifications: reading Windows' store failed ({ex.GetType().Name}: {ex.Message}); showing tray notifications only.");
            _loggedFailure = true;
            return null;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    /// <summary>Copies a file Windows has open, without locking it for Windows.</summary>
    private static void CopyShared(string source, string target)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
    }

    // ---- Dismissed in NewDesk (Windows' own store is never changed) ----

    private static HashSet<long> Dismissed => _dismissed ??= LoadDismissed();

    private static HashSet<long> LoadDismissed()
    {
        try
        {
            if (File.Exists(DismissedFile))
                return JsonSerializer.Deserialize<HashSet<long>>(File.ReadAllText(DismissedFile)) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"Notifications: could not read the dismissed list: {ex.Message}");
        }
        return [];
    }

    private static readonly object Gate = new();

    public static void Dismiss(IEnumerable<long> ids)
    {
        var list = ids.ToList();
        lock (Gate) DismissLocked(list);
    }

    /// <summary>True when the toast was dismissed in NewDesk (a read that was already running can still hold it).</summary>
    public static bool IsDismissed(long id)
    {
        lock (Gate) return Dismissed.Contains(id);
    }

    private static void DismissLocked(List<long> list)
    {
        var set = Dismissed;
        foreach (var id in list) set.Add(id);
        // Forget ids Windows no longer has at all, so the file stays small. This must be the store's full
        // list: the shown list leaves out the dismissed ones, and pruning by it brought them back.
        if (_allInStore is { } all) set.IntersectWith(all.Concat(list));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DismissedFile)!);
            File.WriteAllText(DismissedFile, JsonSerializer.Serialize(set));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Notifications: could not save the dismissed list: {ex.Message}");
        }
    }
}
