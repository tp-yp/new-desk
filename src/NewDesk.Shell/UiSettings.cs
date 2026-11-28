using System.IO;
using System.Text.Json;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>Small display choices the user makes in NewDesk's panels, kept in NewDesk's own file.</summary>
internal sealed class UiSettings
{
    private static readonly string File =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "settings.json");

    private static UiSettings? _current;

    /// <summary>The clock panel's month view follows the Hebrew calendar.</summary>
    public bool HebrewCalendar { get; set; }

    /// <summary>The bar shows the battery percentage instead of the battery icon.</summary>
    public bool BatteryPercent { get; set; }

    /// <summary>Raised after a choice was saved, so every bar can update.</summary>
    public static event Action? Changed;

    public static UiSettings Current => _current ??= Load();

    private static UiSettings Load()
    {
        try
        {
            if (System.IO.File.Exists(File))
                return JsonSerializer.Deserialize<UiSettings>(System.IO.File.ReadAllText(File)) ?? new UiSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"Settings: could not read ({ex.Message}); using defaults.");
        }
        return new UiSettings();
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            var temp = File + ".tmp";
            System.IO.File.WriteAllText(temp, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
            System.IO.File.Move(temp, File, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Settings: could not save: {ex.Message}");
        }
        Changed?.Invoke();
    }
}
