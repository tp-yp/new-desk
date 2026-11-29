namespace NewDesk.Core;

/// <summary>
/// Text typed with the wrong keyboard language, read back as the keys that were pressed: "שדג"
/// typed on the Hebrew layout is "asd" on the English one, and "akuo" typed on the English layout is
/// "שלום". The maps are the standard Windows US and Hebrew (SI-1452) layouts, key by key.
/// </summary>
public static class KeyboardLayouts
{
    // Same key, same position in both strings: US QWERTY on top, standard Hebrew below.
    private const string English = "qwertyuiop[]asdfghjkl;'zxcvbnm,./`";
    private const string Hebrew = "/'קראטוןםפ][שדגכעיחלךף,זסבהנמצתץ.;";

    private static readonly Dictionary<char, char> ToHebrew = Pairs(English, Hebrew);
    private static readonly Dictionary<char, char> ToEnglish = Pairs(Hebrew, English);

    private static Dictionary<char, char> Pairs(string from, string to)
    {
        var map = new Dictionary<char, char>();
        for (var i = 0; i < from.Length; i++)
        {
            map[from[i]] = to[i];
            if (char.IsLetter(from[i])) map[char.ToUpperInvariant(from[i])] = to[i];
        }
        return map;
    }

    private static bool IsHebrewLetter(char c) => c is >= 'א' and <= 'ת';

    private static bool IsLatinLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    /// <summary>
    /// The same keys read on the other layout, or null when that gives nothing different to search for.
    /// The direction follows the letters: Hebrew letters were meant as English and the other way round.
    /// Text that mixes both scripts was typed on purpose, so it is left alone.
    /// </summary>
    public static string? OtherLayout(string text)
    {
        var hebrew = text.Any(IsHebrewLetter);
        var latin = text.Any(IsLatinLetter);
        if (hebrew == latin) return null;

        var map = hebrew ? ToEnglish : ToHebrew;
        var result = new char[text.Length];
        for (var i = 0; i < text.Length; i++)
            result[i] = map.TryGetValue(text[i], out var other) ? other : text[i];
        var converted = new string(result).Trim();
        return converted.Length == 0 || converted == text.Trim() ? null : converted;
    }
}
