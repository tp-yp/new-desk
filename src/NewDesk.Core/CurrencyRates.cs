using System.Globalization;
using System.Text.Json;

namespace NewDesk.Core;

/// <summary>One currency's rate: how many shekels one unit of it costs, and its change since the day before (percent).</summary>
public sealed record CurrencyRate(string Code, double Shekels, double? ChangePercent);

/// <summary>
/// Reads exchange rates against the shekel. The Bank of Israel's representative rates come first (its public
/// list, no key needed); when that can't be read, an open list of rates against the dollar is used instead.
/// </summary>
public static class CurrencyRates
{
    public const string BankOfIsraelUrl = "https://boi.org.il/PublicApi/GetExchangeRates?asJson=true";

    public const string FallbackUrl = "https://open.er-api.com/v6/latest/USD";

    /// <summary>The currencies the large widget shows, in this order (the small one shows the dollar only).</summary>
    public static readonly string[] Common = ["USD", "EUR", "GBP", "CHF", "JPY", "CAD", "AUD"];

    /// <summary>
    /// The Bank of Israel's list: {"exchangeRates":[{"key":"USD","currentExchangeRate":3.6,"currentChange":-0.2,"unit":1,…}]}.
    /// A rate given per several units (the yen, per 100) is turned into the rate of one. Empty when it is not that list.
    /// </summary>
    public static List<CurrencyRate> ParseBankOfIsrael(string json)
    {
        var result = new List<CurrencyRate>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && TryGet(root, "exchangeRates", out var list)) root = list;
            if (root.ValueKind != JsonValueKind.Array) return result;
            foreach (var entry in root.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                if (!TryGet(entry, "key", out var key) || key.ValueKind != JsonValueKind.String) continue;
                if (!TryGet(entry, "currentExchangeRate", out var rateValue) || Number(rateValue) is not { } rate || rate <= 0) continue;
                var unit = TryGet(entry, "unit", out var unitValue) && Number(unitValue) is { } u && u > 0 ? u : 1;
                double? change = TryGet(entry, "currentChange", out var changeValue) ? Number(changeValue) : null;
                result.Add(new CurrencyRate(key.GetString()!.ToUpperInvariant(), rate / unit, change));
            }
        }
        catch (JsonException) { }
        return result;
    }

    /// <summary>An open list against the dollar: {"result":"success","rates":{"USD":1,"ILS":3.6,"EUR":0.9,…}}, turned into shekels.</summary>
    public static List<CurrencyRate> ParseAgainstDollar(string json)
    {
        var result = new List<CurrencyRate>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!TryGet(doc.RootElement, "rates", out var rates) || rates.ValueKind != JsonValueKind.Object) return result;
            if (!TryGet(rates, "ILS", out var ilsValue) || Number(ilsValue) is not { } ils || ils <= 0) return result;
            foreach (var code in Common)
                if (TryGet(rates, code, out var value) && Number(value) is { } perDollar && perDollar > 0)
                    result.Add(new CurrencyRate(code, ils / perDollar, null));
        }
        catch (JsonException) { }
        return result;
    }

    /// <summary>The common currencies of a list, in the widget's order.</summary>
    public static List<CurrencyRate> CommonOf(IEnumerable<CurrencyRate> rates)
    {
        var byCode = rates.GroupBy(r => r.Code).ToDictionary(g => g.Key, g => g.First());
        return Common.Where(byCode.ContainsKey).Select(c => byCode[c]).ToList();
    }

    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        if (element.ValueKind != JsonValueKind.Object) return false;
        foreach (var property in element.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        return false;
    }

    private static double? Number(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => value.GetDouble(),
        JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        _ => null,
    };
}
