// Basic catalog pluralize: prefer an exact form, then the locale category, then other.
// Example: PluralizeFunction.Register(functions, PureFunctions.Basic); then Evaluation.Resolve(call).
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Expressions;

/// <summary>
/// Chooses among the zero, one, two, few, many and other branches for a numeric count and
/// always falls back to the required other branch. The category comes from the injected locale,
/// so a host controls it without the renderer reading thread or system culture. An explicit
/// zero, one or two for the exact count takes precedence, even when the locale uses another category.
/// Only string branches are used. A branch that resolved to any other JSON kind is treated as
/// absent, because the catalog types every branch as DynamicString and no DynamicBoolean applies.
/// </summary>
internal static class PluralizeFunction
{
    internal const string Name = "pluralize";
    private const string Other = "other";
    private static readonly string[] Categories = ["zero", "one", "two", "few", "many", Other];
    private static readonly string[] Known = ["value", .. Categories];

    internal static void Register(PureFunctions functions, string catalog) =>
        functions.Register(catalog, Name, Handle);

    internal static JsonNode? Handle(FunctionEnvironment environment, JsonObject args)
    {
        foreach (var argument in args)
            if (!Known.Contains(argument.Key))
                throw new FormatException($"Unknown '{Protocol.Identifier.Diagnostic(argument.Key)}' {Name} argument.");
        if (!args.ContainsKey("value")) throw new FormatException($"{Name} requires a 'value' count.");
        var other = Branch(args, Other) ?? throw new FormatException($"{Name} requires an '{Other}' fallback.");
        var value = args["value"];
        var number = value?.GetValueKind() switch
        {
            JsonValueKind.Number => value.Deserialize<double>(),
            JsonValueKind.String => Parse(value.GetValue<string>(), environment.Locale),
            _ => double.NaN,
        };
        if (!double.IsFinite(number)) return other;
        var exact = number switch
        {
            0 => Branch(args, "zero"),
            1 => Branch(args, "one"),
            2 => Branch(args, "two"),
            _ => null,
        };
        return exact ?? Branch(args, Cardinal(environment.Locale, number)) ?? other;
    }

    private static string? Branch(JsonObject args, string category) =>
        args[category] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static double Parse(string text, CultureInfo locale)
    {
        if (double.TryParse(text, NumberStyles.Float, locale, out var number)) return number;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number) ? number : double.NaN;
    }

    // Windows ships ICU. Use its CLDR data rather than maintaining a partial language table.
    private static string Cardinal(CultureInfo locale, double number)
    {
        int status = 0;
        var rules = uplrules_open(locale.Name.Length == 0 ? "en" : locale.Name, ref status);
        if (rules == IntPtr.Zero) throw new FormatException("Plural rules unavailable.");
        try
        {
            // The longest CLDR keyword is "other". Negative ICU status codes are warnings.
            var keyword = new char[8];
            int length = uplrules_select(rules, number, keyword, keyword.Length, ref status);
            if (status > 0 || length <= 0 || length >= keyword.Length)
                throw new FormatException("Invalid plural category.");
            return new string(keyword, 0, length);
        }
        finally { uplrules_close(rules); }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("icu.dll", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr uplrules_open([MarshalAs(UnmanagedType.LPUTF8Str)] string locale, ref int status);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("icu.dll", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private static extern int uplrules_select(IntPtr rules, double value, [Out] char[] result, int capacity, ref int status);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("icu.dll", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern void uplrules_close(IntPtr rules);
}
