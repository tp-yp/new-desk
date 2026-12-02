using System.Text.Json;

namespace NewDesk.Core;

/// <summary>
/// NewDesk's own virtual desktops, for when NewDesk is the only shell (Windows' virtual desktops live in
/// Explorer). The windows of the desktop in view are simply the windows that are visible; the windows of
/// the other desktops are hidden, and this set remembers which desktop each hidden window belongs to.
/// Only the bookkeeping is here: which windows to hide and which to show when switching.
/// </summary>
public sealed class VirtualDesktopSet
{
    private readonly List<string?> _names = [null];
    private readonly Dictionary<nint, int> _hidden = []; // hidden window -> its desktop
    private readonly List<nint> _hiddenOrder = [];        // front to back, for showing them again in order
    private readonly HashSet<nint> _everywhere = [];

    public int Count => _names.Count;
    public int Current { get; private set; }

    /// <summary>The desktop's own name, or null for "Desktop N".</summary>
    public string? NameOf(int index) => index >= 0 && index < _names.Count ? _names[index] : null;

    public void Rename(int index, string? name)
    {
        if (index < 0 || index >= _names.Count) return;
        _names[index] = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
    }

    /// <summary>Every window that is hidden now (to show them all again when NewDesk exits).</summary>
    public IReadOnlyCollection<nint> Hidden => _hidden.Keys;

    /// <summary>The windows of a desktop that is not in view.</summary>
    public IReadOnlyList<nint> WindowsOf(int desktop) => _hiddenOrder.Where(h => _hidden.TryGetValue(h, out var d) && d == desktop).ToList();

    /// <summary>Windows shown on every desktop (never hidden by a switch).</summary>
    public bool IsEverywhere(nint window) => _everywhere.Contains(window);

    public void SetEverywhere(nint window, bool on)
    {
        if (on) _everywhere.Add(window);
        else _everywhere.Remove(window);
    }

    /// <summary>Adds a desktop at the end; returns its index.</summary>
    public int Add()
    {
        _names.Add(null);
        return _names.Count - 1;
    }

    /// <summary>
    /// Switches to <paramref name="target"/>. <paramref name="visible"/> are the windows of the desktop in view
    /// now, front to back (they get hidden). Returns what to hide and what to show (front to back).
    /// </summary>
    public (List<nint> Hide, List<nint> Show) SwitchTo(int target, IReadOnlyList<nint> visible)
    {
        if (target < 0 || target >= _names.Count || target == Current) return ([], []);
        // A window that showed itself again (or that the watchdog showed) is on the desktop in view now.
        var hide = new List<nint>();
        foreach (var window in visible)
        {
            if (_everywhere.Contains(window)) continue;
            Forget(window);
            hide.Add(window);
        }
        var show = WindowsOf(target).ToList();
        foreach (var window in show) Forget(window);
        foreach (var window in hide) Remember(window, Current);
        Current = target;
        return (hide, show);
    }

    /// <summary>
    /// Sends a window of the desktop in view to another desktop (it gets hidden). False when the target is
    /// the desktop in view or does not exist.
    /// </summary>
    public bool Move(nint window, int target)
    {
        if (target < 0 || target >= _names.Count || target == Current) return false;
        _everywhere.Remove(window);
        Forget(window);
        Remember(window, target);
        return true;
    }

    /// <summary>
    /// Closes a desktop; its windows go to the desktop before it (or after, for the first one), as in Windows.
    /// Returns the windows to show (when they land on the desktop in view) and which desktop is in view after.
    /// </summary>
    public List<nint> Remove(int index)
    {
        if (_names.Count <= 1 || index < 0 || index >= _names.Count) return [];
        var into = index == 0 ? 1 : index - 1;
        var moving = WindowsOf(index);
        var show = new List<nint>();
        var landsInView = index != Current && into == Current;
        if (index == Current)
        {
            // The desktop in view closes: its windows stay visible, and the neighbour comes into view with them.
            show = WindowsOf(into).ToList();
            foreach (var window in show) Forget(window);
            Current = into;
        }
        else
        {
            foreach (var window in moving)
            {
                Forget(window);
                if (landsInView) show.Add(window);
                else Remember(window, into);
            }
        }
        _names.RemoveAt(index);
        // Desktops after the removed one move down by one.
        foreach (var key in _hidden.Keys.ToList())
            if (_hidden[key] > index) _hidden[key]--;
        if (Current > index) Current--;
        return show;
    }

    /// <summary>A window that closed: forgets it.</summary>
    public void Closed(nint window)
    {
        Forget(window);
        _everywhere.Remove(window);
    }

    private void Remember(nint window, int desktop)
    {
        _hidden[window] = desktop;
        _hiddenOrder.Add(window);
    }

    private void Forget(nint window)
    {
        if (_hidden.Remove(window)) _hiddenOrder.Remove(window);
    }

    // ---- The desktops' names, kept between runs (the windows are not: they are all shown when NewDesk exits) ----

    public List<string?> Names => [.. _names];

    public static VirtualDesktopSet FromNames(IReadOnlyList<string?>? names)
    {
        var set = new VirtualDesktopSet();
        if (names is { Count: > 0 })
        {
            set._names.Clear();
            set._names.AddRange(names.Take(20).Select(n => string.IsNullOrWhiteSpace(n) ? null : n));
        }
        return set;
    }

    public static List<string?>? LoadNames(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<List<string?>>(File.ReadAllText(file)) : null; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    public void SaveNames(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_names));
        File.Move(temp, file, overwrite: true);
    }
}
