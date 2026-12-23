using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ManagedShell.ShellFolders;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>Sorting the desktop's icons, and pages whose background takes turns between a folder's pictures.</summary>
public partial class DesktopWindow
{
    // ---- Sorting the icons ----

    /// <summary>A folder's last sort: what was where before it, and how the sort left the icons.</summary>
    private sealed record SortDone(DesktopSort By, bool Reverse, Dictionary<string, Cell> Before, Dictionary<string, FreeSpot> BeforeFree, Dictionary<string, Cell> After);

    private readonly Dictionary<string, SortDone> _sorts = new(StringComparer.OrdinalIgnoreCase);
    private bool _sorting;

    private MenuItem SortMenu()
    {
        var path = FolderOf(Page);
        var menu = Item(Strings.DesktopSort, "\uE8CB", null, _folder is not null);
        foreach (var (by, text) in new[] { (DesktopSort.Name, Strings.DesktopSortName), (DesktopSort.Type, Strings.DesktopSortType), (DesktopSort.Date, Strings.DesktopSortDate), (DesktopSort.Size, Strings.DesktopSortSize) })
        {
            var entry = new MenuItem { Header = text };
            entry.Click += (_, _) => _ = SortIcons(path, by);
            menu.Items.Add(entry);
        }
        if (_sorts.ContainsKey(path))
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(Strings.DesktopSortUndo, "\uE7A7", () => UndoSort(path)));
        }
        return menu;
    }

    /// <summary>Puts the page's icons in order, once; from then on they can be moved as always. The same choice again turns the order around.</summary>
    private async Task SortIcons(string path, DesktopSort by)
    {
        if (_sorting || !_folders.TryGetValue(path, out var open)) return;
        _sorting = true;
        try
        {
            var icons = open.View.OfType<ShellItem>().Select(i => (Key: KeyOf(i), Name: i.DisplayName, i.IsFileSystem, i.IsFolder, i.Path)).ToList();
            var tiles = GroupsOf(path).Tiles.Select(t => new SortedIcon(t.Group.Key, t.Group.Name, false, true, "", DateTime.MinValue, 0)).ToList();
            // Sizes and dates are read from the disk: not on the thread that draws.
            var read = await Task.Run(() => icons.Select(i => ReadForSort(i.Key, i.Name, i.IsFileSystem, i.IsFolder, i.Path)).ToList());
            var grid = GridFor(path);
            _sorts.TryGetValue(path, out var last);
            var untouched = last is not null && last.After.All(c => grid.Cells.TryGetValue(c.Key, out var cell) && cell == c.Value);
            var reverse = untouched && last!.By == by && !last.Reverse;
            // Sorting twice in a row: "back to how it was" still means before the first one.
            var before = untouched ? last!.Before : new Dictionary<string, Cell>(grid.Cells, StringComparer.OrdinalIgnoreCase);
            var beforeFree = untouched ? last!.BeforeFree : new Dictionary<string, FreeSpot>(grid.FreeSpots, StringComparer.OrdinalIgnoreCase);
            grid.Arrange(IconSort.Order([.. tiles, .. read], by, reverse, Comparer<string>.Create(FileOps.CompareNames)));
            _sorts[path] = new SortDone(by, reverse, before, beforeFree, new Dictionary<string, Cell>(grid.Cells, StringComparer.OrdinalIgnoreCase));
            _panel?.InvalidateArrange();
            Log.Write($"Desktop: {read.Count} icons sorted by {by}{(reverse ? ", reversed" : "")}.");
        }
        catch (Exception ex) { Log.Write($"Desktop: sorting failed: {ex.Message}"); }
        finally { _sorting = false; }
    }

    private void UndoSort(string path)
    {
        if (!_sorts.Remove(path, out var sort)) return;
        GridFor(path).Restore(sort.Before, sort.BeforeFree);
        _panel?.InvalidateArrange();
    }

    private static SortedIcon ReadForSort(string key, string name, bool isFile, bool isFolder, string path)
    {
        var date = DateTime.MinValue;
        long size = 0;
        try
        {
            if (isFile && Directory.Exists(path)) date = Directory.GetLastWriteTime(path);
            else if (isFile)
            {
                var info = new FileInfo(path);
                (date, size) = (info.LastWriteTime, info.Length);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return new SortedIcon(key, name, !isFile, isFolder, isFolder ? "" : Path.GetExtension(path), date, size);
    }

    // ---- Pictures that take turns ----

    /// <summary>Each folder's pictures by name, and when they were read (new pictures join after a while).</summary>
    private readonly Dictionary<string, (string[] Files, DateTime Read)> _pictures = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _readingPictures = new(StringComparer.OrdinalIgnoreCase);
    private DispatcherTimer? _pictureTimer;
    private string? _wallPath;

    private void InitPictures()
    {
        _pictureTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        _pictureTimer.Tick += (_, _) =>
        {
            if (Page.PicturesFolder is null) return;
            if (PictureOf(Page) is { } now && !string.Equals(now, _wallPath, StringComparison.OrdinalIgnoreCase)) ApplyWallpaper(fade: true);
        };
        _pictureTimer.Start();
    }

    /// <summary>The page's own background picture now: the chosen one, or the folder's whose turn it is. Null: none, or not read yet.</summary>
    private string? PictureOf(DesktopPage page)
    {
        if (page.PicturesFolder is not { } folder) return page.Wallpaper;
        if (!_pictures.TryGetValue(folder, out var known) || DateTime.UtcNow - known.Read > TimeSpan.FromMinutes(10)) _ = ReadPictures(folder);
        if (known.Files is not { Length: > 0 } files) return null;
        return files[PictureRotation.IndexAt(DateTime.Now, files.Length, page.PicturesMinutes, page.PicturesSkip, page.PicturesShuffle)];
    }

    /// <summary>Reads the folder's list of pictures on a worker (it may be on a slow or sleeping disk), then shows the one whose turn it is.</summary>
    private async Task ReadPictures(string folder)
    {
        if (!_readingPictures.Add(folder)) return;
        try
        {
            var files = await Task.Run(() =>
            {
                try
                {
                    return Directory.EnumerateFiles(folder).Where(PictureRotation.IsPicture)
                        .Order(Comparer<string>.Create((a, b) => FileOps.CompareNames(Path.GetFileName(a), Path.GetFileName(b)))).ToArray();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    Log.Write($"Desktop: could not read the pictures of {folder}: {ex.Message}");
                    return null;
                }
            });
            var first = !_pictures.ContainsKey(folder);
            // A disk that is away for a moment: the pictures known before stay in turn.
            _pictures[folder] = (files ?? (_pictures.TryGetValue(folder, out var before) ? before.Files : []), DateTime.UtcNow);
            if (first && string.Equals(Page.PicturesFolder, folder, StringComparison.OrdinalIgnoreCase)) ApplyWallpaper();
        }
        finally { _readingPictures.Remove(folder); }
    }

    private void ChoosePictures()
    {
        if (PickFolder(Strings.DesktopPicturesTitle, Page.PicturesFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)) is not { } folder) return;
        bool any;
        try { any = Directory.EnumerateFiles(folder).Any(PictureRotation.IsPicture); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { any = false; }
        if (!any)
        {
            MessageBox.Show(Strings.DesktopPicturesNone, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            return;
        }
        _pictures.Remove(folder);
        _set.ReplaceCurrent(Page with { PicturesFolder = folder, PicturesSkip = 0, Wallpaper = null });
        PageChanged(0);
    }

    /// <summary>A change that shows at once, without the page moving.</summary>
    private void ChangePictures(DesktopPage page)
    {
        _set.ReplaceCurrent(page);
        Save();
        ApplyWallpaper(fade: true);
    }

    private MenuItem PicturesEveryMenu()
    {
        var menu = Item(Strings.DesktopPicturesEvery, "\uE823", null);
        foreach (var minutes in PictureRotation.MinuteChoices)
        {
            var entry = new MenuItem
            {
                Header = minutes switch
                {
                    1 => Strings.EveryMinute,
                    60 => Strings.EveryHour,
                    1440 => Strings.EveryDay,
                    > 60 => string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.EveryHours, minutes / 60),
                    _ => string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.EveryMinutes, minutes),
                },
                IsChecked = Page.PicturesMinutes == minutes,
            };
            entry.Click += (_, _) => ChangePictures(Page with { PicturesMinutes = minutes });
            menu.Items.Add(entry);
        }
        return menu;
    }

    /// <summary>Puts a new background in place; <paramref name="fade"/>: over the one before, softly.</summary>
    private void SetWall(Brush? brush, bool fade)
    {
        Wall.BeginAnimation(OpacityProperty, null);
        WallBefore.Background = null;
        if (fade && brush is not null && Wall.Background is { } before && !ReferenceEquals(before, brush))
        {
            WallBefore.Background = before;
            var animation = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(900)) { FillBehavior = FillBehavior.Stop };
            animation.Completed += (_, _) => { if (ReferenceEquals(Wall.Background, brush)) WallBefore.Background = null; };
            Wall.Background = brush;
            Wall.BeginAnimation(OpacityProperty, animation);
            return;
        }
        Wall.Background = brush;
    }

    // ---- Launch groups ----

    private MenuItem LaunchGroupsMenu()
    {
        var menu = Item(Strings.LgTitle, "\uE768", null);
        foreach (var group in LaunchGroups.All)
        {
            var entry = new MenuItem { Header = group.Name.Replace("_", "__"), Icon = new Image { Source = LaunchGroups.IconOf(group), Width = 18, Height = 18 }, IsEnabled = group.Items.Count > 0 };
            entry.Click += (_, _) => LaunchGroups.Run(group);
            menu.Items.Add(entry);
        }
        if (LaunchGroups.All.Count > 0) menu.Items.Add(new Separator());
        menu.Items.Add(Item(Strings.LgManage, "\uE713", () => ((App)Application.Current).OpenSettings(Strings.LgTitle)));
        return menu;
    }
}
