using System.IO;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// The small pictures next to the headlines, downloaded and decoded on a worker thread and kept in memory.
/// <para>
/// They used to be given to WPF as a web address (BitmapImage.UriSource). WPF then looks the site's name up
/// (DNS) on the UI thread before downloading, and with no internet, or a filter that does not answer, that
/// lookup took about 12 seconds for every picture each time the headlines were read (every 5 minutes): the
/// whole shell froze. Now the UI thread never touches the network; a picture shows once it has arrived.
/// </para>
/// </summary>
internal static class HeadlineImages
{
    private const int MaxKept = 200;
    private static readonly HttpClient Http = CreateClient();
    private static readonly Dictionary<string, ImageSource> Kept = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, DateTime> FailedAt = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Task<ImageSource?>> Loading = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim Parallel = new(4);

    private static HttpClient CreateClient()
    {
        var client = Net.Client(TimeSpan.FromSeconds(15), decompress: true);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
        client.DefaultRequestHeaders.Accept.ParseAdd("image/avif, image/webp, image/png, image/jpeg, image/*;q=0.8, */*;q=0.5");
        return client;
    }

    /// <summary>The picture if it is already here (UI thread).</summary>
    public static ImageSource? Find(string address) => Kept.TryGetValue(address, out var image) ? image : null;

    /// <summary>
    /// Gets the picture (UI thread; the work happens on a worker). Null when it can't be had: no internet,
    /// the site did not give it, or it failed in the last 30 minutes.
    /// </summary>
    public static Task<ImageSource?> Get(Uri address, int decodeWidth)
    {
        var key = address.AbsoluteUri;
        if (Kept.TryGetValue(key, out var kept)) return Task.FromResult<ImageSource?>(kept);
        if (address.Scheme is not ("http" or "https") || !Net.Online) return Task.FromResult<ImageSource?>(null);
        if (FailedAt.TryGetValue(key, out var failed) && DateTime.UtcNow - failed < TimeSpan.FromMinutes(30))
            return Task.FromResult<ImageSource?>(null);
        if (Loading.TryGetValue(key, out var running)) return running;
        var task = LoadAndKeep(address, key, decodeWidth);
        if (!task.IsCompleted) Loading[key] = task;
        return task;
    }

    private static async Task<ImageSource?> LoadAndKeep(Uri address, string key, int decodeWidth)
    {
        ImageSource? image = null;
        try { image = await Net.Off(() => Download(address, decodeWidth)); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or NotSupportedException
                                       or ArgumentException or InvalidOperationException or FileFormatException or OutOfMemoryException
                                       or System.Runtime.InteropServices.COMException)
        {
            // Quietly: a missing picture is common and the headline shows without it.
        }
        // Back on the UI thread (the caller's): remember the answer.
        Loading.Remove(key);
        if (image is null)
        {
            FailedAt[key] = DateTime.UtcNow;
            return null;
        }
        if (Kept.Count >= MaxKept) Kept.Clear();
        Kept[key] = image;
        return image;
    }

    private static async Task<ImageSource?> Download(Uri address, int decodeWidth)
    {
        await Parallel.WaitAsync();
        try
        {
            using var answer = await Http.GetAsync(address);
            if (!answer.IsSuccessStatusCode) return null;
            var bytes = await answer.Content.ReadAsByteArrayAsync();
            if (bytes.Length == 0 || bytes.Length > 20_000_000) return null;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = new MemoryStream(bytes);
            bitmap.DecodePixelWidth = decodeWidth;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        finally { Parallel.Release(); }
    }
}
