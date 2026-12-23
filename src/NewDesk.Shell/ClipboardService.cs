using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// NewDesk's clipboard history (Win+V). Better than Windows' own: it is kept in a file, so it survives signing
/// out and restarting; the user chooses how many days to keep it; pinned items stay until unpinned, in the
/// user's order; pictures and screenshots are kept too (also screenshots that were only saved to the Screenshots
/// folder). Text keeps its formatting. Copies a program marks as private (password managers) are never kept.
/// Everything stays on this computer, in %LOCALAPPDATA%\NewDesk\clipboard.
/// </summary>
internal sealed class ClipboardService : IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const int MaxTextLength = 2_000_000;

    public static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "clipboard");
    private static readonly string HistoryFile = Path.Combine(Folder, "history.json");
    public static readonly string ImagesFolder = Path.Combine(Folder, "images");

    private readonly Dispatcher _dispatcher;
    private readonly HwndSource _window;
    private readonly DispatcherTimer _settle;
    private readonly DispatcherTimer _prune;
    private FileSystemWatcher? _screenshots;
    private DateTime _ownChangeUntil;

    public ClipHistory History { get; }

    /// <summary>Raised on the UI thread after the history changed.</summary>
    public event Action? Changed;

    public static ClipboardService? Current { get; private set; }

    private readonly bool _sample;

    /// <summary>For the screenshots: a history of samples, not listening and not saving anything.</summary>
    internal ClipboardService(Dispatcher dispatcher, ClipHistory sample)
    {
        _dispatcher = dispatcher;
        _sample = true;
        History = sample;
        _settle = new DispatcherTimer();
        _prune = new DispatcherTimer();
        _window = new HwndSource(new HwndSourceParameters("NewDesk clipboard sample") { Width = 0, Height = 0, WindowStyle = 0 });
    }

    public ClipboardService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        History = ClipHistory.Load(HistoryFile);
        CleanUp();

        _settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _settle.Tick += (_, _) => { _settle.Stop(); Capture(); };
        _prune = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
        _prune.Tick += (_, _) => CleanUp();
        _prune.Start();

        _window = new HwndSource(new HwndSourceParameters("NewDesk clipboard") { Width = 0, Height = 0, WindowStyle = 0 });
        _window.AddHook((nint hwnd, int msg, nint wParam, nint lParam, ref bool handled) =>
        {
            if (msg == WM_CLIPBOARDUPDATE)
            {
                // Programs often put several formats one after the other: read once it settles.
                _settle.Stop();
                _settle.Start();
            }
            return 0;
        });
        if (!PasteKeys.Listen(_window.Handle)) Log.Write("Clipboard: could not listen for copies.");
        WatchScreenshots();
        UiSettings.Changed += WatchScreenshots;
        Current = this;
        Log.Write($"Clipboard history: {History.Items.Count} item(s) kept from before.");
    }

    // ---- Reading what was copied ----

    // The copy is read on a thread of its own, never on the UI thread: reading the clipboard asks the program
    // that copied for its data (Windows' "delayed rendering"), and a busy program (Excel with a large range, a
    // hung browser) can take many seconds to answer. Read on the UI thread, that froze the whole shell.
    private static Dispatcher? _reader;
    private int _readingCopy;
    private bool _copyAgain;

    private static Dispatcher Reader()
    {
        if (_reader is not null) return _reader;
        Dispatcher? made = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            made = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        })
        { IsBackground = true, Name = "NewDesk clipboard reader" };
        thread.SetApartmentState(ApartmentState.STA); // the clipboard is only read from a single-threaded apartment
        thread.Start();
        ready.Wait();
        return _reader = made!;
    }

    private void Capture()
    {
        if (!UiSettings.Current.ClipboardHistory) return;
        if (DateTime.UtcNow < _ownChangeUntil) return; // NewDesk itself put it there (a paste from the history)
        // A read still running (the program that copied is slow): read once more when it ends, for the newest copy.
        if (Interlocked.Exchange(ref _readingCopy, 1) == 1)
        {
            _copyAgain = true;
            return;
        }
        var images = UiSettings.Current.ClipboardImages;
        var started = DateTime.UtcNow;
        Reader().BeginInvoke(() =>
        {
            try { ReadCopy(images); }
            finally
            {
                var took = DateTime.UtcNow - started;
                if (took > TimeSpan.FromSeconds(2)) Log.Write($"Clipboard: reading a copy took {took.TotalSeconds:0.0} s (the program that copied was slow to answer).");
                _dispatcher.BeginInvoke(() =>
                {
                    Volatile.Write(ref _readingCopy, 0);
                    if (_copyAgain)
                    {
                        _copyAgain = false;
                        Capture();
                    }
                });
            }
        });
    }

    /// <summary>Reads what was copied (on the reader thread) and adds it to the history on the UI thread.</summary>
    private void ReadCopy(bool images)
    {
        IDataObject? data = null;
        for (var attempt = 0; attempt < 5 && data is null; attempt++)
        {
            try { data = Clipboard.GetDataObject(); }
            catch (Exception ex) when (ex is COMException or ExternalException)
            {
                Thread.Sleep(40); // another program has the clipboard open for a moment
            }
        }
        if (data is null) return;
        try
        {
            if (IsPrivate(data)) return;
            var item = Read(data);
            if (item is not null)
            {
                _dispatcher.BeginInvoke(() => Add(item));
                return;
            }
            if (!images || ReadImage(data) is not { } image) return;
            // Pictures: a frozen copy of the pixels; the fingerprint and the PNG file are made on another worker.
            var pixels = Detach(image);
            var when = DateTimeOffset.Now;
            Task.Run(() =>
            {
                try
                {
                    if (SaveImage(pixels, when, "copy") is { } saved) _dispatcher.BeginInvoke(() => Add(saved));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or OutOfMemoryException)
                {
                    Log.Write($"Clipboard: could not keep a picture ({ex.Message}).");
                }
            });
        }
        catch (Exception ex) when (ex is COMException or ExternalException or IOException or InvalidOperationException or NotSupportedException or OutOfMemoryException or ArgumentException)
        {
            Log.Write($"Clipboard: could not read a copy ({ex.Message}).");
        }
    }

    /// <summary>Copies the program asked to keep out of clipboard histories (Windows' own rules for this).</summary>
    private static bool IsPrivate(IDataObject data)
    {
        if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") || data.GetDataPresent("Clipboard Viewer Ignore")) return true;
        foreach (var format in new[] { "CanIncludeInClipboardHistory" })
        {
            if (!data.GetDataPresent(format)) continue;
            if (data.GetData(format) is MemoryStream stream && stream.Length >= 4)
            {
                var bytes = stream.ToArray();
                if (BitConverter.ToInt32(bytes, 0) == 0) return true;
            }
        }
        return false;
    }

    private static ClipItem? Read(IDataObject data)
    {
        var now = DateTimeOffset.Now;
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
        {
            var text = string.Join("\n", files);
            return new ClipItem { Kind = ClipKind.Files, Text = text, Hash = ClipHistory.HashOf("files:" + text), Copied = now, Source = "copy" };
        }
        if (data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string { Length: > 0 and <= MaxTextLength } plain
            && !string.IsNullOrWhiteSpace(plain))
        {
            string? html = null, rtf = null;
            try { if (data.GetDataPresent(DataFormats.Html) && data.GetData(DataFormats.Html) is string { Length: <= MaxTextLength } h) html = h; }
            catch (Exception ex) when (ex is COMException or OutOfMemoryException) { }
            try { if (data.GetDataPresent(DataFormats.Rtf) && data.GetData(DataFormats.Rtf) is string { Length: <= MaxTextLength } r) rtf = r; }
            catch (Exception ex) when (ex is COMException or OutOfMemoryException) { }
            return new ClipItem { Kind = ClipKind.Text, Text = plain, Html = html, Rtf = rtf, Hash = ClipHistory.HashOf(plain), Copied = now, Source = "copy" };
        }
        return null;
    }

    private static BitmapSource? ReadImage(IDataObject data)
    {
        // A PNG keeps see-through parts; Windows' own bitmap formats come next.
        if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream png)
        {
            try
            {
                var frame = BitmapDecoder.Create(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                frame.Freeze();
                return frame;
            }
            catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException) { }
        }
        if (!data.GetDataPresent(DataFormats.Bitmap) && !data.GetDataPresent(DataFormats.Dib)) return null;
        try
        {
            // Windows' bitmaps (a PrintScreen, for one) often say "see-through" with nothing visible: drop that.
            if (Clipboard.GetImage() is not { } bitmap) return null;
            return new FormatConvertedBitmap(bitmap, PixelFormats.Bgr32, null, 0);
        }
        catch (Exception ex) when (ex is COMException or ExternalException or NotSupportedException or ArgumentException) { return null; }
    }

    /// <summary>A frozen copy of a picture's pixels that any thread can use (the clipboard's own bitmap can't leave this thread).</summary>
    private static BitmapSource Detach(BitmapSource image)
    {
        var pixels = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var stride = pixels.PixelWidth * 4;
        var buffer = new byte[stride * pixels.PixelHeight];
        pixels.CopyPixels(buffer, stride, 0);
        var copy = BitmapSource.Create(pixels.PixelWidth, pixels.PixelHeight, 96, 96, PixelFormats.Bgra32, null, buffer, stride);
        copy.Freeze();
        return copy;
    }

    /// <summary>Keeps a picture as a PNG file of the history's own (named by its content, so the same picture is one file).</summary>
    internal static ClipItem? SaveImage(BitmapSource image, DateTimeOffset when, string source)
    {
        if (image.PixelWidth < 1 || image.PixelHeight < 1 || (long)image.PixelWidth * image.PixelHeight > 80_000_000) return null;
        var pixels = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var stride = pixels.PixelWidth * 4;
        var buffer = new byte[stride * pixels.PixelHeight];
        pixels.CopyPixels(buffer, stride, 0);
        var hash = ClipHistory.HashOf(buffer);
        Directory.CreateDirectory(ImagesFolder);
        var file = hash + ".png";
        var path = Path.Combine(ImagesFolder, file);
        if (!File.Exists(path))
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(pixels));
            var temp = path + ".tmp";
            using (var stream = File.Create(temp)) encoder.Save(stream);
            File.Move(temp, path, overwrite: true);
        }
        return new ClipItem
        {
            Kind = ClipKind.Image, ImageFile = file, ImageWidth = image.PixelWidth, ImageHeight = image.PixelHeight,
            Hash = hash, Copied = when, Source = source,
        };
    }

    private void Add(ClipItem item)
    {
        History.Add(item);
        Save();
    }

    // ---- The Screenshots folder ----

    private void WatchScreenshots()
    {
        var want = UiSettings.Current.ClipboardHistory && UiSettings.Current.ClipboardImages && UiSettings.Current.ClipboardScreenshotsFolder;
        if (want == (_screenshots is not null)) return;
        if (!want)
        {
            _screenshots?.Dispose();
            _screenshots = null;
            return;
        }
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
        try
        {
            Directory.CreateDirectory(folder);
            _screenshots = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName, IncludeSubdirectories = false };
            _screenshots.Created += (_, e) => OnScreenshot(e.FullPath);
            _screenshots.Renamed += (_, e) => OnScreenshot(e.FullPath);
            _screenshots.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Write($"Clipboard: the Screenshots folder can't be watched ({ex.Message}).");
            _screenshots = null;
        }
    }

    private void OnScreenshot(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg")) return;
        Task.Run(async () =>
        {
            // The program is still writing it: wait until it can be read.
            for (var attempt = 0; attempt < 20; attempt++)
            {
                await Task.Delay(300);
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                    frame.Freeze();
                    var item = SaveImage(frame, DateTimeOffset.Now, "screenshot");
                    if (item is not null) _ = _dispatcher.BeginInvoke(() => Add(item));
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or OutOfMemoryException)
                {
                    Log.Write($"Clipboard: a screenshot could not be read ({ex.Message}).");
                    return;
                }
            }
        });
    }

    // ---- What the panel does ----

    /// <summary>Puts an item on the clipboard (and on top of the history). Plain: text without its formatting.</summary>
    public bool PutOnClipboard(ClipItem item, bool plain = false)
    {
        var data = new DataObject();
        switch (item.Kind)
        {
            case ClipKind.Text:
                data.SetText(item.Text ?? "", TextDataFormat.UnicodeText);
                if (!plain && item.Html is { } html) data.SetData(DataFormats.Html, html);
                if (!plain && item.Rtf is { } rtf) data.SetData(DataFormats.Rtf, rtf);
                break;
            case ClipKind.Files:
                var files = new StringCollection();
                files.AddRange(item.Files.ToArray());
                data.SetFileDropList(files);
                data.SetText(item.Text ?? "", TextDataFormat.UnicodeText);
                break;
            case ClipKind.Image:
                if (ImageOf(item, decodeWidth: 0) is not { } image) return false;
                data.SetImage(image);
                try { data.SetData("PNG", new MemoryStream(File.ReadAllBytes(ImagePath(item)!))); }
                catch (IOException) { }
                break;
        }
        _ownChangeUntil = DateTime.UtcNow.AddMilliseconds(800);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(data, copy: true);
                History.Add(new ClipItem { Kind = item.Kind, Hash = item.Hash, Copied = DateTimeOffset.Now, ImageFile = item.ImageFile });
                Save();
                return true;
            }
            catch (Exception ex) when (ex is COMException or ExternalException)
            {
                Thread.Sleep(50);
            }
        }
        Log.Write("Clipboard: could not put an item back on the clipboard.");
        return false;
    }

    /// <summary>Takes out pictures of this size copied since then (a snip whose details were hidden afterwards).</summary>
    public void ForgetPictures(DateTimeOffset since, int width, int height)
    {
        foreach (var item in History.Items.Where(i => i.Kind == ClipKind.Image && !i.Pinned && i.Copied >= since && i.ImageWidth == width && i.ImageHeight == height).ToList())
            Remove(item);
    }

    public void SetPinned(ClipItem item, bool pinned)
    {
        History.SetPinned(item.Id, pinned);
        Save();
    }

    public void MovePinned(ClipItem item, int index)
    {
        History.MovePinned(item.Id, index);
        Save();
    }

    public void Remove(ClipItem item)
    {
        if (History.Remove(item.Id) is { } gone) DeleteImages([gone]);
        Save();
    }

    public void ClearUnpinned()
    {
        DeleteImages(History.ClearUnpinned());
        Save();
    }

    public static string? ImagePath(ClipItem item) => item.ImageFile is { } f ? Path.Combine(ImagesFolder, f) : null;

    /// <summary>The item's picture, made smaller for a preview when <paramref name="decodeWidth"/> is set.</summary>
    public static BitmapSource? ImageOf(ClipItem item, int decodeWidth)
    {
        if (ImagePath(item) is not { } path || !File.Exists(path)) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodeWidth > 0 && item.ImageWidth > decodeWidth) image.DecodePixelWidth = decodeWidth;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // ---- Keeping it tidy ----

    /// <summary>Drops what is older than the chosen days, and picture files nothing uses any more.</summary>
    public void CleanUp()
    {
        var gone = History.Prune(UiSettings.Current.ClipboardKeepDays, DateTimeOffset.Now);
        DeleteImages(gone);
        // Sweeping the pictures folder touches the disk: on a worker thread (right after waking, a sleeping
        // disk made this hourly look hold up the UI thread).
        var used = History.Items.Select(i => i.ImageFile).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        Task.Run(() =>
        {
            try
            {
                if (!Directory.Exists(ImagesFolder)) return;
                foreach (var file in Directory.EnumerateFiles(ImagesFolder))
                    if (!used.Contains(Path.GetFileName(file)) && File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddMinutes(-5))
                        File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        });
        if (gone.Count > 0) Save();
    }

    private void DeleteImages(IEnumerable<ClipItem> items)
    {
        foreach (var item in items)
        {
            if (item.ImageFile is not { } file || History.Items.Any(i => i.ImageFile == file)) continue;
            try { File.Delete(Path.Combine(ImagesFolder, file)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void Save()
    {
        if (_sample)
        {
            Changed?.Invoke();
            return;
        }
        try { History.Save(HistoryFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Clipboard: could not save the history: {ex.Message}"); }
        Changed?.Invoke();
    }

    public void Dispose()
    {
        UiSettings.Changed -= WatchScreenshots;
        if (!_sample) PasteKeys.StopListening(_window.Handle);
        _screenshots?.Dispose();
        _settle.Stop();
        _prune.Stop();
        _window.Dispose();
        if (Current == this) Current = null;
    }
}
