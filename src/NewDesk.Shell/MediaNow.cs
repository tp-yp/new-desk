using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NewDesk.Platform;
using Windows.Media.Control;

namespace NewDesk.Shell;

/// <summary>
/// What is playing now, in any program that reports it to Windows (browsers, Spotify, the media player...),
/// with play/pause, next and previous. Uses Windows' own media controls (the same Windows' volume flyout
/// shows), so it works with or without Explorer.
/// </summary>
internal static class MediaNow
{
    private static GlobalSystemMediaTransportControlsSessionManager? _manager;
    private static GlobalSystemMediaTransportControlsSession? _session;
    private static bool _starting;

    public static string Title { get; private set; } = "";
    public static string Artist { get; private set; } = "";
    public static string App { get; private set; } = "";
    public static ImageSource? Picture { get; private set; }
    public static bool Playing { get; private set; }
    public static bool HasSession => _session is not null;
    public static bool CanPrevious { get; private set; }
    public static bool CanNext { get; private set; }

    /// <summary>Raised (on any thread) when what plays, or whether it plays, changed.</summary>
    public static event Action? Changed;

    /// <summary>Starts listening (once); safe to call often.</summary>
    public static async void Start()
    {
        if (_manager is not null || _starting) return;
        _starting = true;
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => Follow(_manager.GetCurrentSession());
            Follow(_manager.GetCurrentSession());
        }
        catch (Exception ex)
        {
            Log.Write($"Media: Windows' media controls are not available: {ex.Message}");
        }
        finally { _starting = false; }
    }

    private static void Follow(GlobalSystemMediaTransportControlsSession? session)
    {
        if (_session is not null)
        {
            _session.MediaPropertiesChanged -= OnProperties;
            _session.PlaybackInfoChanged -= OnPlayback;
        }
        _session = session;
        if (session is not null)
        {
            session.MediaPropertiesChanged += OnProperties;
            session.PlaybackInfoChanged += OnPlayback;
            App = AppName(session.SourceAppUserModelId);
        }
        else
        {
            Title = Artist = App = "";
            Picture = null;
            Playing = false;
        }
        ReadPlayback();
        _ = ReadProperties();
        Changed?.Invoke();
    }

    private static void OnProperties(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) => _ = ReadProperties();

    private static void OnPlayback(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        ReadPlayback();
        Changed?.Invoke();
    }

    private static void ReadPlayback()
    {
        try
        {
            var info = _session?.GetPlaybackInfo();
            Playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            CanPrevious = info?.Controls.IsPreviousEnabled == true;
            CanNext = info?.Controls.IsNextEnabled == true;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException) { Playing = false; }
    }

    private static async Task ReadProperties()
    {
        var session = _session;
        if (session is null) return;
        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            if (session != _session) return;
            Title = props.Title ?? "";
            Artist = props.Artist is { Length: > 0 } a ? a : props.AlbumTitle ?? "";
            Picture = null;
            if (props.Thumbnail is { } thumb)
            {
                using var stream = await thumb.OpenReadAsync();
                using var input = stream.AsStreamForRead();
                var memory = new MemoryStream();
                await input.CopyToAsync(memory);
                memory.Position = 0;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 160;
                image.StreamSource = memory;
                image.EndInit();
                image.Freeze();
                Picture = image;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Media: could not read what plays: {ex.Message}");
        }
        Changed?.Invoke();
    }

    private static string AppName(string aumid)
    {
        if (string.IsNullOrEmpty(aumid)) return "";
        try
        {
            if (aumid.Contains('!')) return WindowsPins.StoreAppName(aumid);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
        var name = Path.GetFileNameWithoutExtension(aumid);
        return name.Length > 0 ? char.ToUpperInvariant(name[0]) + name[1..] : aumid;
    }

    public static async void PlayPause() { try { if (_session is { } s) await s.TryTogglePlayPauseAsync(); } catch (Exception ex) { Log.Write($"Media: {ex.Message}"); } }
    public static async void Next() { try { if (_session is { } s) await s.TrySkipNextAsync(); } catch (Exception ex) { Log.Write($"Media: {ex.Message}"); } }
    public static async void Previous() { try { if (_session is { } s) await s.TrySkipPreviousAsync(); } catch (Exception ex) { Log.Write($"Media: {ex.Message}"); } }
}
