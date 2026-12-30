// A2UI regex operates on Unicode code points. RestrictedRegex.Matches(pattern, value) never
// forwards a peer-supplied pattern to the platform's backtracking regex engine.

namespace A2UI.WinUI.Expressions;

/// <summary>Parse and check the portable dialect, then evaluate sets of reachable positions.</summary>
internal static class RestrictedRegex
{
    internal static bool Matches(string pattern, string? value)
    {
        var expression = RegexSubset.ParseAndCheck(pattern);
        if (value == null) return false;
        var input = ToInputCodePoints(value);
        if (input.Length > RegexSubset.MaxValueCodePoints) return false;
        var starts = Enumerable.Range(0, input.Length + 1).ToHashSet();
        // The public result is Boolean search, so the root may stop at the first match.
        return new Matcher(input).Run(expression, starts, true).Count != 0;
    }

    private static int[] ToInputCodePoints(string value)
    {
        var result = new List<int>(Math.Min(value.Length, RegexSubset.MaxValueCodePoints + 1));
        for (var i = 0; i < value.Length && result.Count <= RegexSubset.MaxValueCodePoints; i++)
        {
            var c = value[i];
            if (c is >= '\ud800' and <= '\udbff' && i + 1 < value.Length &&
                value[i + 1] is >= '\udc00' and <= '\udfff')
            {
                var low = value[++i];
                result.Add(0x10000 + ((c - '\ud800') << 10) + (low - '\udc00'));
            }
            else result.Add(c);
        }
        return result.ToArray();
    }

    private sealed class Matcher(int[] input)
    {
        private int _work = RegexSubset.MaxBacktrackWork;

        private static bool IsWord(int c) =>
            c is >= '0' and <= '9' || c is >= 'a' and <= 'z' || c is >= 'A' and <= 'Z' || c == '_';

        private bool IsWordAt(int index) => index >= 0 && index < input.Length && IsWord(input[index]);

        internal HashSet<int> Run(RegexNode node, HashSet<int> positions, bool stopOnMatch = false)
        {
            if ((_work -= positions.Count + 1) < 0) throw new FormatException("REGEX_WORK_LIMIT");
            if (positions.Count == 0) return positions;
            var output = new HashSet<int>();
            switch (node.Kind)
            {
                case RegexNodeKind.Empty:
                    return positions;
                case RegexNodeKind.CharSet:
                    foreach (var position in positions)
                    {
                        if (position >= input.Length) continue;
                        var c = input[position];
                        var matches = c is >= 0xd800 and <= 0xdfff
                            ? node.MatchSurrogates
                            : node.Ranges.Any(range => c >= range.Start && c <= range.End);
                        if (matches) output.Add(position + 1);
                    }
                    return output;
                case RegexNodeKind.Group:
                    return Run(node.Child!, positions, stopOnMatch);
                case RegexNodeKind.Lookahead:
                    foreach (var position in positions)
                    {
                        var matches = Run(node.Child!, [position]).Count != 0;
                        if (matches != node.Negated) output.Add(position);
                    }
                    return output;
                case RegexNodeKind.Anchor:
                    foreach (var position in positions)
                    {
                        var matches = node.Anchor switch
                        {
                            RegexAnchorKind.Start => position == 0,
                            RegexAnchorKind.End => position == input.Length,
                            RegexAnchorKind.WordBoundary => IsWordAt(position - 1) != IsWordAt(position),
                            RegexAnchorKind.NotWordBoundary => IsWordAt(position - 1) == IsWordAt(position),
                            _ => false,
                        };
                        if (matches) output.Add(position);
                    }
                    return output;
                case RegexNodeKind.Concat:
                    foreach (var item in node.Items)
                    {
                        positions = Run(item, positions);
                        if (positions.Count == 0) break;
                    }
                    return positions;
                case RegexNodeKind.Alt:
                    foreach (var branch in node.Items)
                    {
                        output.UnionWith(Run(branch, positions, stopOnMatch));
                        if (stopOnMatch && output.Count != 0) return output;
                    }
                    return output;
                case RegexNodeKind.Repeat:
                    return RunRepeat(node, positions, stopOnMatch);
                default:
                    return output;
            }
        }

        private HashSet<int> RunRepeat(RegexNode node, HashSet<int> positions, bool stopOnMatch)
        {
            var current = new HashSet<int>(positions);
            var output = node.Min == 0 ? new HashSet<int>(current) : new HashSet<int>();
            var max = node.Max;
            for (var n = 1; max is null || n <= max; n++)
            {
                // A non-nullable unbounded body cannot make more useful progress than the input length.
                if (max is null && n > input.Length + 1) break;
                var next = Run(node.Child!, current);
                if (next.Count == 0) break;
                if (n >= node.Min) output.UnionWith(next);
                // Only the root requests a Boolean match. Do not compute further
                // endpoints once a qualifying repetition is already known to match.
                if (stopOnMatch && output.Count != 0) return output;
                if (next.SetEquals(current))
                {
                    // A zero-width body reaches a fixed point. It can satisfy any remaining minimum.
                    if (max is null || max >= node.Min) output.UnionWith(current);
                    break;
                }
                current = next;
            }
            return output;
        }
    }
}
