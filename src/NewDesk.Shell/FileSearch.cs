using System.Data.OleDb;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>One file or folder found by Windows Search.</summary>
public sealed record FoundFile(string Path, string Name, bool IsFolder);

/// <summary>
/// Finds files and folders by name through Windows Search's index (the same index Windows' Start
/// search and File Explorer use). Read-only; if the Windows Search service is off, it finds nothing.
/// </summary>
internal static class FileSearch
{
    private const string Connection = "Provider=Search.CollatorDSO;Extended Properties='Application=Windows'";

    public static List<FoundFile> Find(string text, int limit, CancellationToken cancel)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new string(w.Where(c => c is not ('"' or '\'' or '*' or '%' or '[' or ']')).ToArray()))
            .Where(w => w.Length > 0)
            .ToList();
        if (words.Count == 0) return [];

        // Every word must start a word of the name: "תקציב 2026" finds "תקציב משפחה 2026.xlsx".
        var condition = string.Join(" AND ", words.Select(w => $"\"{w}*\""));
        var sql = $"SELECT TOP {limit} System.ItemPathDisplay, System.ItemNameDisplay, System.ItemType " +
                  $"FROM SystemIndex WHERE SCOPE='file:' AND CONTAINS(System.ItemNameDisplay, '{condition}') " +
                  "ORDER BY System.DateModified DESC";
        var found = new List<FoundFile>();
        try
        {
            using var connection = new OleDbConnection(Connection);
            connection.Open();
            using var command = new OleDbCommand(sql, connection);
            using var reader = command.ExecuteReader();
            while (reader is not null && reader.Read() && !cancel.IsCancellationRequested)
            {
                if (reader.GetValue(0) is not string path || reader.GetValue(1) is not string name) continue;
                var isFolder = reader.GetValue(2) is string type && type.Equals("Directory", StringComparison.OrdinalIgnoreCase);
                found.Add(new FoundFile(path, name, isFolder));
            }
        }
        catch (Exception ex) when (ex is OleDbException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Log.Write($"Start: file search failed ({ex.GetType().Name}: {ex.Message}).");
        }
        return found;
    }
}
