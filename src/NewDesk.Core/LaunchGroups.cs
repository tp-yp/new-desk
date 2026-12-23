using System.Text.Json;

namespace NewDesk.Core;

/// <summary>Several programs, folders, files and websites that open together with one click.</summary>
public sealed class LaunchGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";

    /// <summary>What it opens, in order; the same records as the taskbar's pins (a website's address is its LaunchPath).</summary>
    public List<PinnedApp> Items { get; set; } = [];
}

/// <summary>The user's launch groups, and how one is kept among the taskbar's pins.</summary>
public static class LaunchGroupList
{
    /// <summary>A pin that opens a group: this, then the group's ID.</summary>
    public const string PinPrefix = "newdesk-group:";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static PinnedApp PinFor(LaunchGroup group) => new(PinPrefix + group.Id, null, null, group.Name);

    /// <summary>The group's ID when the pin is a group's, else null.</summary>
    public static string? IdOf(string launchPath) =>
        launchPath.StartsWith(PinPrefix, StringComparison.OrdinalIgnoreCase) ? launchPath[PinPrefix.Length..] : null;

    /// <summary>The pins with every group's name as it is now, and without groups that were deleted.</summary>
    public static List<PinnedApp> Refresh(IEnumerable<PinnedApp> pins, IReadOnlyList<LaunchGroup> groups)
    {
        var result = new List<PinnedApp>();
        foreach (var pin in pins)
        {
            if (IdOf(pin.LaunchPath) is not { } id) result.Add(pin);
            else if (groups.FirstOrDefault(g => g.Id == id) is { } group) result.Add(pin with { Name = group.Name });
        }
        return result;
    }

    /// <summary>
    /// A website's address made whole ("example.org" gets https://), or null when the text is not one.
    /// Only http and https, so a typed line can never start anything else.
    /// </summary>
    public static string? WebAddress(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Any(char.IsWhiteSpace)) return null;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
               && uri.Host is { Length: > 0 } host && (host.Contains('.') || host == "localhost")
            ? uri.AbsoluteUri : null;
    }

    public static bool IsWeb(PinnedApp item) =>
        item.LaunchPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || item.LaunchPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Missing or damaged gives an empty list; a damaged file is kept aside.</summary>
    public static List<LaunchGroup> Load(string file)
    {
        if (!File.Exists(file)) return [];
        try
        {
            var groups = JsonSerializer.Deserialize<List<LaunchGroup>>(File.ReadAllText(file), Json) ?? [];
            foreach (var group in groups) group.Items ??= [];
            return groups;
        }
        catch (JsonException)
        {
            File.Copy(file, file + ".bad", overwrite: true);
            return [];
        }
    }

    public static void Save(string file, IReadOnlyList<LaunchGroup> groups)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(groups, Json));
        File.Move(temp, file, overwrite: true);
    }
}
