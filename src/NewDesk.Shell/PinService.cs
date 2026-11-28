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
    private static readonly Dictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);

    public static event EventHandler? Changed;

    public static IReadOnlyList<PinnedApp> Pins => _pins ??= LoadOrImport();

    private static List<PinnedApp> LoadOrImport()
    {
        try
        {
            if (PinList.Load(WindowsPins.PinFile) is { } saved)
            {
                foreach (var pin in saved) Log.Write($"Pin: {pin.Name} launch={pin.LaunchPath} aumid={pin.AppUserModelId} target={pin.TargetPath}");
                return saved;
            }
            var imported = WindowsPins.Import();
            PinList.Save(WindowsPins.PinFile, imported);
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

    public static void Unpin(PinnedApp pin) =>
        Update(Pins.Where(p => !string.Equals(p.LaunchPath, pin.LaunchPath, StringComparison.OrdinalIgnoreCase)).ToList());

    private static void Update(List<PinnedApp> pins)
    {
        _pins = pins;
        try
        {
            PinList.Save(WindowsPins.PinFile, pins);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Pins: could not save: {ex.Message}");
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static ImageSource? IconOfStoreApp(string appUserModelId) =>
        IconOf(new PinnedApp(WindowsPins.StoreAppPath(appUserModelId), appUserModelId, null, ""));

    public static ImageSource? IconOf(PinnedApp pin)
    {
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
