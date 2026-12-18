// Shared Unicode identifier checks for component, property and expression tokens.
// Example: Identifier.Valid("submit_form").
using System.Globalization;
using System.Text;

namespace A2UI.WinUI.Protocol;

internal static class Identifier
{
    internal static string Diagnostic(string id) => id.Length <= 96 && id.All(c => char.IsLetterOrDigit(c) || c is '_' or '-') ? id : "[identifier]";

    internal static bool Continue(Rune rune) => Rune.IsLetterOrDigit(rune) || rune.Value == 0xb7 ||
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.ConnectorPunctuation or UnicodeCategory.LetterNumber;

    internal static bool Valid(string name)
    {
        if (name.Length == 0 || !Rune.TryGetRuneAt(name, 0, out var first) ||
            !(first.Value == '_' || Rune.IsLetter(first) || Rune.GetUnicodeCategory(first) == UnicodeCategory.LetterNumber)) return false;
        foreach (var rune in name.EnumerateRunes()) if (!Continue(rune)) return false;
        return true;
    }
}
