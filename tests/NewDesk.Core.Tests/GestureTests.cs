using NewDesk.Core;
using Xunit;

namespace NewDesk.Core.Tests;

public class GestureTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 20, 0, 0, TimeSpan.Zero);

    private static (double, double)[] Fingers(int n, double x, double y) =>
        Enumerable.Range(0, n).Select(i => (x + i * 0.05, y)).ToArray();

    [Theory]
    [InlineData(0.0, -0.3, SwipeDirection.Up)]
    [InlineData(0.0, 0.3, SwipeDirection.Down)]
    [InlineData(-0.3, 0.0, SwipeDirection.Left)]
    [InlineData(0.3, 0.0, SwipeDirection.Right)]
    public void Three_fingers_moving_far_make_one_swipe(double dx, double dy, SwipeDirection expected)
    {
        var t = new GestureTracker();
        Assert.Null(t.Frame(Fingers(3, 0.4, 0.5), T0));
        Assert.Null(t.Frame(Fingers(3, 0.4 + dx / 3, 0.5 + dy / 3), T0.AddMilliseconds(50)));
        var g = t.Frame(Fingers(3, 0.4 + dx, 0.5 + dy), T0.AddMilliseconds(100));
        Assert.Equal(new TouchGesture(3, expected), g);
        // Nothing more until the fingers are lifted.
        Assert.Null(t.Frame(Fingers(3, 0.4 + 2 * dx, 0.5 + 2 * dy), T0.AddMilliseconds(150)));
        Assert.Null(t.Frame([], T0.AddMilliseconds(200)));
    }

    [Fact]
    public void Two_fingers_are_left_alone()
    {
        var t = new GestureTracker();
        Assert.Null(t.Frame(Fingers(2, 0.4, 0.5), T0));
        Assert.Null(t.Frame(Fingers(2, 0.9, 0.5), T0.AddMilliseconds(100)));
        Assert.Null(t.Frame([], T0.AddMilliseconds(150)));
    }

    [Fact]
    public void A_short_still_touch_is_a_tap()
    {
        var t = new GestureTracker();
        Assert.Null(t.Frame(Fingers(3, 0.4, 0.5), T0));
        Assert.Null(t.Frame(Fingers(3, 0.41, 0.5), T0.AddMilliseconds(80)));
        var g = t.Frame([], T0.AddMilliseconds(150));
        Assert.Equal(new TouchGesture(3, null), g);
        Assert.True(g!.Value.IsTap);
    }

    [Fact]
    public void A_long_still_touch_is_not_a_tap()
    {
        var t = new GestureTracker();
        t.Frame(Fingers(3, 0.4, 0.5), T0);
        Assert.Null(t.Frame([], T0.AddSeconds(1)));
    }

    [Fact]
    public void Four_fingers_are_counted_when_the_fourth_joins()
    {
        var t = new GestureTracker();
        t.Frame(Fingers(3, 0.4, 0.5), T0);
        t.Frame(Fingers(4, 0.4, 0.5), T0.AddMilliseconds(20));
        var g = t.Frame(Fingers(4, 0.8, 0.5), T0.AddMilliseconds(100));
        Assert.Equal(new TouchGesture(4, SwipeDirection.Right), g);
    }

    [Fact]
    public void Lifting_after_a_swipe_up_does_not_make_a_swipe_back()
    {
        var t = new GestureTracker();
        t.Frame(Fingers(3, 0.4, 0.6), T0);
        Assert.Equal(new TouchGesture(3, SwipeDirection.Up), t.Frame(Fingers(3, 0.4, 0.3), T0.AddMilliseconds(80)));
        // Fingers lift one by one, and the pad briefly reports three again somewhere else.
        Assert.Null(t.Frame(Fingers(2, 0.4, 0.3), T0.AddMilliseconds(120)));
        Assert.Null(t.Frame(Fingers(3, 0.4, 0.2), T0.AddMilliseconds(140)));
        Assert.Null(t.Frame(Fingers(3, 0.4, 0.6), T0.AddMilliseconds(160)));
        Assert.Null(t.Frame([], T0.AddMilliseconds(200)));
        // A real new gesture later still works.
        t.Frame(Fingers(3, 0.4, 0.3), T0.AddSeconds(2));
        Assert.Equal(new TouchGesture(3, SwipeDirection.Down), t.Frame(Fingers(3, 0.4, 0.6), T0.AddSeconds(2.1)));
    }

    [Fact]
    public void A_finger_lifting_in_the_middle_is_not_a_swipe()
    {
        var t = new GestureTracker();
        t.Frame(Fingers(4, 0.3, 0.5), T0);
        // The fourth finger lifts: the middle of the remaining three jumps, but they did not move.
        Assert.Null(t.Frame(Fingers(3, 0.1, 0.5), T0.AddMilliseconds(50)));
        Assert.Null(t.Frame(Fingers(3, 0.1, 0.5), T0.AddMilliseconds(100)));
    }
}
