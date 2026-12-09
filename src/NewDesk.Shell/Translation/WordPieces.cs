using System.Globalization;
using System.IO;
using System.Text;

namespace NewDesk.Shell.Translation;

/// <summary>
/// Splits text into the word pieces a translation model knows, the way SentencePiece does, for both of its kinds:
/// "unigram" (of all the ways to cut the text into known pieces, the likeliest) and "bpe" (join neighbouring pieces,
/// best-scored pair first). Letters a model has no piece for become their UTF-8 bytes (&lt;0xE2&gt;...) when the model
/// has byte pieces, else one unknown piece. The pieces come from the pack (source.tsv): no SentencePiece library.
/// </summary>
internal sealed class WordPieces
{
    /// <summary>SentencePiece's mark for "a space comes before this piece".</summary>
    public const char Space = '▁';

    private readonly Dictionary<string, float> _scores = new(StringComparer.Ordinal);
    private readonly Dictionary<string, float>.AlternateLookup<ReadOnlySpan<char>> _lookup;
    private readonly HashSet<string> _bytes = new(StringComparer.Ordinal);
    private readonly int _longest;
    private readonly float _unknownScore;
    private readonly bool _bpe;
    private readonly bool _byteFallback;

    public WordPieces(IEnumerable<string> lines, bool bpe = false, bool byteFallback = false)
    {
        _bpe = bpe;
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
                case "byte":
                    _bytes.Add(parts[0]);
                    break;
            }
            _longest = Math.Max(_longest, parts[0].Length);
        }
        if (_scores.Count == 0) throw new InvalidDataException("The word pieces list is empty.");
        _byteFallback = byteFallback && _bytes.Count >= 256;
        _lookup = _scores.GetAlternateLookup<ReadOnlySpan<char>>();
        _unknownScore = lowest - 10f; // SentencePiece's own penalty for a letter it does not know
    }

    public static WordPieces Load(string path, bool bpe = false, bool byteFallback = false) =>
        new(File.ReadLines(path, Encoding.UTF8), bpe, byteFallback);

    public bool Knows(string piece) => _scores.ContainsKey(piece);

    /// <summary>The pieces of one sentence.</summary>
    public List<string> Split(string text)
    {
        var normal = string.Join(' ', text.Normalize(NormalizationForm.FormKC)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (normal.Length == 0) return [];
        var s = Space + normal.Replace(' ', Space);
        var pieces = _bpe ? SplitBpe(s) : SplitUnigram(s);

        // Pieces the model does not know: bytes, or one unknown piece for each run of them.
        var result = new List<string>(pieces.Count);
        var lastUnknown = false;
        foreach (var (piece, known) in pieces)
        {
            if (known)
            {
                result.Add(piece);
                lastUnknown = false;
            }
            else if (_byteFallback)
            {
                foreach (var b in Encoding.UTF8.GetBytes(piece)) result.Add($"<0x{b:X2}>");
            }
            else
            {
                if (lastUnknown) result[^1] += piece;
                else result.Add(piece);
                lastUnknown = true;
            }
        }
        return result;
    }

    private List<(string Piece, bool Known)> SplitUnigram(string s)
    {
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
                // A letter outside the model's pieces (one text element: a surrogate pair stays whole).
                var step = char.IsHighSurrogate(s[i]) && i + 1 < n ? 2 : 1;
                var total = best[i] + _unknownScore;
                if (total > best[i + step]) { best[i + step] = total; from[i + step] = i; known[i + step] = false; }
            }
        }
        var pieces = new List<(string, bool)>();
        for (var j = n; j > 0; j = from[j]) pieces.Add((s[from[j]..j], known[j]));
        pieces.Reverse();
        return pieces;
    }

    private List<(string Piece, bool Known)> SplitBpe(string s)
    {
        // Start from single letters (a surrogate pair is one), then join the best-scored known pair until none is left.
        var symbols = new List<string>();
        for (var i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length) { symbols.Add(s.Substring(i, 2)); i++; }
            else symbols.Add(s[i].ToString());
        }
        while (symbols.Count > 1)
        {
            var bestAt = -1;
            var bestScore = float.NegativeInfinity;
            for (var i = 0; i + 1 < symbols.Count; i++)
            {
                if (_scores.TryGetValue(symbols[i] + symbols[i + 1], out var score) && score > bestScore)
                {
                    bestScore = score;
                    bestAt = i;
                }
            }
            if (bestAt < 0) break;
            symbols[bestAt] += symbols[bestAt + 1];
            symbols.RemoveAt(bestAt + 1);
        }
        return [.. symbols.Select(p => (p, _scores.ContainsKey(p)))];
    }

    /// <summary>The text of output pieces: byte pieces put back together into letters, the space marks made spaces.</summary>
    public static string Join(IEnumerable<string> pieces)
    {
        var text = new StringBuilder();
        var bytes = new List<byte>();
        void FlushBytes()
        {
            if (bytes.Count == 0) return;
            text.Append(Encoding.UTF8.GetString([.. bytes]));
            bytes.Clear();
        }
        foreach (var piece in pieces)
        {
            if (piece.Length == 6 && piece.StartsWith("<0x", StringComparison.Ordinal) && piece[5] == '>'
                && byte.TryParse(piece.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                bytes.Add(b);
                continue;
            }
            FlushBytes();
            if (piece.Length > 1 && piece[0] == '<' && piece[^1] == '>') continue; // </s>, <pad>, <unk> and the like
            text.Append(piece);
        }
        FlushBytes();
        return text.Replace(Space, ' ').ToString().Trim();
    }
}
