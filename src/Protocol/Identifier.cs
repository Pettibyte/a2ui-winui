// Shared Unicode identifier checks for component, property and expression tokens.
// Example: Identifier.Valid("submit_form").
using System.Text;

namespace A2UI.WinUI.Protocol;

internal static class Identifier
{
    internal const string XidPattern = @"^[\p{XID_Start}_][\p{XID_Continue}]*$";

    internal static bool IsXidPattern(string pattern) => pattern == XidPattern;

    internal static string Diagnostic(string id) => id.Length <= 96 && id.All(c => char.IsLetterOrDigit(c) || c is '_' or '-') ? id : "[identifier]";

    // Alternating inclusive starts and exclusive ends. BinarySearch complements the insertion index, so inside results are even.
    private static bool Contains(ReadOnlySpan<int> bounds, Rune rune)
    {
        int index = bounds.BinarySearch(rune.Value);
        return (index & 1) == 0;
    }

    internal static bool Continue(Rune rune) => Contains(Xid.Continue, rune);

    internal static bool Valid(string name)
    {
        if (name.Length == 0 || !Rune.TryGetRuneAt(name, 0, out var first) ||
            first.Value != '_' && !Contains(Xid.Start, first)) return false;
        foreach (var rune in name.EnumerateRunes()) if (!Continue(rune)) return false;
        return true;
    }
}
