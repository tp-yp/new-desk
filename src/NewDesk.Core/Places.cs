namespace NewDesk.Core;

/// <summary>A town with its place on the map, for the weather and the times of the day.</summary>
public sealed record Place(string Name, double Latitude, double Longitude, double Elevation = 0);

/// <summary>Towns offered in settings (the user can also type any other place, which is looked up online).</summary>
public static class Places
{
    public static readonly Place[] Israel =
    [
        new("ירושלים", 31.7683, 35.2137, 754),
        new("תל אביב", 32.0853, 34.7818, 20),
        new("בני ברק", 32.0807, 34.8338, 40),
        new("מודיעין עילית", 31.9325, 35.0442, 300),
        new("ביתר עילית", 31.6969, 35.1150, 750),
        new("לוד", 31.9510, 34.8881, 60),
        new("בית שמש", 31.7470, 34.9881, 300),
        new("פתח תקוה", 32.0840, 34.8878, 40),
        new("צפת", 32.9646, 35.4960, 850),
        new("רכסים", 32.7490, 35.0990, 230),
        new("חיפה", 32.7940, 34.9896, 50),
        new("עפולה", 32.6092, 35.2892, 60),
        new("טבריה", 32.7922, 35.5312, -150),
        new("קרית יערים", 31.8036, 35.1036, 700),
    ];

    /// <summary>The listed town with this name (spaces and the two spellings of פתח תקוה/תקווה allowed), or null.</summary>
    public static Place? Find(string? name)
    {
        var wanted = Normalize(name);
        return wanted.Length == 0 ? null : Israel.FirstOrDefault(p => Normalize(p.Name) == wanted);
    }

    private static string Normalize(string? name) =>
        string.Join(' ', (name ?? "").Replace('-', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)).Replace("תקווה", "תקוה").Replace("קריית", "קרית");
}
