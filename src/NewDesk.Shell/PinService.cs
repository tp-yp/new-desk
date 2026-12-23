using System.IO;
using System.Windows;
using System.Windows.Media;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// NewDesk's pinned programs, shared by the bars on all monitors. Kept in NewDesk's own file; the
/// first time, the list starts as a copy of Windows' pins (which are only read, never changed).
/// </summary>
internal static class PinService
{
    private static List<PinnedApp>? _pins;

    /// <summary>The pin file in use: the current desktop page's (until a page is known, the shared one).</summary>
    private static string _file = WindowsPins.PinFile;

    private static string PageFile(string pageId) =>
        Path.Combine(Path.GetDirectoryName(WindowsPins.PinFile)!, "pins", pageId + ".json");

    /// <summary>
    /// Switches the taskbar to a desktop page's own pins. A page seen for the first time starts with
    /// Windows' pins (read only); the first page keeps the pins NewDesk had before pages had their own.
    /// </summary>
    public static void UsePage(string pageId, int pageIndex)
    {
        var file = PageFile(pageId);
        if (string.Equals(file, _file, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            if (!File.Exists(file))
            {
                var start = (pageIndex == 0 ? PinList.Load(WindowsPins.PinFile) : null) ?? WindowsPins.Import();
                PinList.Save(file, start);
                Log.Write($"Pins: page {pageId} starts with {start.Count} pin(s){(pageIndex == 0 ? "" : " from Windows")}.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Pins: could not prepare the page's pins ({ex.Message}); keeping the current ones.");
            return;
        }
        _file = file;
        _pins = null;
        Changed?.Invoke(null, EventArgs.Empty);
    }
    private static readonly Dictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);

    public static event EventHandler? Changed;

    public static IReadOnlyList<PinnedApp> Pins => _pins ??= LoadOrImport();

    private static List<PinnedApp> LoadOrImport()
    {
        try
        {
            if (PinList.Load(_file) is { } saved)
            {
                foreach (var pin in saved) Log.Write($"Pin: {pin.Name} launch={pin.LaunchPath} aumid={pin.AppUserModelId} target={pin.TargetPath}");
                return LaunchGroupList.Refresh(saved, LaunchGroups.All);
            }
            var imported = WindowsPins.Import();
            PinList.Save(_file, imported);
            return imported;
        }
        catch (Exception ex)
        {
            Log.Write($"Pins: could not load ({ex.GetType().Name}: {ex.Message}); the bar shows no pins.");
            return [];
        }
    }

    public static void Pin(PinnedApp pin)
    {
        if (Pins.Any(p => string.Equals(p.LaunchPath, pin.LaunchPath, StringComparison.OrdinalIgnoreCase))) return;
        Update([.. Pins, pin]);
    }

    /// <summary>Pins at a place on the bar (a file or folder dropped there); an existing pin moves there.</summary>
    public static void PinAt(PinnedApp pin, int index)
    {
        var pins = Pins.Where(p => !string.Equals(p.LaunchPath, pin.LaunchPath, StringComparison.OrdinalIgnoreCase)).ToList();
        var existing = Pins.FirstOrDefault(p => string.Equals(p.LaunchPath, pin.LaunchPath, StringComparison.OrdinalIgnoreCase));
        if (existing is not null && Pins.ToList().IndexOf(existing) < index) index--;
        pins.Insert(Math.Clamp(index, 0, pins.Count), existing ?? pin);
        Update(pins);
    }

    public static void Unpin(PinnedApp pin) =>
        Update(Pins.Where(p => !string.Equals(p.LaunchPath, pin.LaunchPath, StringComparison.OrdinalIgnoreCase)).ToList());

    /// <summary>The same pins in a new order (the user dragged them on the bar).</summary>
    public static void Reorder(List<PinnedApp> pins)
    {
        if (pins.Count != Pins.Count
            || pins.Any(p => !Pins.Any(x => string.Equals(x.LaunchPath, p.LaunchPath, StringComparison.OrdinalIgnoreCase))))
            return;
        if (pins.Select(p => p.LaunchPath).SequenceEqual(Pins.Select(p => p.LaunchPath), StringComparer.OrdinalIgnoreCase)) return;
        Log.Write("Pins: new order " + string.Join(", ", pins.Select(p => p.Name)));
        Update(pins);
    }

    /// <summary>A launch group was renamed, changed or deleted: its pin follows.</summary>
    public static void RefreshGroups()
    {
        if (!Pins.Any(p => LaunchGroupList.IdOf(p.LaunchPath) is not null)) return;
        Update(LaunchGroupList.Refresh(Pins, LaunchGroups.All));
    }

    private static void Update(List<PinnedApp> pins)
    {
        _pins = pins;
        try
        {
            PinList.Save(_file, pins);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Pins: could not save: {ex.Message}");
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static readonly Dictionary<string, ImageSource?> LargeIcons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A large, sharp icon (160 pixels, from Windows' image factory) for a file, program or Apps-folder
    /// item, for the looks that draw icons big inside circles or squares; null when Windows has none.
    /// </summary>
    public static ImageSource? LargeIconOf(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (CustomIcons.Find(path) is { } own) return own;
        if (LaunchGroups.Find(path) is { } group) return LaunchGroups.IconOf(group);
        if (LargeIcons.TryGetValue(path, out var cached)) return cached;
        var image = ShellImages.Icon(path, AdaptiveIcons.SourceSize) is { } pixels ? AdaptiveIcons.ToBitmap(pixels) : null;
        return LargeIcons[path] = image;
    }

    public static ImageSource? IconOfStoreApp(string appUserModelId) =>
        IconOf(new PinnedApp(WindowsPins.StoreAppPath(appUserModelId), appUserModelId, null, ""));

    public static ImageSource? IconOf(PinnedApp pin)
    {
        if (CustomIcons.Find(CustomIcons.KeysOf(pin)) is { } own) return own;
        if (LaunchGroups.Find(pin.LaunchPath) is { } group) return LaunchGroups.IconOf(group);
        if (Icons.TryGetValue(pin.LaunchPath, out var cached)) return cached;
        ImageSource? image = null;
        var handle = WindowsPins.LargeIcon(pin);
        if (handle != 0)
        {
            try
            {
                var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                    handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                image = source;
            }
            catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.COMException)
            {
                Log.Write($"Pins: no icon for {pin.Name}: {ex.Message}");
            }
            finally { JumpLists.DestroyIcon(handle); }
        }
        return Icons[pin.LaunchPath] = image;
    }
}
