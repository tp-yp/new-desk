using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;

namespace NewDesk.Shell.Translation;

/// <summary>
/// One direction of the offline translation with a QuickMT model (8 encoder layers, 2 decoder layers; built by
/// tools/translation/quickmt_pack.py). The encoder reads the sentence once and hands over the keys and values the
/// decoder looks at; the decoder then writes the translation a piece at a time, keeping its own cache between steps.
/// </summary>
internal sealed class QuickModel : ITranslationModel
{
    private readonly InferenceSession _encoder;
    private readonly InferenceSession _decoder;
    private readonly WordPieces _pieces;
    private readonly string[] _vocab;
    private readonly Dictionary<string, int> _sourceIds;
    private readonly PackInfo _info;
    private readonly string[] _crossNames;
    private readonly string[] _pastNames;
    private readonly string[] _decoderOutputs;
    private readonly RunOptions _run = new();

    private const int NoRepeat = 4;

    public string Direction => _info.Direction;

    private QuickModel(string folder, PackInfo info, int threads)
    {
        _info = info;
        _pieces = WordPieces.Load(Path.Combine(folder, "source.tsv"), info.Pieces == "bpe", info.ByteFallback);
        _vocab = File.ReadAllLines(Path.Combine(folder, "vocab.txt"), Encoding.UTF8);
        var sourceVocab = File.ReadAllLines(Path.Combine(folder, "source-vocab.txt"), Encoding.UTF8);
        _sourceIds = new Dictionary<string, int>(sourceVocab.Length, StringComparer.Ordinal);
        for (var i = 0; i < sourceVocab.Length; i++) _sourceIds.TryAdd(sourceVocab[i], i);

        using var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = threads,
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            EnableCpuMemArena = false,
        };
        _encoder = new InferenceSession(Path.Combine(folder, "encoder.onnx"), options);
        try { _decoder = new InferenceSession(Path.Combine(folder, "decoder.onnx"), options); }
        catch { _encoder.Dispose(); throw; }
        _crossNames = [.. _encoder.OutputMetadata.Keys];
        _pastNames = [.. _decoder.InputMetadata.Keys.Where(k => k.StartsWith("past.", StringComparison.Ordinal))];
        _decoderOutputs = [.. _decoder.OutputMetadata.Keys];
    }

    public static QuickModel Load(string folder, PackInfo info, int threads) => new(folder, info, threads);

    public void Stop() => _run.Terminate = true;

    public string TranslateSentence(string sentence)
    {
        _run.Terminate = false;
        var pieces = _pieces.Split(sentence);
        if (pieces.Count == 0) return "";
        // Long input is cut to what the model was trained on.
        if (pieces.Count > _info.MaxLength) pieces = pieces[.._info.MaxLength];
        var input = pieces.Select(p => (long)(_sourceIds.TryGetValue(p, out var id) ? id : _info.UnkTokenId)).ToArray();

        using var inputIds = OrtValue.CreateTensorValueFromMemory(input, [1L, input.Length]);
        using var cross = _encoder.Run(_run, ["input_ids"], [inputIds], _crossNames);
        var crossByName = new Dictionary<string, OrtValue>(StringComparer.Ordinal);
        for (var i = 0; i < _crossNames.Length; i++) crossByName[_crossNames[i]] = cross[i];

        var past = new Dictionary<string, OrtValue>(StringComparer.Ordinal);
        long[] emptyShape = [1, _info.Heads, 0, _info.HeadSize];
        foreach (var name in _pastNames) past[name] = OrtValue.CreateTensorValueFromMemory(new float[1], emptyShape);

        var tokens = new List<int> { _info.DecoderStartTokenId };
        var output = new List<int>();
        var maxSteps = Math.Min(_info.MaxLength, input.Length * 2 + 10);
        try
        {
            for (var step = 0; step < maxSteps; step++)
            {
                using var token = OrtValue.CreateTensorValueFromMemory(new long[] { tokens[^1] }, [1L, 1L]);
                using var position = OrtValue.CreateTensorValueFromMemory(new long[] { step }, [1L]);
                var names = new List<string>();
                var values = new List<OrtValue>();
                foreach (var name in _decoder.InputMetadata.Keys)
                {
                    names.Add(name);
                    values.Add(name switch
                    {
                        "token" => token,
                        "step" => position,
                        _ when past.TryGetValue(name, out var cached) => cached,
                        _ when crossByName.TryGetValue(name, out var c) => c,
                        _ => throw new InvalidDataException($"The translation model asks for an unknown input: {name}"),
                    });
                }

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
                        var key = name.Replace("present.", "past.", StringComparison.Ordinal);
                        if (!past.ContainsKey(key)) continue;
                        past[key].Dispose();
                        past[key] = results[i]!;
                        results[i] = null;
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
        return WordPieces.Join(output.Where(id => id >= 0 && id < _vocab.Length && id != _info.UnkTokenId).Select(id => _vocab[id]));
    }

    private int Pick(OrtValue logits, List<int> tokens)
    {
        var scores = logits.GetTensorDataAsSpan<float>();
        var size = (int)logits.GetTensorTypeAndShape().Shape[^1];
        scores = scores[^size..];
        HashSet<int>? banned = null;
        if (tokens.Count >= NoRepeat)
        {
            var tail = tokens.Count - (NoRepeat - 1);
            for (var start = 0; start + NoRepeat <= tokens.Count; start++)
            {
                var same = true;
                for (var k = 0; k < NoRepeat - 1 && same; k++) same = tokens[start + k] == tokens[tail + k];
                if (same) (banned ??= []).Add(tokens[start + NoRepeat - 1]);
            }
        }
        var best = -1;
        var bestScore = float.NegativeInfinity;
        for (var i = 0; i < size; i++)
        {
            if (i == _info.PadTokenId || i == _info.UnkTokenId || i == _info.DecoderStartTokenId || scores[i] <= bestScore || banned?.Contains(i) == true) continue;
            best = i;
            bestScore = scores[i];
        }
        return best;
    }

    public void Dispose()
    {
        _encoder.Dispose();
        _decoder.Dispose();
        _run.Dispose();
    }
}
