using System.Data.OleDb;
using System.Diagnostics;
using System.IO;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>One file or folder found by search.</summary>
public sealed record FoundFile(string Path, string Name, bool IsFolder);

/// <summary>
/// Finds files and folders by name. First through Windows Search's index (the same index Windows'
/// Start search and File Explorer use); if the index can't be asked or finds nothing, by looking
/// through the user's own folders (Desktop, Documents, Downloads, Pictures, Music, Videos) for a
/// short, limited time. Read-only.
/// </summary>
internal static class FileSearch
{
    private const string Connection = "Provider=Search.CollatorDSO;Extended Properties='Application=Windows'";
    private static readonly TimeSpan ScanBudget = TimeSpan.FromMilliseconds(1500);

    public static List<FoundFile> Find(string text, int limit, CancellationToken cancel)
    {
        FileIndexService.Wake();
        var words = Words(text);
        if (words.Count == 0) return [];

        // Every word must start a word of the name: "תקציב 2026" finds "תקציב משפחה 2026.xlsx".
        var prefix = string.Join(" AND ", words.Select(w => $"\"{w}*\""));
        var found = QueryIndex($"CONTAINS(System.ItemNameDisplay, '{prefix}')", limit, cancel);
        // Words in the middle of a name ("2026" in "budget2026.xlsx") are not word starts.
        if (found is { Count: 0 })
            found = QueryIndex(string.Join(" AND ", words.Select(w => $"System.ItemNameDisplay LIKE '%{w}%'")), limit, cancel);
        if (found is { Count: > 0 }) return found;
        if (cancel.IsCancellationRequested) return [];
        // NewDesk's own name index covers every drive at once.
        if (FileIndexService.Index is { } index)
        {
            try
            {
                var hits = index.Search(string.Join(' ', words), limit, cancel: cancel, filter: FileIndexService.Filter(index)).Hits;
                if (hits.Count > 0)
                    return hits.Select(h => new FoundFile(index.PathOf(h.Entry), h.Name, h.IsFolder)).ToList();
            }
            catch (OperationCanceledException) { return []; }
        }
        return ScanUserFolders(words, limit, cancel);
    }

    /// <summary>The search words, without characters that would break the query.</summary>
    private static List<string> Words(string text) =>
        text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new string(w.Where(c => c is not ('"' or '\'' or '*' or '%' or '[' or ']' or '?' or '_')).ToArray()))
            .Where(w => w.Length > 0)
            .ToList();

    /// <summary>Asks the index; null if it could not be asked (service off, provider missing).</summary>
    private static List<FoundFile>? QueryIndex(string condition, int limit, CancellationToken cancel)
    {
        // System.ItemUrl, not System.ItemPathDisplay: the display path is translated ("C:\משתמשים\...\הורדות")
        // and is not a path that can be opened.
        var sql = $"SELECT TOP {limit} System.ItemUrl, System.ItemNameDisplay, System.ItemType " +
                  $"FROM SystemIndex WHERE SCOPE='file:' AND {condition} ORDER BY System.DateModified DESC";
        var found = new List<FoundFile>();
        try
        {
            using var connection = new OleDbConnection(Connection);
            connection.Open();
            using var command = new OleDbCommand(sql, connection);
            using var reader = command.ExecuteReader();
            while (reader is not null && reader.Read() && !cancel.IsCancellationRequested)
            {
                if (reader.GetValue(0) is not string url || PathFromUrl(url) is not { } path) continue;
                var name = reader.GetValue(1) as string ?? Path.GetFileName(path);
                var isFolder = reader.GetValue(2) is string type && type.Equals("Directory", StringComparison.OrdinalIgnoreCase)
                               || Directory.Exists(path);
                found.Add(new FoundFile(path, name, isFolder));
            }
            return found;
        }
        catch (Exception ex)
        {
            Log.Write($"Start: Windows Search index could not be asked ({ex.GetType().Name}: {ex.Message}); searching the user's folders instead.");
            return null;
        }
    }

    private static List<FoundFile> ScanUserFolders(List<string> words, int limit, CancellationToken cancel)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(profile, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        }.Where(r => !string.IsNullOrEmpty(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase);

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        };
        var found = new List<FoundFile>();
        var clock = Stopwatch.StartNew();
        foreach (var root in roots)
        {
            try
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(root, "*" + words[0] + "*", options))
                {
                    if (cancel.IsCancellationRequested || clock.Elapsed > ScanBudget) return found;
                    var name = Path.GetFileName(path);
                    if (!words.All(w => name.Contains(w, StringComparison.CurrentCultureIgnoreCase))) continue;
                    found.Add(new FoundFile(path, name, Directory.Exists(path)));
                    if (found.Count >= limit) return found;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Write($"Start: could not search {root}: {ex.Message}");
            }
        }
        return found;
    }

    /// <summary>"file:C:/Users/x/Downloads/a b.txt" to "C:\Users\x\Downloads\a b.txt"; null for non-file items.</summary>
    internal static string? PathFromUrl(string url)
    {
        const string prefix = "file:";
        if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var rest = url[prefix.Length..].TrimStart('/');
        // UNC paths come as file://server/share/...
        var path = url.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && !(rest.Length > 1 && rest[1] == ':')
            ? @"\\" + rest
            : rest;
        path = path.Replace('/', '\\');
        // Some Windows builds escape characters in the URL ("a%20b.txt"); use that form only if it is the one that exists.
        if (!File.Exists(path) && !Directory.Exists(path) && path.Contains('%'))
        {
            var unescaped = Uri.UnescapeDataString(path);
            if (File.Exists(unescaped) || Directory.Exists(unescaped)) return unescaped;
        }
        return path;
    }

    /// <summary>Opens File Explorer's own search for the text, for everything this menu doesn't list.</summary>
    public static string ExplorerSearchUri(string text) =>
        "search-ms:query=" + Uri.EscapeDataString(text.Trim()) + "&crumb=location:" + Uri.EscapeDataString(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
}
