using System.Globalization;

namespace NewDesk.Core;

/// <summary>When dark mode turns on and off by itself.</summary>
public enum AutoDarkMode
{
    /// <summary>Never: only by hand.</summary>
    Off,
    /// <summary>From sunset to sunrise, in the user's town.</summary>
    Sunset,
    /// <summary>Between two hours the user chose.</summary>
    Hours,
}

/// <summary>Whether it should be dark at a given moment.</summary>
public static class DarkSchedule
{
    /// <summary>From sunset until sunrise. Both times are the same day's as <paramref name="now"/>.</summary>
    public static bool IsNight(DateTime now, DateTime sunrise, DateTime sunset) => now >= sunset || now < sunrise;

    /// <summary>Between two times of the day; the end may be on the next day (19:00 to 07:00). Equal times: never.</summary>
    public static bool IsBetween(TimeOnly now, TimeOnly from, TimeOnly to) =>
        from < to ? now >= from && now < to
        : from > to && (now >= from || now < to);

    /// <summary>A time as people type it: "19:30", "7:05", "19.30", "1930", "7". Null when it is not a time.</summary>
    public static TimeOnly? ParseTime(string? text)
    {
        text = text?.Trim().Replace('.', ':');
        if (string.IsNullOrEmpty(text)) return null;
        string hours, minutes;
        if (text.Split(':') is { Length: 2 } parts) (hours, minutes) = (parts[0], parts[1]);
        else if (text.Contains(':')) return null;
        else (hours, minutes) = text.Length <= 2 ? (text, "0") : (text[..^2], text[^2..]);
        return int.TryParse(hours, NumberStyles.None, CultureInfo.InvariantCulture, out var h) && h < 24
               && int.TryParse(minutes, NumberStyles.None, CultureInfo.InvariantCulture, out var m) && m < 60
            ? new TimeOnly(h, m) : null;
    }
}

/// <summary>"Until tomorrow" for do not disturb: seven in the morning.</summary>
public static class QuietUntil
{
    public static DateTime Morning(DateTime now) =>
        // After midnight but still the same night: this morning, not a day later.
        (now.Hour < 4 ? now.Date : now.Date.AddDays(1)).AddHours(7);
}
