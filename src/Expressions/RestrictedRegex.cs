// A2UI regex operates on Unicode scalars. RestrictedRegex.Matches(pattern, value) never
// forwards a peer-supplied pattern to the platform's backtracking regex engine.
using System.Text;

namespace A2UI.WinUI.Expressions;

/// <summary>Parse the portable dialect, check quantifier safety, then evaluate sets of reachable positions.</summary>
internal sealed class RestrictedRegex(int[] source)
{
    private const int MaxPattern = 256;
    private const int MaxValue = 4096;
    private const int MaxQuantifierBound = 65_535;
    private const int MaxWork = 4 * MaxValue * MaxValue;
    private int _cursor;
    private int Current => _cursor < source.Length ? source[_cursor] : -1;
    private static FormatException Unsupported() => new("UNSUPPORTED_SYNTAX");
    private bool Take(int c)
    {
        if (Current != c) return false;
        _cursor++;
        return true;
    }
    private int Next() => Current < 0 ? throw Unsupported() : source[_cursor++];

    internal static bool Matches(string pattern, string? value)
    {
        var scalars = pattern.EnumerateRunes().Take(MaxPattern + 1).Select(r => r.Value).ToArray();
        if (scalars.Length > MaxPattern) throw new FormatException("PATTERN_TOO_LONG");
        var parser = new RestrictedRegex(scalars);
        var expression = parser.Alternatives(0);
        if (parser.Current != -1) throw Unsupported();
        if (value == null) return false;
        var input = value.EnumerateRunes().Take(MaxValue + 1).Select(r => r.Value).ToArray();
        if (input.Length > MaxValue) return false;
        var starts = Enumerable.Range(0, input.Length + 1).ToHashSet();
        return new Matcher(input).Run(expression, starts).Count != 0;
    }

    private readonly record struct Interval(int Low, int High);
    private static readonly Interval[] Digit = [new('0', '9')];
    private static readonly Interval[] Word = [.. Digit, new('a', 'z'), new('A', 'Z'), new('_', '_')];
    private static readonly Interval[] Space = [new(9, 13), new(32, 32), new(160, 160), new(0x1680, 0x1680),
        new(0x2000, 0x200a), new(0x2028, 0x2029), new(0x202f, 0x202f), new(0x205f, 0x205f),
        new(0x3000, 0x3000), new(0xfeff, 0xfeff)];
    private static readonly Interval[] Dot = Invert([new(10, 10), new(13, 13), new(0x2028, 0x2029)]);
    private static Interval[] Invert(IEnumerable<Interval> ranges)
    {
        List<Interval> result = [];
        int next = 0;
        foreach (var range in ranges.OrderBy(r => r.Low))
        {
            if (next < range.Low) result.Add(new(next, range.Low - 1));
            next = Math.Max(next, range.High + 1);
        }
        if (next <= 0x10ffff) result.Add(new(next, 0x10ffff));
        return result.ToArray();
    }

    private static bool Overlap(IEnumerable<Interval> left, Interval[] right) =>
        left.Any(a => right.Any(b => a.Low <= b.High && b.Low <= a.High));

    private enum Kind { Character, Sequence, Choice, Repeat, Start, End, Boundary, NonBoundary, Ahead, NotAhead }
    private sealed record Node(Kind Kind, Interval[] First, bool Nullable = false, bool Unbounded = false,
        bool Ambiguous = false, Node[]? Children = null, int Min = 0, int Max = 0);

    private Node Alternatives(int depth)
    {
        List<Node> branches = [];
        List<Interval> first = [];
        bool ambiguous = false;
        do
        {
            var branch = Sequence(depth);
            ambiguous |= Overlap(first, branch.First);
            first.AddRange(branch.First);
            branches.Add(branch);
        } while (Take('|'));
        return branches.Count == 1 ? branches[0] : new(Kind.Choice, first.ToArray(), branches.Any(b => b.Nullable),
            branches.Any(b => b.Unbounded), ambiguous, branches.ToArray());
    }

    private Node Sequence(int depth)
    {
        List<Node> parts = [];
        List<Interval> first = [], adjacent = [];
        bool nullable = true;
        while (Current is not (-1 or ')' or '|'))
        {
            var part = Quantify(Atom(depth));
            if (nullable) first.AddRange(part.First);
            nullable &= part.Nullable;
            bool repeated = part.Kind == Kind.Repeat && part.Max == int.MaxValue;
            if (repeated && Overlap(adjacent, part.First)) throw new FormatException("ADJACENT_OVERLAP");
            if (!part.Nullable) adjacent.Clear();
            if (repeated) adjacent.AddRange(part.First);
            parts.Add(part);
        }
        return parts.Count == 1 ? parts[0] : new(Kind.Sequence, first.ToArray(), nullable,
            parts.Any(p => p.Unbounded), Children: parts.ToArray());
    }

    private Node Quantify(Node atom)
    {
        int min, max;
        if (Take('*')) (min, max) = (0, int.MaxValue);
        else if (Take('+')) (min, max) = (1, int.MaxValue);
        else if (Take('?')) (min, max) = (0, 1);
        else if (Take('{'))
        {
            min = Number();
            max = Take(',') ? Current == '}' ? int.MaxValue : Number() : min;
            if (!Take('}') || min > max) throw Unsupported();
        }
        else return atom;
        Take('?'); // Greediness does not affect boolean search without captures or backreferences.
        if (atom.Kind >= Kind.Start) throw Unsupported();
        if (max > 1 && atom.Unbounded) throw new FormatException("NESTED_QUANTIFIER");
        if (max == int.MaxValue && atom.Ambiguous) throw new FormatException("OVERLAPPING_ALTERNATION");
        return new(Kind.Repeat, atom.First, min == 0 || atom.Nullable, max == int.MaxValue || atom.Unbounded,
            Children: [atom], Min: min, Max: max);
    }

