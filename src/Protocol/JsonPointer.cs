// Append raw segments exactly once: JsonPointer.Components.Append(index).Append("id").Value.
namespace A2UI.WinUI.Protocol;

/// <summary>RFC 6901 pointer. Existing encoded pointers and raw segments are distinct inputs.</summary>
internal readonly record struct JsonPointer
{
    private readonly string? _encoded;
    internal JsonPointer(string encoded) => _encoded = encoded.Length == 0 ? null : encoded;
    internal string Value => _encoded ?? "";
    internal static JsonPointer Root => default;
    internal static JsonPointer Components => new("/components");

    internal JsonPointer Append(string segment) => new(Value + "/" + Escape(segment));
    internal JsonPointer Append(int index) => Append(index.ToString(System.Globalization.CultureInfo.InvariantCulture));
    internal static string Escape(string segment) => segment.Replace("~", "~0").Replace("/", "~1");
    internal static string Unescape(string segment) => segment.Replace("~1", "/").Replace("~0", "~");

    private const int MaxSegments = 64;
    internal static bool IsValid(string path)
    {
        if (path.Length != 0 && path[0] != '/') return false;
        var depth = 0;
        for (var i = 0; i < path.Length; i++)
        {
            if (path[i] == '/' && ++depth > MaxSegments) return false;
            if (path[i] == '~' && (++i == path.Length || path[i] is not ('0' or '1'))) return false;
        }
        return true;
    }
}
