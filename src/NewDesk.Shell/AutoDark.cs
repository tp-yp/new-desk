using System.Windows.Threading;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Dark mode by itself: from sunset to sunrise in the user's town, or between two hours. It switches only when
/// the time comes, so a switch by hand in between stays until the next one.
/// </summary>
internal static class AutoDark
{
    private static DispatcherTimer? _timer;
    private static (DateTime Day, Place Place, DateTime Sunrise, DateTime Sunset)? _sun;

    public static void Start()
    {
        if (_timer is not null) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _timer.Tick += (_, _) => Check();
        _timer.Start();
        Check();
    }

    /// <summary>The user chose another way or other hours: what should be now is applied at once.</summary>
    public static void ChoiceChanged()
    {
        UiSettings.Current.AutoDarkApplied = null;
        UiSettings.Save();
        Check();
    }

    /// <summary>Today's sunrise and sunset in the user's town; null when they are not known.</summary>
    public static (DateTime Sunrise, DateTime Sunset)? Sun()
    {
        var place = OnlineFeeds.Location;
        if (_sun is not { } sun || sun.Day != DateTime.Today || sun.Place != place)
        {
            if (Zmanim.SunOf(place, DateTime.Today) is not { } times) return null;
            _sun = sun = (DateTime.Today, place, times.Sunrise, times.Sunset);
        }
        return (sun.Sunrise, sun.Sunset);
    }

    private static bool? ShouldBeDark()
    {
        var s = UiSettings.Current;
        var now = DateTime.Now;
        return s.AutoDark switch
        {
            AutoDarkMode.Sunset => Sun() is { } sun ? DarkSchedule.IsNight(now, sun.Sunrise, sun.Sunset) : null,
            AutoDarkMode.Hours => DarkSchedule.IsBetween(TimeOnly.FromDateTime(now),
                DarkSchedule.ParseTime(s.AutoDarkFrom) ?? new TimeOnly(19, 0), DarkSchedule.ParseTime(s.AutoDarkTo) ?? new TimeOnly(7, 0)),
            _ => null,
        };
    }

    private static async void Check()
    {
        try
        {
            if (ShouldBeDark() is not { } dark || UiSettings.Current.AutoDarkApplied == dark) return;
            UiSettings.Current.AutoDarkApplied = dark;
            UiSettings.Current.ColorMode = ColorMode.System;
            UiSettings.Save();
            Log.Write($"Automatic dark mode: {(dark ? "dark" : "light")}.");
            if (Theme.WindowsIsLight() == dark) await Task.Run(() => WindowsColors.SetLight(!dark));
            if (Theme.Current.IsLight == dark) Theme.Reload();
        }
        catch (Exception ex) { Log.Write($"Automatic dark mode failed: {ex.Message}"); }
    }
}
