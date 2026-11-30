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

    // Names, not numbers, for the taskbar items' enums, so the file stays readable.
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    /// <summary>The clock panel's month view follows the Hebrew calendar.</summary>
    public bool HebrewCalendar { get; set; }

    /// <summary>The bar shows the battery percentage instead of the battery icon.</summary>
    public bool BatteryPercent { get; set; }

    /// <summary>The overall look: Windows 11, Material (Android) or Mac.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ShellStyle>))]
    public ShellStyle Style { get; set; } = ShellStyle.Windows11;

    /// <summary>Light, dark, or as Windows.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ColorMode>))]
    public ColorMode ColorMode { get; set; } = ColorMode.System;

    /// <summary>The accent colour as "#RRGGBB", or null for Windows' accent colour.</summary>
    public string? Accent { get; set; }

    /// <summary>See-through (acrylic) Start and panels in the Windows 11 look.</summary>
    public bool Transparency { get; set; } = true;

    /// <summary>How see-through the glass bars and the panels are, in percent.</summary>
    public int TransparencyLevel { get; set; } = ShellTheme.DefaultTransparencyLevel;

    /// <summary>The taskbar's items: order, which part of the bar, shown or hidden. Null: Windows' layout.</summary>
    public List<NewDesk.Core.BarSlot>? TaskbarItems { get; set; }

    /// <summary>The Mac look's own items (dock, top bar's two ends). Null: the Mac layout.</summary>
    public List<NewDesk.Core.BarSlot>? MacTaskbarItems { get; set; }

    /// <summary>Mac look: the space the dock takes at the bottom of the screen.</summary>
    public int DockHeight { get; set; } = NewDesk.Core.TaskbarLayout.DefaultDockHeight;

    /// <summary>Mac look: the height of the bar at the top of the screen.</summary>
    public int TopBarHeight { get; set; } = NewDesk.Core.TaskbarLayout.DefaultTopBarHeight;

    /// <summary>Program buttons in the middle of the bar or at its start (right, in Hebrew).</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<NewDesk.Core.AppsAlignment>))]
    public NewDesk.Core.AppsAlignment AppsAlignment { get; set; } = NewDesk.Core.AppsAlignment.Center;

    /// <summary>The taskbar's height in device-independent pixels (Windows 11: 48).</summary>
    public int TaskbarHeight { get; set; } = 48;

    /// <summary>The user's own line of text on the bar (shown where the "own text" item is placed).</summary>
    public string? TaskbarText { get; set; }

    /// <summary>The widgets button opens Windows' own widgets board (when Explorer runs), else NewDesk's.</summary>
    public bool WidgetsWindowsBoard { get; set; } = true;

    /// <summary>The widgets button shows the weather and news headlines, read from the internet.</summary>
    public bool WidgetsOnline { get; set; } = true;

    /// <summary>The place for the weather, as the user typed it (a city).</summary>
    public string? WeatherPlace { get; set; } = "ירושלים";

    /// <summary>The news feed (RSS) for the headlines.</summary>
    public string? NewsFeed { get; set; } = "https://www.emess.co.il/";

    /// <summary>Program buttons close together on the bar, with less space around each.</summary>
    public bool TaskbarCompact { get; set; }

    /// <summary>Which date the taskbar shows.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<NewDesk.Core.BarDateMode>))]
    public NewDesk.Core.BarDateMode TaskbarDate { get; set; } = NewDesk.Core.BarDateMode.FollowCalendar;

    /// <summary>Desktop icons show a check box (on hover and when selected) for picking several with the mouse.</summary>
    public bool DesktopCheckBoxes { get; set; }

    /// <summary>Folders NewDesk opens go to Files when it is installed.</summary>
    public bool OpenFoldersInFiles { get; set; } = true;

    /// <summary>Desktop icons snap to the grid. Off: they stay exactly where they are dropped.</summary>
    public bool DesktopAlignToGrid { get; set; } = true;

    /// <summary>The size of the desktop's page bar (dots and arrows), in percent.</summary>
    public int PageBarSize { get; set; } = 100;

    /// <summary>Sizes offered for the page bar.</summary>
    public static readonly int[] PageBarSizes = [100, 125, 150, 175, 200];

    /// <summary>The page bar's size made valid (one of <see cref="PageBarSizes"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double PageBarScale => (PageBarSizes.Contains(PageBarSize) ? PageBarSize : 100) / 100.0;

    /// <summary>Android look: how many programs side by side in the app drawer.</summary>
    public int DrawerColumns { get; set; } = 5;

    /// <summary>Android look: the size of the round icons in the app drawer, in device-independent pixels.</summary>
    public int DrawerIconSize { get; set; } = 52;

    /// <summary>Android look: the program names under the icons in the app drawer.</summary>
    public bool DrawerLabels { get; set; } = true;

    /// <summary>Choices offered for the drawer's grid and icons.</summary>
    public static readonly int[] DrawerColumnChoices = [4, 5, 6, 7, 8];
    public static readonly int[] DrawerIconSizes = [40, 46, 52, 60, 68];

    [System.Text.Json.Serialization.JsonIgnore]
    public int DrawerColumnsValid => DrawerColumnChoices.Contains(DrawerColumns) ? DrawerColumns : 5;

    [System.Text.Json.Serialization.JsonIgnore]
    public int DrawerIconSizeValid => DrawerIconSizes.Contains(DrawerIconSize) ? DrawerIconSize : 52;

    /// <summary>The taskbar's items made whole (see <see cref="NewDesk.Core.TaskbarLayout.Normalize"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public List<NewDesk.Core.BarSlot> Layout => Style == ShellStyle.Mac
        ? NewDesk.Core.TaskbarLayout.Normalize(MacTaskbarItems, mac: true)
        : NewDesk.Core.TaskbarLayout.Normalize(TaskbarItems);

    /// <summary>Keeps a layout for the look in use (null: that look's own default).</summary>
    public void SetLayout(List<NewDesk.Core.BarSlot>? layout)
    {
        if (Style == ShellStyle.Mac) MacTaskbarItems = layout;
        else TaskbarItems = layout;
    }

    /// <summary>Raised after a choice was saved, so every bar can update.</summary>
    public static event Action? Changed;

    public static UiSettings Current => _current ??= Load();

    private static UiSettings Load()
    {
        try
        {
            if (System.IO.File.Exists(File))
                return JsonSerializer.Deserialize<UiSettings>(System.IO.File.ReadAllText(File), Options) ?? new UiSettings();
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
            System.IO.File.WriteAllText(temp, JsonSerializer.Serialize(Current, Options));
            System.IO.File.Move(temp, File, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Settings: could not save: {ex.Message}");
        }
        Changed?.Invoke();
    }
}
