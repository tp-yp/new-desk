using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;

namespace NewDesk.Shell.Translation;

/// <summary>
/// One direction of the offline translation (an Opus-MT "Marian" model in ONNX form, weights in 8 bits):
/// the encoder reads the sentence once, then the decoder writes the translation a word piece at a time,
/// always taking the likeliest next piece, and keeping what it worked out so far (its cache) between steps.
/// </summary>
internal sealed class MarianModel : ITranslationModel
{
    private readonly InferenceSession _encoder;
    private readonly InferenceSession _decoder;
    private readonly WordPieces _pieces;
    private readonly string[] _vocab;
    private readonly Dictionary<string, int> _ids;
    private readonly PackInfo _info;
    private readonly string[] _decoderOutputs;
    private readonly RunOptions _run = new();

    /// <summary>A repeated run of this many pieces is not written again (stops the model going round in circles).</summary>
    private const int NoRepeat = 4;

    public string Direction => _info.Direction;

    private MarianModel(string folder, int threads)
    {
        _info = JsonSerializer.Deserialize<PackInfo>(File.ReadAllText(Path.Combine(folder, "pack.json")), PackInfo.Json)
            ?? throw new InvalidDataException("pack.json is empty.");
        _pieces = WordPieces.Load(Path.Combine(folder, "source.tsv"));
        _vocab = File.ReadAllLines(Path.Combine(folder, "vocab.txt"), Encoding.UTF8);
        _ids = new Dictionary<string, int>(_vocab.Length, StringComparer.Ordinal);
        for (var i = 0; i < _vocab.Length; i++) _ids.TryAdd(_vocab[i], i);

        using var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = threads,
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            // No memory pool kept by ONNX Runtime: what a translation used goes back once the model is let go.
            EnableCpuMemArena = false,
        };
        _encoder = new InferenceSession(Path.Combine(folder, "encoder.onnx"), options);
        try { _decoder = new InferenceSession(Path.Combine(folder, "decoder.onnx"), options); }
        catch { _encoder.Dispose(); throw; }
        _decoderOutputs = [.. _decoder.OutputMetadata.Keys];
    }

    public static MarianModel Load(string folder, int threads) => new(folder, threads);

    /// <summary>Stops a translation that is running (from another thread).</summary>
    public void Stop() => _run.Terminate = true;

    /// <summary>Translates one sentence (or a short piece of text).</summary>
    public string TranslateSentence(string sentence)
    {
        _run.Terminate = false;
        var pieces = _pieces.Split(sentence);
        if (pieces.Count == 0) return "";
        var input = new long[pieces.Count + 1];
        for (var i = 0; i < pieces.Count; i++) input[i] = _ids.TryGetValue(pieces[i], out var id) ? id : _info.UnkTokenId;
        input[^1] = _info.EosTokenId;
        var mask = new long[input.Length];
        Array.Fill(mask, 1L);
        long[] inputShape = [1, input.Length];

        using var inputIds = OrtValue.CreateTensorValueFromMemory(input, inputShape);
        using var attention = OrtValue.CreateTensorValueFromMemory(mask, inputShape);
        using var encoded = _encoder.Run(_run, ["input_ids", "attention_mask"], [inputIds, attention], ["last_hidden_state"]);
        var hidden = encoded[0];

        // The cache: empty before the first step.
        var past = new Dictionary<string, OrtValue>(StringComparer.Ordinal);
        long[] emptyShape = [1, _info.Heads, 0, _info.HeadSize];
        foreach (var name in _decoder.InputMetadata.Keys.Where(k => k.StartsWith("past_key_values.", StringComparison.Ordinal)))
            past[name] = OrtValue.CreateTensorValueFromMemory(new float[1], emptyShape);

        var output = new List<int>();
        var tokens = new List<int> { _info.DecoderStartTokenId };
        // A translation is seldom more than twice as many pieces; a model going round in circles is cut there.
        var maxSteps = Math.Min(_info.MaxLength, input.Length * 2 + 10);
        try
        {
            for (var step = 0; step < maxSteps; step++)
            {
                var first = step == 0;
                using var current = OrtValue.CreateTensorValueFromMemory(new long[] { tokens[^1] }, [1L, 1L]);
                using var useCache = OrtValue.CreateTensorValueFromMemory(new[] { !first }, [1L]);
                var names = new List<string>();
                var values = new List<OrtValue>();
                foreach (var name in _decoder.InputMetadata.Keys)
                {
                    names.Add(name);
                    values.Add(name switch
                    {
                        "input_ids" => current,
                        "encoder_attention_mask" => attention,
                        "encoder_hidden_states" => hidden,
                        "use_cache_branch" => useCache,
                        _ when past.TryGetValue(name, out var cached) => cached,
                        _ => throw new InvalidDataException($"The translation model asks for an unknown input: {name}"),
                    });
                }

                // Not disposed as a whole: the values that become the cache live on, the rest are disposed below.
                OrtValue?[] results = [.. _decoder.Run(_run, names, values, _decoderOutputs)];
                var next = -1;
                try
                {
                    for (var i = 0; i < _decoderOutputs.Length; i++)
                    {
                        var name = _decoderOutputs[i];
                        if (name == "logits")
                        {
                            next = Pick(results[i]!, tokens);
                            continue;
                        }
                        // The encoder's part of the cache is worked out once; the decoder's part grows every step.
                        var key = name.Replace("present.", "past_key_values.", StringComparison.Ordinal);
                        if (past.ContainsKey(key) && (first || name.Contains(".decoder.", StringComparison.Ordinal)))
                        {
                            past[key].Dispose();
                            past[key] = results[i]!;
                            results[i] = null; // now owned by the cache
                        }
                    }
                }
                finally
                {
                    foreach (var value in results) value?.Dispose();
                }
                if (next < 0 || next == _info.EosTokenId) break;
                tokens.Add(next);
                output.Add(next);
            }
        }
        finally
        {
            foreach (var value in past.Values) value.Dispose();
        }
        return Words(output);
    }

    /// <summary>The likeliest next piece, never padding, and never one that repeats a run of pieces already written.</summary>
    private int Pick(OrtValue logits, List<int> tokens)
    {
        var scores = logits.GetTensorDataAsSpan<float>();
        var size = (int)logits.GetTensorTypeAndShape().Shape[^1];
        scores = scores[^size..];
        var banned = Banned(tokens);
        var best = -1;
        var bestScore = float.NegativeInfinity;
        for (var i = 0; i < size; i++)
        {
            if (i == _info.PadTokenId || scores[i] <= bestScore || banned?.Contains(i) == true) continue;
            best = i;
            bestScore = scores[i];
        }
        return best;
    }

    private static HashSet<int>? Banned(List<int> tokens)
    {
        if (tokens.Count < NoRepeat) return null;
        HashSet<int>? banned = null;
        var tail = tokens.Count - (NoRepeat - 1);
        for (var start = 0; start + NoRepeat <= tokens.Count; start++)
        {
            var same = true;
            for (var k = 0; k < NoRepeat - 1 && same; k++) same = tokens[start + k] == tokens[tail + k];
            if (same) (banned ??= []).Add(tokens[start + NoRepeat - 1]);
        }
        return banned;
    }

    private string Words(List<int> ids) =>
        WordPieces.Join(ids.Where(id => id >= 0 && id < _vocab.Length && id != _info.UnkTokenId).Select(id => _vocab[id]));

    public void Dispose()
    {
        _encoder.Dispose();
        _decoder.Dispose();
        _run.Dispose();
    }
}

/// <summary>pack.json: how the model in one direction's folder was built.</summary>
internal sealed class PackInfo
{
    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public string Direction { get; set; } = "";
    public string Model { get; set; } = "";
    public int DecoderStartTokenId { get; set; }
    public int EosTokenId { get; set; }
    public int PadTokenId { get; set; }
    public int UnkTokenId { get; set; } = 1;
    public int MaxLength { get; set; } = 512;
    public int Layers { get; set; }
    public int Heads { get; set; }
    public int HeadSize { get; set; }
    /// <summary>"marian" (Opus-MT) or "quickmt".</summary>
    public string Kind { get; set; } = "marian";
    /// <summary>SentencePiece kind of the source pieces: "unigram" or "bpe".</summary>
    public string Pieces { get; set; } = "unigram";
    public bool ByteFallback { get; set; }
}

/// <summary>One direction of the offline translation.</summary>
internal interface ITranslationModel : IDisposable
{
    string Direction { get; }
    string TranslateSentence(string sentence);
    void Stop();
}
