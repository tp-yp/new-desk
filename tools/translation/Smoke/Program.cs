using System.Diagnostics;
using System.Text;
using NewDesk.Shell.Translation;

// Usage: TranslationSmoke <pack-folder-or-zip> [check-pieces.json]
Console.OutputEncoding = Encoding.UTF8;
var pack = args[0];
if (pack.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
{
    OfflineTranslator.Folder = Path.Combine(Path.GetTempPath(), "nd-translation-smoke");
    await OfflineTranslator.InstallFromZipAsync(pack);
}
else OfflineTranslator.Folder = pack;
if (!OfflineTranslator.IsInstalled) throw new InvalidOperationException("pack not installed");

// The word pieces must match SentencePiece's own (the file is written by the Python check).
if (args.Length > 1)
{
    var checks = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string[]>>>(File.ReadAllText(args[1]))!;
    foreach (var (direction, cases) in checks)
    {
        var info = System.Text.Json.JsonSerializer.Deserialize<PackInfo>(File.ReadAllText(Path.Combine(OfflineTranslator.Folder, direction, "pack.json")), PackInfo.Json)!;
        var pieces = WordPieces.Load(Path.Combine(OfflineTranslator.Folder, direction, "source.tsv"), info.Pieces == "bpe", info.ByteFallback);
        foreach (var (text, expected) in cases)
        {
            var got = pieces.Split(text);
            if (!got.SequenceEqual(expected))
                throw new InvalidOperationException($"{direction}: pieces differ for '{text}':\n  ours: {string.Join(" | ", got)}\n  spm:  {string.Join(" | ", expected)}");
        }
        Console.WriteLine($"{direction}: word pieces match SentencePiece on {cases.Count} samples");
    }
}

Console.WriteLine($"Memory before loading a model: {Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024)} MB");
string[] samples =
[
    "שלום, מה שלומך היום?",
    "הספר נמצא על השולחן בבית הכנסת.\nאני הולך ללמוד גמרא עם החברותא שלי בערב.",
    "Hello, how are you today?",
    "The quick brown fox jumps over the lazy dog. This is a test of offline translation.",
    "Please save the file before closing\nthe window, otherwise your changes will be lost.",
];
foreach (var text in samples)
{
    var clock = Stopwatch.StartNew();
    var (translated, direction) = await OfflineTranslator.TranslateAsync(text);
    Console.WriteLine($"[{direction}, {clock.ElapsedMilliseconds} ms] {text.Replace('\n', ' ')}\n  => {translated}");
    if (translated.Length == 0) throw new InvalidOperationException("empty translation");
}
Console.WriteLine($"Memory after translating: {Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024)} MB");
OfflineTranslator.Unload();
GC.Collect();
GC.WaitForPendingFinalizers();
await Task.Delay(1000);
Console.WriteLine($"Memory after unloading: {Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024)} MB");