    private int Number()
    {
        if (Current is < '0' or > '9') throw Unsupported();
        var n = 0;
        while (Current is >= '0' and <= '9')
        {
            var digit = Next() - '0';
            if (n > (MaxQuantifierBound - digit) / 10) throw Unsupported();
            n = n * 10 + digit;
        }
        return n;
    }

    private Node Atom(int depth)
    {
        if (Take('('))
        {
            Kind? assertion = null;
            if (Take('?') && !Take(':')) assertion = Next() switch
            {
                '=' => Kind.Ahead, '!' => Kind.NotAhead, _ => throw Unsupported(),
            };
            var group = Alternatives(depth + 1);
            if (!Take(')')) throw Unsupported();
            return assertion is { } kind ? new(kind, [], true, group.Unbounded, Children: [group]) : group;
        }
        if (Take('^')) return new(Kind.Start, [], true);
        if (Take('$')) return new(Kind.End, [], true);
        if (Take('.')) return new(Kind.Character, Dot);
        if (Take('[')) return new(Kind.Character, CharacterClass());
        if (Current is '*' or '+' or '?' or '{' or '}' or ']') throw Unsupported();
        if (Current == '\\' && _cursor + 1 < source.Length && source[_cursor + 1] is 'b' or 'B')
        {
            _cursor++;
            return new(Next() == 'b' ? Kind.Boundary : Kind.NonBoundary, [], true);
        }
        return new(Kind.Character, Character(false));
    }

    private Interval[] CharacterClass()
    {
        var negative = Take('^');
        List<Interval> ranges = [];
        while (!Take(']'))
        {
            var left = Character(true);
            if (Current == '-' && _cursor + 1 < source.Length && source[_cursor + 1] != ']')
            {
                _cursor++;
                var right = Character(true);
                if (left.Length != 1 || right.Length != 1 || left[0].Low != left[0].High ||
                    right[0].Low != right[0].High || left[0].Low > right[0].Low) throw Unsupported();
                ranges.Add(new(left[0].Low, right[0].Low));
            }
            else ranges.AddRange(left);
        }
        return negative ? Invert(ranges) : ranges.ToArray();
    }

    private Interval[] Character(bool inClass)
    {
        var c = Next();
        if (c == '\\')
        {
            c = Next();
            switch (c)
            {
                case 'd': return Digit;
                case 'D': return Invert(Digit);
                case 'w': return Word;
                case 'W': return Invert(Word);
                case 's': return Space;
                case 'S': return Invert(Space);
            }
            c = c switch
            {
                'n' => 10, 'r' => 13, 't' => 9, 'v' => 11, 'f' => 12,
                '0' when Current is < '0' or > '9' => 0,
                'x' => Hex(2), 'u' => Take('{') ? Hex(0) : Hex(4),
                '-' when inClass => '-',
                '^' or '$' or '\\' or '.' or '*' or '+' or '?' or '(' or ')' or '[' or ']' or '{' or '}' or '|' or '/' => c,
                _ => throw Unsupported(),
            };
        }
        return [new(c, c)];
    }

    private int Hex(int width)
    {
        int value = 0, count = 0;
        while (width == 0 ? Current != '}' : count < width)
        {
            int c = Next();
            int digit = c switch
            {
                >= '0' and <= '9' => c - '0', >= 'A' and <= 'F' => c - 'A' + 10,
                >= 'a' and <= 'f' => c - 'a' + 10, _ => throw Unsupported(),
            };
            value = value * 16 + digit;
            if (value > 0x10ffff) throw Unsupported();
            count++;
        }
        if (width == 0 && (!Take('}') || count == 0)) throw Unsupported();
        return value;
    }

    private sealed class Matcher(int[] input)
    {
        private int _work = MaxWork;
        private bool IsWord(int i) => i >= 0 && i < input.Length && Word.Any(r => input[i] >= r.Low && input[i] <= r.High);

        internal HashSet<int> Run(Node node, HashSet<int> positions)
        {
            if ((_work -= positions.Count + 1) < 0) throw new FormatException("REGEX_WORK_LIMIT");
            if (positions.Count == 0) return positions;
            HashSet<int> output = [];
            switch (node.Kind)
            {
                case Kind.Sequence:
                    foreach (var part in node.Children!) positions = Run(part, positions);
                    return positions;
                case Kind.Choice:
                    foreach (var branch in node.Children!) output.UnionWith(Run(branch, positions));
                    return output;
                case Kind.Repeat:
                    if (node.Min == 0) output.UnionWith(positions);
                    for (int n = 1; n <= node.Max; n++)
                    {
                        var next = Run(node.Children![0], positions);
                        if (next.SetEquals(positions)) { output.UnionWith(next); break; }
                        if (n >= node.Min)
                        {
                            next.ExceptWith(output);
                            output.UnionWith(next);
                        }
                        if (next.Count == 0) break;
                        positions = next;
                    }
                    return output;
            }
            foreach (var p in positions)
            {
                bool matches = node.Kind switch
                {
                    Kind.Start => p == 0, Kind.End => p == input.Length,
                    Kind.Boundary => IsWord(p - 1) != IsWord(p), Kind.NonBoundary => IsWord(p - 1) == IsWord(p),
                    Kind.Ahead => Run(node.Children![0], [p]).Count != 0,
                    Kind.NotAhead => Run(node.Children![0], [p]).Count == 0,
                    _ => p < input.Length && node.First.Any(r => input[p] >= r.Low && input[p] <= r.High),
                };
                if (matches) output.Add(node.Kind == Kind.Character ? p + 1 : p);
            }
            return output;
        }
    }
}
