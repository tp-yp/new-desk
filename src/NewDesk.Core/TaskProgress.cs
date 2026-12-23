namespace NewDesk.Core;

/// <summary>How a program's work is going, as it tells the taskbar (copying, downloading...).</summary>
public enum TaskProgressKind
{
    None,
    /// <summary>Working, without saying how much is done.</summary>
    Busy,
    Normal,
    Paused,
    Error,
}

/// <summary>One program button's progress, from all of the program's windows.</summary>
public static class TaskProgress
{
    /// <summary>Windows sends the taskbar the part done as a number up to this.</summary>
    public const int Full = 65534;

    /// <param name="windows">Each window's state as Windows' flags (0 none, 1 busy, 2 normal, 4 error, 8 paused) and its number.</param>
    /// <returns>What needs attention first wins (error, paused, working); the part done (0 to 1) is the average of the windows in that state.</returns>
    public static (TaskProgressKind Kind, double Done) Of(IEnumerable<(int State, int Value)> windows)
    {
        var all = windows.Select(w => (Kind: KindOf(w.State, w.Value), Done: Math.Clamp(w.Value / (double)Full, 0, 1)))
            .Where(w => w.Kind != TaskProgressKind.None).ToList();
        if (all.Count == 0) return (TaskProgressKind.None, 0);
        var kind = all.Max(w => w.Kind);
        return (kind, kind == TaskProgressKind.Busy ? 0 : all.Where(w => w.Kind == kind).Average(w => w.Done));
    }

    private static TaskProgressKind KindOf(int state, int value) =>
        (state & 4) != 0 ? TaskProgressKind.Error
        : (state & 8) != 0 ? TaskProgressKind.Paused
        : (state & 2) != 0 ? TaskProgressKind.Normal
        : (state & 1) != 0 ? TaskProgressKind.Busy
        // A number without a state counts as working, as on Windows.
        : value > 0 ? TaskProgressKind.Normal
        : TaskProgressKind.None;
}
