// Purpose: pure Basic catalog function that formats a DynamicNumber with locale
// grouping separators and fraction precision (Phase 2 card formatNumber).
// Usage example (isolated test registry; production registration waits for integration):
//   functions.Register(catalog, "formatNumber", FormatNumber.Handle,
//       dynamicBooleans: [("grouping", false)]);
// The DynamicBoolean declaration is required: it coerces a resolved validation
// object into the boolean this handler receives. Omitted optional arguments stay
// absent, so grouping defaults to true and omitted decimals uses at most
// three fractional digits. A missing value argument throws; a resolved null or
// unparseable value returns an empty string.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Expressions;

internal static class FormatNumber
{
    // Intl.NumberFormat rejects fraction counts outside 0..100 with a range error.
    internal const int MaxFractionDigits = 100;

    // Math.Round caps rounding digits for double. Beyond this the format
    // specifier already rounds the exact stored value, and an exact tie would
    // need a binary fraction with more decimal digits than any model carries.
    private const int RoundableFractionDigits = 15;

    internal static JsonNode? Handle(FunctionEnvironment environment, JsonObject args)
    {
        if (!args.TryGetPropertyValue("value", out JsonNode? value))
            throw new FormatException("formatNumber requires a value argument.");
        if (!TryNumber(value, out double number))
            return string.Empty;
        int? places = null;
        if (args.TryGetPropertyValue("decimals", out JsonNode? decimals))
        {
            if (decimals is not JsonValue literal || literal.GetValueKind() != JsonValueKind.Number)
                throw new FormatException("formatNumber decimals must be a whole number from 0 to 100.");
            double requested = literal.Deserialize<double>();
            if (requested < 0 || requested > MaxFractionDigits || requested != Math.Floor(requested))
                throw new FormatException("formatNumber decimals must be a whole number from 0 to 100.");
            places = (int)requested;
        }
        var grouping = true;
        if (args.TryGetPropertyValue("grouping", out JsonNode? flag))
        {
            if (flag is not JsonValue literal || !literal.TryGetValue(out grouping))
                throw new FormatException("formatNumber grouping must be a boolean.");
        }
        var culture = environment.Locale;
        const int defaultPrecision = 3;
        int digits = places ?? defaultPrecision;
        if (digits <= RoundableFractionDigits)
            number = Math.Round(number, digits, MidpointRounding.AwayFromZero);
        var text = number.ToString((grouping ? "N" : "F") + digits.ToString(CultureInfo.InvariantCulture), culture);
        if (places != null) return text;

        // Trim only the fractional part, preserving locale-specific negative suffixes.
        var separator = culture.NumberFormat.NumberDecimalSeparator;
        int point = text.LastIndexOf(separator, StringComparison.Ordinal);
        if (point < 0) return text;
        int start = point + separator.Length;
        int end = start + digits;
        int keep = end;
        while (keep > start && text[keep - 1] == '0') keep--;
        if (keep == start) keep = point;
        return text.Remove(keep, end - keep);
    }

    // Mirrors the reference engine: JSON numbers and plain decimal strings are
    // accepted, booleans coerce to 1 and 0, and null, unset paths or any other
    // kind yield an empty string. Bound strings use invariant syntax, so hex,
    // underscore groups, grouped separators and non-ASCII digits never parse.
    private static bool TryNumber(JsonNode? value, out double number)
    {
        switch (value?.GetValueKind())
        {
            case JsonValueKind.Number:
                // Deserialize accepts every numeric node shape (int, long, double)
                // a producer may hand over, not only the double parsed from text.
                number = value.Deserialize<double>();
                return double.IsFinite(number);
            case JsonValueKind.True:
                number = 1;
                return true;
            case JsonValueKind.False:
                number = 0;
                return true;
            case JsonValueKind.String:
                return double.TryParse(value.GetValue<string>(), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
            default:
                number = 0;
                return false;
        }
    }

}
