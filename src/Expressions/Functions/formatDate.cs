// Pure A2UI 1.0 function formatDate for the Basic catalog. Formats an ISO 8601 timestamp
// (string or Unix epoch milliseconds) with a Unicode TR35 pattern, or the "ISO" sentinel
// for a normalized UTC result. The pinned cases require offset-faithful rendering, so the
// injected Locale only selects month, weekday and AM/PM names; the injected time zone and
// clock never rewrite the written wall-clock fields.
// Example (isolated registration, no production wiring):
//   var functions = new PureFunctions(new FunctionEnvironment(culture, TimeZoneInfo.Utc, TimeProvider.System));
//   functions.Register(PureFunctions.Basic, "formatDate", FormatDateCard.Handler);
//   new Evaluation(model, scope, PureFunctions.Basic, functions).Resolve(call);
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Expressions;

internal static class FormatDateCard
{
    // ISO 8601 date with optional time, fractional seconds and offset. An omitted offset is
    // read as written (as UTC), never as host-local time. A written offset is kept as written.
    private static readonly string[] Formats =
    [
        "yyyy-MM-dd", "yyyy-MM-dd'T'HH:mmK", "yyyy-MM-dd'T'HH:mm:ssK",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
    ];

    internal static JsonNode? Handler(FunctionEnvironment environment, JsonObject args)
    {
        if (args["format"] is not JsonValue format || !format.TryGetValue<string>(out var pattern))
            throw new FormatException("Expected a format pattern string.");
        if (!TryParseMoment(args["value"], out var moment)) return string.Empty;
        if (pattern.Equals("ISO", StringComparison.OrdinalIgnoreCase))
            return moment.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture) + "Z";
        return ApplyPattern(pattern, moment, environment.Locale);
    }

    // Returns false for missing, unsupported or unrepresentable values, including calendar
    // dates that do not exist, so the caller yields an empty string instead of rolling over.
    private static bool TryParseMoment(JsonNode? value, out DateTimeOffset moment)
    {
        moment = default;
        if (value is not JsonValue json) return false;
        if (json.GetValueKind() == JsonValueKind.Number)
        {
            var epoch = json.Deserialize<double>();
            if (!double.IsFinite(epoch) || epoch < DateTimeOffset.MinValue.ToUnixTimeMilliseconds() ||
                epoch > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()) return false;
            moment = DateTimeOffset.FromUnixTimeMilliseconds((long)epoch);
            return true;
        }
        if (!json.TryGetValue<string>(out var stamp) || stamp.Length is < 10 or > 33) return false;
        if (stamp[10..] is { Length: >= 3 } time && time[^3] is '+' or '-') stamp += ":00";
        return DateTimeOffset.TryParseExact(stamp.Replace('t', 'T'), Formats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out moment);
    }

    private static string ApplyPattern(string pattern, DateTimeOffset moment, CultureInfo locale)
    {
        var output = new StringBuilder(pattern.Length);
        for (var index = 0; index < pattern.Length;)
        {
            var end = index;
            while (end < pattern.Length && pattern[end] == pattern[index]) end++;
            var run = end - index;
            switch (pattern[index])
            {
                case 'y':
                    output.Append(run == 1 ? pattern[index..end]
                        : run == 2 ? (moment.Year % 100).ToString("D2", CultureInfo.InvariantCulture)
                        : moment.Year.ToString("D4", CultureInfo.InvariantCulture));
                    break;
                case 'M':
                    output.Append(run switch
                    {
                        1 => moment.Month.ToString(CultureInfo.InvariantCulture),
                        2 => moment.Month.ToString("D2", CultureInfo.InvariantCulture),
                        3 => moment.ToString("MMM", locale),
                        _ => moment.ToString("MMMM", locale),
                    });
                    break;
                case 'd':
                    output.Append(run == 1 ? moment.Day.ToString(CultureInfo.InvariantCulture)
                        : moment.Day.ToString("D2", CultureInfo.InvariantCulture));
                    break;
                case 'E':
                    output.Append(moment.ToString(run == 1 ? "ddd" : "dddd", locale));
                    break;
                case 'h':
                {
                    var hour = moment.Hour % 12;
                    if (hour == 0) hour = 12;
                    output.Append(hour.ToString(run == 1 ? null : "D2", CultureInfo.InvariantCulture));
                    break;
                }
                case 'H':
                    output.Append(moment.Hour.ToString(run == 1 ? null : "D2", CultureInfo.InvariantCulture));
                    break;
                case 'm':
                    output.Append(moment.Minute.ToString("D2", CultureInfo.InvariantCulture));
                    break;
                case 's':
                    output.Append(moment.Second.ToString("D2", CultureInfo.InvariantCulture));
                    break;
                case 'a':
                    output.Append(moment.ToString("tt", locale));
                    break;
                default:
                    output.Append(pattern, index, run);
                    break;
            }
            index = end;
        }
        return output.ToString();
    }
}