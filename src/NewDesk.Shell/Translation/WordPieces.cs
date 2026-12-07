using System.IO;
using System.Globalization;
using System.Text;

namespace NewDesk.Shell.Translation;

/// <summary>
/// Splits text into the word pieces a translation model knows, the way SentencePiece's "unigram" models do:
/// of all the ways to cut the text into known pieces, the one whose pieces are together the most likely.
/// The pieces and their scores come from the pack (source.tsv), so no SentencePiece library is needed.
/// </summary>
internal sealed class WordPieces
{
    /// <summary>SentencePiece's mark for "a space comes before this piece".</summary>
    public const char Space = '▁';

    private readonly Dictionary<string, float> _scores = new(StringComparer.Ordinal);
    private readonly Dictionary<string, float>.AlternateLookup<ReadOnlySpan<char>> _lookup;
    private readonly int _longest;
    private readonly float _unknownScore;

    public WordPieces(IEnumerable<string> lines)
    {
        var lowest = 0f;
        foreach (var line in lines)
        {
            var parts = line.Split('\t');
            if (parts.Length < 3 || parts[0].Length == 0) continue;
            var score = float.Parse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture);
            switch (parts[2])
            {
                case "normal":
                    _scores[parts[0]] = score;
                    lowest = Math.Min(lowest, score);
                    break;
                case "user":
                    _scores[parts[0]] = 0f;
                    break;
            }
            _longest = Math.Max(_longest, parts[0].Length);
        }
        if (_scores.Count == 0) throw new InvalidDataException("The word pieces list is empty.");
        _lookup = _scores.GetAlternateLookup<ReadOnlySpan<char>>();
        _unknownScore = lowest - 10f; // SentencePiece's own penalty for a letter it does not know
    }

    public static WordPieces Load(string path) => new(File.ReadLines(path, Encoding.UTF8));

    public bool Knows(string piece) => _scores.ContainsKey(piece);

    /// <summary>The pieces of one sentence. Letters the model does not know stay together as one unknown piece.</summary>
    public List<string> Split(string text)
    {
        var normal = string.Join(' ', text.Normalize(NormalizationForm.FormKC)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (normal.Length == 0) return [];
        var s = Space + normal.Replace(' ', Space);
        var span = s.AsSpan();
        var n = s.Length;

        var best = new float[n + 1];
        var from = new int[n + 1];
        var known = new bool[n + 1];
        Array.Fill(best, float.NegativeInfinity);
        best[0] = 0;
        for (var i = 0; i < n; i++)
        {
            if (float.IsNegativeInfinity(best[i])) continue;
            var single = false;
            for (var j = i + 1; j <= Math.Min(n, i + _longest); j++)
            {
                if (!_lookup.TryGetValue(span[i..j], out var score)) continue;
                if (j == i + 1) single = true;
                var total = best[i] + score;
                if (total > best[j]) { best[j] = total; from[j] = i; known[j] = true; }
            }
            if (!single)
            {
                var total = best[i] + _unknownScore;
                if (total > best[i + 1]) { best[i + 1] = total; from[i + 1] = i; known[i + 1] = false; }
            }
        }

        var pieces = new List<(string Piece, bool Known)>();
        for (var j = n; j > 0; j = from[j]) pieces.Add((s[from[j]..j], known[j]));
        pieces.Reverse();
        var result = new List<string>(pieces.Count);
        var lastUnknown = false;
        foreach (var (piece, isKnown) in pieces)
        {
            if (!isKnown && lastUnknown) result[^1] += piece;
            else result.Add(piece);
            lastUnknown = !isKnown;
        }
        return result;
    }
}
