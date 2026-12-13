using System.IO;
using System.Net.Http;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NewDesk.Shell.Translation;

/// <summary>
/// Hebrew &lt;-&gt; English translation on the computer, with no internet: the translation pack (two QuickMT models, or Opus-MT in older packs,
/// about 470 MB on disk) is installed once into %LOCALAPPDATA%\NewDesk\translation. A model is loaded only when text is
/// translated, and let go again after a few idle minutes, so it costs no memory the rest of the time.
/// </summary>
internal static partial class OfflineTranslator
{
    public const string HebrewToEnglish = "he-en";
    public const string EnglishToHebrew = "en-he";

    /// <summary>How long a loaded model stays in memory after the last translation.</summary>
    public static TimeSpan KeepLoaded { get; set; } = TimeSpan.FromMinutes(3);

    public static string Folder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "translation");

    private static readonly Lock Gate = new();
    private static readonly SemaphoreSlim Busy = new(1, 1);
    private static ITranslationModel? _loaded;
    private static Timer? _unload;

    /// <summary>Whether the pack is there with both directions.</summary>
    public static bool IsInstalled => IsPack(Folder);

    /// <summary>Hebrew to English when the text has more Hebrew letters than English ones, else English to Hebrew.</summary>
    public static string DirectionFor(string text)
    {
        int hebrew = 0, latin = 0;
        foreach (var c in text)
        {
            if (c is >= 'א' and <= 'ת') hebrew++;
            else if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z') latin++;
        }
        return hebrew >= latin ? HebrewToEnglish : EnglishToHebrew;
    }

    /// <summary>How many letters of the direction's source language the text has.</summary>
    public static int SourceLetters(string text, string direction)
    {
        var count = 0;
        foreach (var c in text)
        {
            if (direction == HebrewToEnglish ? c is >= '\u05D0' and <= '\u05EA' : c is >= 'a' and <= 'z' or >= 'A' and <= 'Z') count++;
        }
        return count;
    }

    /// <summary>Translates text (one direction or the other, by its letters). Runs on a background thread.</summary>
    public static async Task<(string Text, string Direction)> TranslateAsync(string text, string? direction = null, CancellationToken cancel = default)
    {
        direction ??= DirectionFor(text);
        await Busy.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            return (await Task.Run(() => Translate(text, direction, cancel), cancel).ConfigureAwait(false), direction);
        }
        finally
        {
            Busy.Release();
        }
    }

    private static string Translate(string text, string direction, CancellationToken cancel)
    {
        var model = Model(direction);
        using var stop = cancel.Register(model.Stop);
        var result = new StringBuilder();
        foreach (var paragraph in Paragraphs(text))
        {
            cancel.ThrowIfCancellationRequested();
            var line = new StringBuilder();
            foreach (var sentence in Sentences(paragraph))
            {
                cancel.ThrowIfCancellationRequested();
                var translated = model.TranslateSentence(sentence);
                if (translated.Length == 0) continue;
                if (line.Length > 0) line.Append(' ');
                line.Append(translated);
            }
            if (result.Length > 0) result.AppendLine();
            result.Append(line);
        }
        Touch();
        return result.ToString().Trim();
    }

    private static ITranslationModel Model(string direction)
    {
        lock (Gate)
        {
            _unload?.Dispose();
            _unload = null;
            if (_loaded?.Direction == direction) return _loaded;
            _loaded?.Dispose(); // one direction in memory at a time
            _loaded = null;
            var folder = Path.Combine(Folder, direction);
            if (!IsDirection(folder)) throw new FileNotFoundException("The translation pack is not installed.", folder);
            var info = JsonSerializer.Deserialize<PackInfo>(File.ReadAllText(Path.Combine(folder, "pack.json")), PackInfo.Json)
                ?? throw new InvalidDataException("pack.json is empty.");
            var threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
            _loaded = info.Kind == "quickmt" ? QuickModel.Load(folder, info, threads) : MarianModel.Load(folder, threads);
            return _loaded;
        }
    }

    private static void Touch()
    {
        lock (Gate)
        {
            _unload?.Dispose();
            _unload = new Timer(_ => Unload(), null, KeepLoaded, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Lets go of the loaded model (its memory goes back to Windows).</summary>
    public static void Unload()
    {
        if (!Busy.Wait(0)) return; // translating right now; the next idle timer unloads it
        try
        {
            lock (Gate)
            {
                _unload?.Dispose();
                _unload = null;
                _loaded?.Dispose();
                _loaded = null;
            }
        }
        finally
        {
            Busy.Release();
        }
        GC.Collect();
    }

    // ---- Cutting text into sentences ----

    /// <summary>
    /// Paragraphs, with the lines inside each joined: text read from a picture breaks lines where the picture did,
    /// often in the middle of a sentence. A line that ends a sentence, or a blank line, ends the paragraph.
    /// </summary>
    internal static List<string> Paragraphs(string text)
    {
        var paragraphs = new List<string>();
        var current = new StringBuilder();
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                Flush();
                continue;
            }
            if (current.Length > 0) current.Append(' ');
            current.Append(line);
            if (line[^1] is '.' or '!' or '?' or ':' or ';') Flush();
        }
        Flush();
        return paragraphs;

        void Flush()
        {
            if (current.Length > 0) paragraphs.Add(current.ToString());
            current.Clear();
        }
    }

    /// <summary>Sentences of a paragraph; a very long one is cut at spaces so the model sees no more than it can.</summary>
    internal static IEnumerable<string> Sentences(string paragraph)
    {
        foreach (var sentence in SentenceEnd().Split(paragraph))
        {
            var rest = sentence.Trim();
            while (rest.Length > MaxChars)
            {
                var cut = rest.LastIndexOf(' ', MaxChars);
                if (cut < MaxChars / 2) cut = MaxChars;
                yield return rest[..cut].Trim();
                rest = rest[cut..].Trim();
            }
            if (rest.Length > 0) yield return rest;
        }
    }

    private const int MaxChars = 300;

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex SentenceEnd();

    // ---- The pack on disk ----

    private static bool IsDirection(string folder) =>
        new[] { "pack.json", "encoder.onnx", "decoder.onnx", "source.tsv", "vocab.txt" }.All(f => File.Exists(Path.Combine(folder, f)));

    private static bool IsPack(string folder) =>
        File.Exists(Path.Combine(folder, "translation.json"))
        && IsDirection(Path.Combine(folder, HebrewToEnglish))
        && IsDirection(Path.Combine(folder, EnglishToHebrew));

    /// <summary>Size of the installed pack in bytes (0 when it is not there).</summary>
    public static long SizeOnDisk()
    {
        try { return Directory.Exists(Folder) ? new DirectoryInfo(Folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0; }
        catch (IOException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }
    }

    /// <summary>Removes the pack from the computer.</summary>
    public static void Remove()
    {
        Unload();
        lock (Gate)
        {
            if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
        }
    }

    /// <summary>
    /// Installs the pack from a zip: the one NewDesk downloads, or one downloaded by hand (also a zip that holds
    /// the pack inside a folder or inside another zip, as GitHub's downloads do).
    /// </summary>
    public static async Task InstallFromZipAsync(string zip, CancellationToken cancel = default)
    {
        await Task.Run(() =>
        {
            var parent = Path.GetDirectoryName(Folder)!;
            Directory.CreateDirectory(parent);
            var work = Path.Combine(parent, "translation.new");
            if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
            try
            {
                Directory.CreateDirectory(work);
                ZipFile.ExtractToDirectory(zip, work);
                var root = FindPack(work, cancel) ?? throw new InvalidDataException("The file is not a NewDesk translation pack.");
                cancel.ThrowIfCancellationRequested();
                Unload();
                lock (Gate)
                {
                    if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
                    Directory.Move(root, Folder);
                }
            }
            finally
            {
                try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
                catch (IOException) { }
            }
        }, cancel).ConfigureAwait(false);
    }

    private static string? FindPack(string folder, CancellationToken cancel, int depth = 0)
    {
        if (IsPack(folder)) return folder;
        if (depth > 3) return null;
        foreach (var sub in Directory.GetDirectories(folder))
            if (FindPack(sub, cancel, depth + 1) is { } found) return found;
        foreach (var inner in Directory.GetFiles(folder, "*.zip"))
        {
            cancel.ThrowIfCancellationRequested();
            var target = Path.Combine(folder, Path.GetFileNameWithoutExtension(inner) + ".unzipped");
            ZipFile.ExtractToDirectory(inner, target);
            if (FindPack(target, cancel, depth + 1) is { } found) return found;
        }
        return null;
    }

    /// <summary>Downloads the pack and installs it. Progress goes from 0 to 1 (or is -1 when the size is unknown).</summary>
    public static async Task DownloadAsync(Uri address, IProgress<double>? progress, CancellationToken cancel = default)
    {
        var temp = Path.Combine(Path.GetTempPath(), "NewDesk-translation.zip");
        // On a worker thread (see Net): the start of a request can wait long for Windows' proxy settings.
        await Task.Run(async () =>
        {
        using (var http = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(10) }) { Timeout = TimeSpan.FromHours(1) })
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("NewDesk");
            using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? -1;
            await using var from = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            await using var to = File.Create(temp);
            var buffer = new byte[1 << 16];
            long done = 0;
            int read;
            while ((read = await from.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
            {
                await to.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
                done += read;
                progress?.Report(total > 0 ? (double)done / total : -1);
            }
        }
        }, cancel).ConfigureAwait(false);
        try
        {
            await InstallFromZipAsync(temp, cancel).ConfigureAwait(false);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (IOException) { }
        }
    }

    /// <summary>Which models the installed pack holds (for the settings page), e.g. "Helsinki-NLP/opus-mt-he-en".</summary>
    public static IEnumerable<string> Models()
    {
        foreach (var direction in new[] { HebrewToEnglish, EnglishToHebrew })
        {
            string? model = null;
            try
            {
                var path = Path.Combine(Folder, direction, "pack.json");
                if (File.Exists(path)) model = JsonSerializer.Deserialize<PackInfo>(File.ReadAllText(path), PackInfo.Json)?.Model;
            }
            catch (JsonException) { }
            if (model is not null) yield return model;
        }
    }
}
