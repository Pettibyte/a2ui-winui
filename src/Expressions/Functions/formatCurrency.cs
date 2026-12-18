// Format a monetary amount as locale-aware currency text.
// Example: functions.Register(PureFunctions.Basic, "formatCurrency",
//     FormatCurrencyFunction.Invoke, dynamicBooleans: [("grouping", false)]);
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Expressions;

/// <summary>
/// Pure catalog function formatting <c>value</c> with the ISO 4217 <c>currency</c>
/// symbol, the injected locale's numeric conventions, optional <c>decimals</c>
/// (default: the locale's currency fraction digits) and optional <c>grouping</c>
/// (default: true). Null, empty, unparseable or non-finite amounts return an empty
/// string; invalid arguments fail closed with a <see cref="FormatException"/>.
/// </summary>
internal static class FormatCurrencyFunction
{
    private const int MaxDecimals = 99;
    private static readonly string[] KnownArguments = ["value", "currency", "decimals", "grouping"];

    // ISO 4217 symbol table built once from installed cultures; the first culture
    // in culture order supplies each code's symbol.
    private static readonly Lazy<Dictionary<string, string>> Symbols = new(BuildSymbols);

    internal static JsonNode? Invoke(FunctionEnvironment environment, JsonObject args)
    {
        foreach (var argument in args.Select(field => field.Key))
            if (!KnownArguments.Contains(argument, StringComparer.Ordinal))
                throw new FormatException($"Unknown argument '{Protocol.Identifier.Diagnostic(argument)}'.");
        if (!args.TryGetPropertyValue("currency", out var currency) || currency is not JsonValue code ||
            !code.TryGetValue<string>(out var symbol) || !Symbols.Value.TryGetValue(symbol, out var currencySymbol))
            throw new FormatException("Expected a known ISO 4217 currency code.");
        if (!args.TryGetPropertyValue("value", out var value))
            throw new FormatException("Missing required argument 'value'.");
        var amount = Amount(value);
        if (amount is null) return string.Empty;
        var decimals = environment.Locale.NumberFormat.CurrencyDecimalDigits;
        if (args.TryGetPropertyValue("decimals", out var decimalsNode))
        {
            var digits = decimalsNode is JsonValue number && number.GetValueKind() == JsonValueKind.Number
                ? number.Deserialize<double>() : double.NaN;
            if (!double.IsInteger(digits) || digits < 0 || digits > MaxDecimals)
                throw new FormatException("Expected an integer 'decimals' between 0 and 99.");
            decimals = (int)digits;
        }
        var grouping = !args.ContainsKey("grouping") || ValidationResult.Boolean(args["grouping"]);
        var format = (NumberFormatInfo)environment.Locale.NumberFormat.Clone();
        format.CurrencySymbol = currencySymbol;
        format.CurrencyDecimalDigits = decimals;
        if (!grouping) format.CurrencyGroupSizes = [];
        return amount.Value.ToString("C", format);
    }

    // Null amounts yield no output. Strings coerce through invariant parsing so a
    // bound numeric string formats, while unparseable text, NaN and infinities do not.
    private static double? Amount(JsonNode? value)
    {
        if (value is null || value.GetValueKind() == JsonValueKind.Null) return null;
        if (value is JsonValue json && json.GetValueKind() is JsonValueKind.Number or JsonValueKind.String)
            return json.GetValueKind() == JsonValueKind.Number
                ? Finite(json.Deserialize<double>())
                : Finite(Parsed(json.GetValue<string>()));
        throw new FormatException("Expected a number or numeric string.");
    }

    private static double? Parsed(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static double? Finite(double? value) => value is { } number && double.IsFinite(number) ? number : null;

    private static Dictionary<string, string> BuildSymbols()
    {
        var symbols = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            try
            {
                var region = new RegionInfo(culture.Name);
                if (region.ISOCurrencySymbol.Length == 3) symbols.TryAdd(region.ISOCurrencySymbol, region.CurrencySymbol);
            }
            catch (CultureNotFoundException) { }
            catch (ArgumentException) { }
        }
        return symbols;
    }
}
