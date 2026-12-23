using System.Globalization;
using System.Windows.Threading;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// "Do not disturb": notifications do not pop up for a while. They are still kept in the list. The user's own
/// reminders and timers still show, as those were asked for.
/// </summary>
internal static class DoNotDisturb
{
    private static DispatcherTimer? _timer;

    /// <summary>Turned on or off, by the user or because its time was over.</summary>
    public static event Action? Changed;

    /// <summary>The user turned it on, and its time is not over.</summary>
    public static bool IsOn => UiSettings.Current.DndUntil is { } until && DateTime.Now < until;

    /// <summary>No pop-up now: turned on, or a film or game fills the screen.</summary>
    public static bool HoldsPopups => IsOn || (UiSettings.Current.DndFullScreen && WindowOnTop.IsFullScreenInFront());

    /// <summary>"On until 14:30", for the button.</summary>
    public static string StateText => !IsOn ? Strings.QsOff
        : UiSettings.Current.DndUntil == DateTime.MaxValue ? Strings.QsOn
        : string.Format(CultureInfo.CurrentCulture, Strings.DndUntilTime, UiSettings.Current.DndUntil!.Value.ToString("t", CultureInfo.CurrentCulture));

    /// <summary>The choices when turning it on: the text, and until when.</summary>
    public static (string Text, DateTime Until)[] Choices()
    {
        var now = DateTime.Now;
        return
        [
            (Strings.DndHour, now.AddHours(1)),
            (string.Format(CultureInfo.CurrentCulture, Strings.DndMorning, QuietUntil.Morning(now).ToString("t", CultureInfo.CurrentCulture)), QuietUntil.Morning(now)),
            (Strings.DndNoEnd, DateTime.MaxValue),
        ];
    }

    /// <summary>At startup: one that was on carries on until its time.</summary>
    public static void Start()
    {
        if (UiSettings.Current.DndUntil is null) return;
        if (IsOn)
        {
            App.ApplyPopupChoice();
            Watch();
        }
        else Set(null);
    }

    public static void Set(DateTime? until)
    {
        UiSettings.Current.DndUntil = until;
        UiSettings.Save();
        Log.Write(until is null ? "Do not disturb: off." : $"Do not disturb: on until {until:g}.");
        App.ApplyPopupChoice();
        if (until is null) _timer?.Stop();
        else Watch();
        Changed?.Invoke();
    }

    private static void Watch()
    {
        if (_timer is null)
        {
            // Checked against the clock, so sleep and a changed clock are fine.
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _timer.Tick += (_, _) => { if (!IsOn) Set(null); };
        }
        _timer.Start();
    }
}
