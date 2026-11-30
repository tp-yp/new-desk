namespace NewDesk.Core;

public enum SwipeDirection { Up, Down, Left, Right }

/// <summary>A recognised touchpad gesture: a swipe or a tap with three or four fingers.</summary>
public readonly record struct TouchGesture(int Fingers, SwipeDirection? Swipe)
{
    public bool IsTap => Swipe is null;
}

/// <summary>
/// Turns touchpad frames (the fingers touching it, in the pad's own units) into three- and four-finger
/// swipes and taps, like Windows' touchpad gestures. One gesture per touch: after a swipe, nothing more
/// until the fingers are lifted. Two-finger scrolling and pointing are left alone.
/// </summary>
public sealed class GestureTracker
{
    private readonly double _swipeShare;
    private readonly TimeSpan _tapTime;
    private (double X, double Y)? _start;
    private int _fingers;
    private DateTimeOffset _since;
    private bool _done;
    private double _moved;

    /// <param name="swipeShare">How far the fingers must travel, as a share of the pad's size.</param>
    public GestureTracker(double swipeShare = 0.18, TimeSpan? tapTime = null)
    {
        _swipeShare = swipeShare;
        _tapTime = tapTime ?? TimeSpan.FromMilliseconds(300);
    }

    /// <summary>
    /// One frame: the fingers on the pad (positions scaled to 0..1 across and down the pad). Returns a
    /// gesture once it is recognised.
    /// </summary>
    public TouchGesture? Frame(IReadOnlyList<(double X, double Y)> fingers, DateTimeOffset now)
    {
        var count = fingers.Count;
        if (count < 3)
        {
            // Lifted: a short touch of three or four fingers that hardly moved is a tap.
            TouchGesture? tap = null;
            if (_start is not null && !_done && now - _since <= _tapTime && _moved < _swipeShare / 3)
                tap = new TouchGesture(_fingers, null);
            _start = null;
            _done = false;
            _fingers = 0;
            _moved = 0;
            return tap; // reported as the fingers lift
        }

        var x = fingers.Average(f => f.X);
        var y = fingers.Average(f => f.Y);
        if (_start is null || count > _fingers)
        {
            // A new touch, or another finger joined: start measuring from here.
            if (_start is null) _since = now;
            _start = (x, y);
            _fingers = Math.Max(_fingers, count);
            return null;
        }
        if (_done) return null;

        var dx = x - _start.Value.X;
        var dy = y - _start.Value.Y;
        _moved = Math.Max(_moved, Math.Sqrt(dx * dx + dy * dy));
        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) < _swipeShare) return null;
        _done = true;
        var direction = Math.Abs(dx) >= Math.Abs(dy)
            ? dx > 0 ? SwipeDirection.Right : SwipeDirection.Left
            : dy > 0 ? SwipeDirection.Down : SwipeDirection.Up;
        return new TouchGesture(_fingers, direction);
    }
}
