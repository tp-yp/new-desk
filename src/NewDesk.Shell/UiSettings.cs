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

    /// <summary>Dark mode by itself: never, from sunset, or between two hours.</summary>
    public NewDesk.Core.AutoDarkMode AutoDark { get; set; }

    /// <summary>The hours for <see cref="NewDesk.Core.AutoDarkMode.Hours"/>, as "19:00".</summary>
    public string AutoDarkFrom { get; set; } = "19:00";
    public string AutoDarkTo { get; set; } = "07:00";

    /// <summary>What automatic dark mode last switched to, so a switch by hand since then is left alone.</summary>
    public bool? AutoDarkApplied { get; set; }

    /// <summary>Do not disturb is on until then (the last possible date: until turned off). Null: off.</summary>
    public DateTime? DndUntil { get; set; }

    /// <summary>No notification pop-ups while a film, game or presentation fills the screen.</summary>
    public bool DndFullScreen { get; set; } = true;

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

    /// <summary>Lines of own text the user kept, to show again later (the one shown is <see cref="TaskbarText"/>).</summary>
    public List<string> SavedTexts { get; set; } = [];

    /// <summary>A picture of the user's own for the Start button (a file), or null for the look's own.</summary>
    public string? StartIcon { get; set; }

    /// <summary>Pictures of the user's own for programs, by the program's key (its app ID or path): a picture file.</summary>
    public Dictionary<string, string> AppIcons { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Desktop icons' size in device-independent pixels (one of <see cref="DesktopIconSizes"/>).</summary>
    public int DesktopIconSize { get; set; } = 48;

    public static readonly int[] DesktopIconSizes = [32, 40, 48, 64, 80, 96];

    [System.Text.Json.Serialization.JsonIgnore]
    public int DesktopIconSizeValid => DesktopIconSizes.Contains(DesktopIconSize) ? DesktopIconSize : 48;

    /// <summary>Which screen edge the taskbar sits on (Windows 11 and Android looks).</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<NewDesk.Core.BarEdge>))]
    public NewDesk.Core.BarEdge TaskbarEdge { get; set; } = NewDesk.Core.BarEdge.Bottom;

    /// <summary>Mac look: which edge the dock sits on (bottom, left or right; the top bar stays at the top).</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<NewDesk.Core.BarEdge>))]
    public NewDesk.Core.BarEdge DockEdge { get; set; } = NewDesk.Core.BarEdge.Bottom;

    /// <summary>The main bar (the taskbar, or the Mac look's dock) hides itself and shows when the pointer reaches its edge.</summary>
    public bool BarAutoHide { get; set; }

    /// <summary>The edge of the main bar (the taskbar, or the Mac look's dock) in the look in use.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public NewDesk.Core.BarEdge MainEdge => Style == ShellStyle.Mac
        ? (DockEdge is NewDesk.Core.BarEdge.Left or NewDesk.Core.BarEdge.Right ? DockEdge : NewDesk.Core.BarEdge.Bottom)
        : TaskbarEdge;

    /// <summary>The news sites read, all of them (replaces the one site and the extra ones of earlier versions).</summary>
    public void SetNewsFeeds(IEnumerable<string> feeds)
    {
        NewsFeed = null;
        MoreNewsFeeds = feeds.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The widgets button opens Windows' own widgets board (when Explorer runs), else NewDesk's.</summary>
    public bool WidgetsWindowsBoard { get; set; } = true;

    /// <summary>The widgets button shows the weather and news headlines, read from the internet.</summary>
    public bool WidgetsOnline { get; set; } = true;

    /// <summary>The widgets button shows the weather.</summary>
    public bool ButtonWeather { get; set; } = true;

    /// <summary>The widgets button shows the headlines in turn.</summary>
    public bool ButtonNews { get; set; } = true;

    /// <summary>The widgets board shows the weather.</summary>
    public bool BoardWeather { get; set; } = true;

    /// <summary>The widgets board shows the headlines.</summary>
    public bool BoardNews { get; set; } = true;

    /// <summary>The place for the weather, as the user typed it (a city).</summary>
    public string? WeatherPlace { get; set; } = "ירושלים";

    /// <summary>The news feed (RSS) for the headlines.</summary>
    public string? NewsFeed { get; set; } = "https://www.emess.co.il/feed";

    /// <summary>More news sites or feeds of the user's own (one address each), read together with <see cref="NewsFeed"/>.</summary>
    public List<string> MoreNewsFeeds { get; set; } = [];

    /// <summary>A reminder's sound: a file of Windows' Media folder, "*" for Windows' notification sound, "" for none.</summary>
    public string ReminderSound { get; set; } = "Alarm01.wav";

    /// <summary>The timer's sound, the same way.</summary>
    public string TimerSound { get; set; } = "Alarm02.wav";

    /// <summary>Every site whose headlines are shown: the chosen one and the user's own, without repeats.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public List<string> AllNewsFeeds =>
        new[] { NewsFeed }.Concat(MoreNewsFeeds ?? []).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>How often the weather and the headlines are read again, in minutes (fractions allowed).</summary>
    public double NewsMinutes { get; set; } = 15;

    /// <summary>How many of the newest headlines are kept and shown (older ones drop off).</summary>
    public int NewsKeep { get; set; } = 30;

    [System.Text.Json.Serialization.JsonIgnore]
    public int NewsKeepCount => Math.Clamp(NewsKeep, 3, 200);

    /// <summary>The shortest wait between readings NewDesk allows, so a typo can't flood the site.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public TimeSpan NewsInterval => TimeSpan.FromSeconds(Math.Max(5, double.IsFinite(NewsMinutes) ? NewsMinutes * 60 : 900));

    /// <summary>Parts of the widgets board the user took off it ("Today", "Headlines", "Computer", "Notifications", "Notes").</summary>
    public List<string> WidgetsHidden { get; set; } = [];

    /// <summary>The order of the widgets board's rows (keys); rows not named keep their place after these.</summary>
    public List<string> WidgetsOrder { get; set; } = [];

    /// <summary>Rows of two widgets whose two sides were swapped.</summary>
    public List<string> WidgetsSwapped { get; set; } = [];

    /// <summary>Desktop widgets snap to their own grid of cells (1×1, 2×1…); off: any place and any size.</summary>
    public bool WidgetsDesktopGrid { get; set; } = true;

    /// <summary>How many columns wide the widgets board is (it is widened by dragging its free edge).</summary>
    public int WidgetsBoardColumns { get; set; } = NewDesk.Core.BoardLayout.DefaultColumns;

    /// <summary>The size the user dragged each part of the widgets board to (by its key).</summary>
    public Dictionary<string, BoardPartSize> WidgetsBoardSizes { get; set; } = [];

    /// <summary>The widgets board's own data for widgets that keep some (the website's address, the pictures' folder), by part key.</summary>
    public Dictionary<string, NewDesk.Core.PlacedWidget> WidgetsBoardItems { get; set; } = [];

    /// <summary>Older versions' on/off for programs close together; read once into <see cref="TaskbarSpacing"/>.</summary>
    public bool TaskbarCompact { get; set; }

    /// <summary>The "close all windows" button asks first (else it closes them at once).</summary>
    public bool CloseAllAsk { get; set; } = true;

    /// <summary>Only NewDesk's notification pop-ups: Windows' own are turned off while NewDesk runs.</summary>
    public bool OnlyOwnPopups { get; set; } = true;

    /// <summary>How long a notification pop-up stays (seconds, 1 to 120).</summary>
    public int PopupSeconds { get; set; } = 6;

    /// <summary>How close together the program buttons are: 0 as Windows, 1 a little closer, 2 as close as they go.</summary>
    public int TaskbarSpacing { get; set; }

    /// <summary>Transparency kept for each look on its own (the key is the look's name).</summary>
    public Dictionary<string, LookGlass> GlassByLook { get; set; } = [];

    /// <summary>Whether <paramref name="style"/> is see-through, and how much. Before a look has its own, the old shared choice.</summary>
    public LookGlass GlassOf(ShellStyle style) =>
        GlassByLook.TryGetValue(style.ToString(), out var glass) ? glass : new LookGlass { On = Transparency, Level = TransparencyLevel };

    public void SetGlass(ShellStyle style, bool? on = null, int? level = null)
    {
        var now = GlassOf(style);
        GlassByLook[style.ToString()] = new LookGlass { On = on ?? now.On, Level = level ?? now.Level };
    }

    /// <summary>Which date the taskbar shows.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<NewDesk.Core.BarDateMode>))]
    public NewDesk.Core.BarDateMode TaskbarDate { get; set; } = NewDesk.Core.BarDateMode.FollowCalendar;

    /// <summary>Desktop icons show a check box (on hover and when selected) for picking several with the mouse.</summary>
    public bool DesktopCheckBoxes { get; set; }

    /// <summary>Folders NewDesk opens go to Files when it is installed.</summary>
    public bool OpenFoldersInFiles { get; set; } = true;

    /// <summary>While NewDesk is the shell: start the Store apps that start with the computer.</summary>
    public bool StartStoreApps { get; set; } = true;

    /// <summary>The user's own on/off for single Store apps' startup tasks (by "family/task"); missing: as Windows says.</summary>
    public Dictionary<string, bool> StoreStartup { get; set; } = [];

    /// <summary>NewDesk keeps a history of what is copied.</summary>
    public bool ClipboardHistory { get; set; } = true;

    /// <summary>Days an unpinned item stays in the clipboard history (0: no time limit).</summary>
    public int ClipboardKeepDays { get; set; } = 30;

    public static readonly int[] ClipboardKeepChoices = [1, 7, 30, 90, 365, 0];

    /// <summary>Pictures (and screenshots) go into the history too.</summary>
    public bool ClipboardImages { get; set; } = true;

    /// <summary>New pictures in the Screenshots folder go into the history (also screenshots that were only saved).</summary>
    public bool ClipboardScreenshotsFolder { get; set; } = true;

    /// <summary>Win+V opens NewDesk's clipboard also while Explorer runs (while NewDesk is the shell it always does).</summary>
    public bool ClipboardWinV { get; set; } = true;

    /// <summary>Win+Shift+S and PrintScreen open NewDesk's snipping tool also while Explorer runs (while NewDesk is the shell they always do).</summary>
    public bool OwnSnip { get; set; } = true;

    /// <summary>Snip "translate": the translation is drawn over the picture, in place of the original text (off: in a text window).</summary>
    public bool SnipTranslateOnScreen { get; set; } = true;

    /// <summary>While NewDesk is the only shell: Win+V opens NewDesk's clipboard history (off: Windows' own).</summary>
    public bool ShellOwnClipboard { get; set; } = true;

    /// <summary>While NewDesk is the only shell: Win+Shift+S and PrintScreen open NewDesk's snipping tool (off: Windows').</summary>
    public bool ShellOwnSnip { get; set; } = true;

    /// <summary>File search: every file name of the computer's drives kept in an index, so a search answers at once.</summary>
    public bool FileIndex { get; set; } = true;

    /// <summary>The keys that open file search (modifiers as RegisterHotKey takes them, and a virtual-key code; 0 = none).</summary>
    public uint FileSearchModifiers { get; set; } = 0x2 | 0x1; // Ctrl+Alt

    public uint FileSearchKey { get; set; } = 0x46; // F

    /// <summary>File search: folders before files in the results.</summary>
    public bool FileSearchFoldersFirst { get; set; } = true;

    /// <summary>File search: hidden and system items (and the Windows folder) are left out.</summary>
    public bool FileSearchSkipHidden { get; set; } = true;

    /// <summary>File search: folders left out of the index.</summary>
    public List<string> FileSearchExclude { get; set; } = [];

    /// <summary>File search: when not empty, only these folders are searched.</summary>
    public List<string> FileSearchOnly { get; set; } = [];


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

    /// <summary>Windows 11 look: "All apps" as a grid of icons (the drawer's, with dragging), not a list.</summary>
    public bool StartAllAppsGrid { get; set; }

    /// <summary>Android look: the size of the round icons in the app drawer, in device-independent pixels.</summary>
    public int DrawerIconSize { get; set; } = 52;

    /// <summary>Android look: the program names under the icons in the app drawer.</summary>
    public bool DrawerLabels { get; set; } = true;

    /// <summary>Programs hidden from NewDesk's Start (by app ID, with their name for the settings list). Windows' Start folder is not touched.</summary>
    public Dictionary<string, string> StartHiddenApps { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The settings password: a PBKDF2 hash and its salt (base64), or null for no password.</summary>
    public string? SettingsPasswordHash { get; set; }
    public string? SettingsPasswordSalt { get; set; }

    /// <summary>Choices offered for the drawer's grid and icons.</summary>
    public static readonly int[] DrawerColumnChoices = [4, 5, 6, 7, 8];
    public static readonly int[] DrawerIconSizes = [28, 34, 40, 46, 52, 60, 68];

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
            {
                var loaded = JsonSerializer.Deserialize<UiSettings>(System.IO.File.ReadAllText(File), Options) ?? new UiSettings();
                // Earlier versions kept the news sites' home pages; their feeds are known now.
                loaded.NewsFeed = loaded.NewsFeed switch
                {
                    "https://www.emess.co.il/" => "https://www.emess.co.il/feed",
                    "https://hm-news.co.il/" or "https://hm-news.co.il/feed/" => "https://hm-news.co.il/feed",
                    var other => other,
                };
                // A version of the settings window saved the known sites' names instead of their addresses.
                loaded.MoreNewsFeeds = (loaded.MoreNewsFeeds ?? [])
                    .Select(f => OnlineFeeds.NewsSites.FirstOrDefault(k => k.Name == f.Trim()).Url ?? (f.Trim() == "https://hm-news.co.il/feed/" ? "https://hm-news.co.il/feed" : f))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                loaded.WidgetsHidden ??= [];
                loaded.WidgetsOrder ??= [];
                loaded.FileSearchExclude ??= [];
                loaded.FileSearchOnly ??= [];
                loaded.WidgetsSwapped ??= [];
                loaded.WidgetsBoardSizes ??= [];
                loaded.WidgetsBoardItems ??= [];
                loaded.WidgetsBoardColumns = Math.Clamp(loaded.WidgetsBoardColumns, NewDesk.Core.BoardLayout.MinColumns, NewDesk.Core.BoardLayout.MaxColumns);
                // The board's pairs (a clock beside a timer…) are separate parts now, each placed on its own.
                foreach (var (pair, first, second) in new[] { ("ClockTimer", "Clock", "Timer"), ("MediaBattery", "Media", "Battery") })
                {
                    var at = loaded.WidgetsOrder.IndexOf(pair);
                    if (at < 0) continue;
                    var swapped = loaded.WidgetsSwapped.Contains(pair);
                    loaded.WidgetsOrder.RemoveAt(at);
                    loaded.WidgetsOrder.InsertRange(at, swapped ? [second, first] : [first, second]);
                }
                loaded.MoreNewsFeeds ??= [];
                loaded.GlassByLook ??= [];
                loaded.SavedTexts ??= [];
                loaded.StoreStartup ??= [];
                loaded.AppIcons = new Dictionary<string, string>(loaded.AppIcons ?? [], StringComparer.OrdinalIgnoreCase);
                loaded.StartHiddenApps = new Dictionary<string, string>(loaded.StartHiddenApps ?? [], StringComparer.OrdinalIgnoreCase);
                // "Programs close together" was on or off; now there is a middle step.
                if (loaded.TaskbarCompact)
                {
                    if (loaded.TaskbarSpacing == 0) loaded.TaskbarSpacing = 2;
                    loaded.TaskbarCompact = false;
                }
                return loaded;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"Settings: could not read ({ex.Message}); using defaults.");
        }
        return new UiSettings();
    }

    /// <summary>Reads the file again (after a backup was brought back) and lets everything update.</summary>
    public static void Reload()
    {
        _current = Load();
        Changed?.Invoke();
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

/// <summary>One look's transparency: on or off, and how see-through (percent).</summary>
public sealed class LookGlass
{
    public bool On { get; set; } = true;
    public int Level { get; set; } = ShellTheme.DefaultTransparencyLevel;
}

/// <summary>The size of a part of the widgets board: how many columns wide, and how tall (null: as tall as its content).</summary>
internal sealed class BoardPartSize
{
    public int Span { get; set; }

    /// <summary>Older versions' exact height; read as the nearest number of rows.</summary>
    public double? Height { get; set; }

    /// <summary>The height in rows of the board's grid (null: as tall as its content).</summary>
    public int? Rows { get; set; }

    /// <summary>The place the user dragged the part to (column from the reading-start side, row); null: it flows.</summary>
    public int? Column { get; set; }

    public int? Row { get; set; }
}
