using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// The user's launch groups: several programs, folders, files and websites that open with one click, from the
/// taskbar (a group can be pinned like a program), the desktop's menu or the settings.
/// </summary>
internal static class LaunchGroups
{
    private static readonly string StoreFile =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "launch-groups.json");

    private static List<LaunchGroup>? _all;
    private static readonly Dictionary<string, ImageSource> Icons = [];

    public static event Action? Changed;

    public static IReadOnlyList<LaunchGroup> All => _all ??= Read();

    /// <summary>For the screenshots: these groups, not the user's.</summary>
    internal static void UseSamples(List<LaunchGroup>? groups)
    {
        _all = groups;
        Icons.Clear();
    }

    private static List<LaunchGroup> Read()
    {
        try { return LaunchGroupList.Load(StoreFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Launch groups: could not read them: {ex.Message}");
            return [];
        }
    }

    /// <summary>Saves the groups after a change, and lets the pins and menus follow.</summary>
    public static void Save()
    {
        try { LaunchGroupList.Save(StoreFile, All); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Launch groups: could not save them: {ex.Message}");
        }
        Icons.Clear();
        PinService.RefreshGroups();
        Changed?.Invoke();
    }

    public static LaunchGroup Add(string name)
    {
        var group = new LaunchGroup { Name = name };
        _all = [.. All, group];
        Save();
        return group;
    }

    public static void Remove(LaunchGroup group)
    {
        _all = All.Where(g => g != group).ToList();
        Save();
    }

    public static LaunchGroup? Find(string launchPath) =>
        LaunchGroupList.IdOf(launchPath) is { } id ? All.FirstOrDefault(g => g.Id == id) : null;

    public static bool IsPinned(LaunchGroup group) => PinService.Pins.Any(p => p.LaunchPath == LaunchGroupList.PinFor(group).LaunchPath);

    /// <summary>A pin that is a group: opens the group. False for any other pin.</summary>
    public static bool TryLaunch(PinnedApp pin)
    {
        if (LaunchGroupList.IdOf(pin.LaunchPath) is null) return false;
        if (Find(pin.LaunchPath) is { } group) Run(group);
        return true;
    }

    /// <summary>Opens everything in the group, one shortly after the other so they don't fight over the front.</summary>
    public static void Run(LaunchGroup group)
    {
        // A group inside a group would open without end.
        var items = new Queue<PinnedApp>(group.Items.Where(i => LaunchGroupList.IdOf(i.LaunchPath) is null));
        if (items.Count == 0) return;
        Log.Write($"Launch groups: opening {items.Count} item(s).");
        void Next()
        {
            var item = items.Dequeue();
            if (LaunchGroupList.IsWeb(item)) Launcher.Open(item.LaunchPath);
            else WindowsPins.Launch(item);
        }
        Next();
        if (items.Count == 0) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) =>
        {
            Next();
            if (items.Count == 0) timer.Stop();
        };
        timer.Start();
    }

    /// <summary>The group's picture: a small plate with its first items' icons, like the desktop's folders.</summary>
    public static ImageSource IconOf(LaunchGroup group)
    {
        // The picture follows the look and its light or dark colours.
        var key = $"{group.Id}|{Theme.Current.IsLight}|{Theme.Current.IsMac}|{Theme.Current.IsMaterial}";
        if (Icons.TryGetValue(key, out var known)) return known;
        var plate = Plate(group.Items.Count > 0 ? group.Items.Take(4).Select(ItemIcon).ToList() : [Glyph("\uE71D")]);
        // A plain picture: the looks that cut icons into circles read its pixels.
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawImage(plate, new Rect(0, 0, 160, 160));
        var picture = new RenderTargetBitmap(160, 160, 96, 96, PixelFormats.Pbgra32);
        picture.Render(visual);
        picture.Freeze();
        return Icons[key] = picture;
    }

    /// <summary>
    /// Up to four icons, as large as they fit: they are seen at the size of one taskbar icon. Android and Mac cut
    /// every icon to their own shape, so there the plate is theirs.
    /// </summary>
    private static DrawingImage Plate(List<ImageSource> icons)
    {
        var theme = Theme.Current;
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 96, 96))));
        if (!theme.UsesDrawer)
        {
            var plate = new SolidColorBrush(theme.IsLight ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x3A, 0x3A, 0x3A));
            var rim = new Pen(new SolidColorBrush(Color.FromArgb(0x60, 0x80, 0x80, 0x80)), 3);
            drawing.Children.Add(new GeometryDrawing(plate, rim, new RectangleGeometry(new Rect(2, 2, 92, 92), 16, 16)));
        }
        const double gap = 4;
        var room = theme.UsesDrawer ? 84.0 : 80.0;
        var (columns, rows) = (icons.Count > 1 ? 2 : 1, icons.Count > 2 ? 2 : 1);
        var size = columns == 1 ? room * 0.8 : (room - gap) / 2;
        for (var i = 0; i < icons.Count; i++)
        {
            // A single one in the last row stands in the middle.
            var inRow = i / columns == rows - 1 && icons.Count % columns != 0 ? icons.Count % columns : columns;
            var x = (96 - inRow * size - (inRow - 1) * gap) / 2 + i % columns * (size + gap);
            var y = (96 - rows * size - (rows - 1) * gap) / 2 + i / columns * (size + gap);
            drawing.Children.Add(new ImageDrawing(icons[i], new Rect(x, y, size, size)));
        }
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }

    public static ImageSource ItemIcon(PinnedApp item) =>
        LaunchGroupList.IsWeb(item) ? Glyph("\uE774") : PinService.LargeIconOf(item.LaunchPath) ?? PinService.IconOf(item) ?? Glyph("\uE7C3");

    private static DrawingImage Glyph(string glyph)
    {
        var text = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe Fluent Icons, Segoe MDL2 Assets"), 40, Theme.Current.Accent, 1);
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 48, 48))));
        drawing.Children.Add(new GeometryDrawing(Theme.Current.Accent, null, text.BuildGeometry(new Point((48 - text.Width) / 2, (48 - text.Height) / 2))));
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
}
