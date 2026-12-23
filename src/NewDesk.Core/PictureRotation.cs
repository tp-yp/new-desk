namespace NewDesk.Core;

/// <summary>
/// Which picture of a folder shows now. Worked out from the clock, so nothing has to be saved each time the
/// picture changes, and after a restart the same picture is still there until its time is over.
/// </summary>
public static class PictureRotation
{
    /// <summary>The choices for how often the picture changes, in minutes.</summary>
    public static readonly int[] MinuteChoices = [1, 5, 15, 30, 60, 180, 1440];
    public const int DefaultMinutes = 30;

    private static readonly string[] Extensions = [".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".heic"];

    public static bool IsPicture(string file) => Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase);

    /// <param name="count">How many pictures there are.</param>
    /// <param name="skip">How many times the user asked for the next picture.</param>
    /// <returns>The picture's place in the list, or -1 when there are none.</returns>
    public static int IndexAt(DateTime now, int count, int minutes, int skip, bool shuffle)
    {
        if (count <= 0) return -1;
        var step = now.Ticks / (TimeSpan.TicksPerMinute * Math.Max(1, minutes)) + Math.Max(0, skip);
        var place = (int)(step % count);
        if (!shuffle || count < 3) return place;
        // Each round through the folder has an order of its own, and shows every picture once.
        var round = step / count;
        var order = OrderOf(round, count);
        // The first of a round is never the last of the one before it.
        if (order[0] == OrderOf(round - 1, count)[^1]) (order[0], order[1]) = (order[1], order[0]);
        return order[place];
    }

    private static int[] OrderOf(long round, int count)
    {
        var order = Enumerable.Range(0, count).ToArray();
        new Random(unchecked((int)(round * 7919 + count))).Shuffle(order);
        return order;
    }
}
