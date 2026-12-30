// Copyright 2024 Google LLC
// Licensed under the Apache License, Version 2.0. See LICENSE.upstream.
// The portable grammar and safety analysis are adapted from upstream regex_subset.ts.

namespace A2UI.WinUI.Expressions;

internal enum RegexNodeKind { Empty, CharSet, Group, Lookahead, Anchor, Concat, Alt, Repeat }
internal enum RegexAnchorKind { Start, End, WordBoundary, NotWordBoundary }
internal readonly record struct CodePointRange(int Start, int End);

internal sealed record RegexNode(RegexNodeKind Kind)
{
    public CodePointRange[] Ranges { get; init; } = [];
    public RegexNode[] Items { get; init; } = [];
    public RegexNode? Child { get; init; }
    public RegexAnchorKind Anchor { get; init; }
    public int Min { get; init; }
    public int? Max { get; init; }
    public bool Lazy { get; init; }
    public bool Negated { get; init; }
    public bool Capturing { get; init; }
    public bool MatchSurrogates { get; init; }

    public static RegexNode Empty() => new(RegexNodeKind.Empty);
    public static RegexNode CharSet(CodePointRange[] ranges, bool matchSurrogates = false) =>
        new(RegexNodeKind.CharSet) { Ranges = ranges, MatchSurrogates = matchSurrogates };
    public static RegexNode Group(RegexNode child, bool capturing = true) =>
        new(RegexNodeKind.Group) { Child = child, Capturing = capturing };
    public static RegexNode Lookahead(RegexNode child, bool negated) =>
        new(RegexNodeKind.Lookahead) { Child = child, Negated = negated };
    public static RegexNode Assertion(RegexAnchorKind anchor) => new(RegexNodeKind.Anchor) { Anchor = anchor };
    public static RegexNode Concat(RegexNode[] items) => new(RegexNodeKind.Concat) { Items = items };
    public static RegexNode Alt(RegexNode[] branches) => new(RegexNodeKind.Alt) { Items = branches };
    public static RegexNode Repeat(RegexNode child, int min, int? max, bool lazy) =>
        new(RegexNodeKind.Repeat) { Child = child, Min = min, Max = max, Lazy = lazy };
}

/// <summary>Parser and static safety analysis for the portable A2UI regex dialect.</summary>
internal static class RegexSubset
{
    internal const int MaxPatternCodePoints = 256;
    internal const int MaxValueCodePoints = 4096;
    internal const int MaxBacktrackWork = 4 * MaxValueCodePoints * MaxValueCodePoints;
    private const int MaxQuantifierBound = 65_535;
    private const int MaxZeroWidthRepeat = 16;
    private const int UnitLiteralRunChunk = 16;
    private const int MaxAdjacentBoundedSpan = 64;
    private const int MaxBoundedChoices = MaxValueCodePoints;
    private const int UnboundedBoundedChoiceFactor = 16;
    private const int MaxCodePoint = 0x10ffff;
    private const int SurrogateStart = 0xd800;
    private const int SurrogateEnd = 0xdfff;

    private const string UnsupportedToken = "UNSUPPORTED_SYNTAX";
    private const string NestedQuantifierToken = "NESTED_QUANTIFIER";
    private const string OverlappingAlternationToken = "OVERLAPPING_ALTERNATION";
    private const string AdjacentOverlapToken = "ADJACENT_OVERLAP";

    private static readonly CodePointRange Surrogate = new(SurrogateStart, SurrogateEnd);
    private static readonly CodePointRange[] EmptyRanges = [];
    private static readonly CodePointRange[] Digit = [new('0', '9')];
    private static readonly CodePointRange[] Word = [.. Digit, new('A', 'Z'), new('_', '_'), new('a', 'z')];
    private static readonly CodePointRange[] Space = [new(9, 13), new(32, 32), new(160, 160), new(0x1680, 0x1680),
        new(0x2000, 0x200a), new(0x2028, 0x2029), new(0x202f, 0x202f), new(0x205f, 0x205f),
        new(0x3000, 0x3000), new(0xfeff, 0xfeff)];
    private static readonly CodePointRange[] NotDigit = ComplementRanges(Digit);
    private static readonly CodePointRange[] NotWord = ComplementRanges(Word);
    private static readonly CodePointRange[] NotSpace = ComplementRanges(Space);
    private static readonly CodePointRange[] Dot = ComplementRanges([new(10, 10), new(13, 13), new(0x2028, 0x2029)]);

    private static readonly IReadOnlyDictionary<int, CodePointRange[]> ClassEscapes =
        new Dictionary<int, CodePointRange[]>
        {
            ['d'] = Digit, ['D'] = NotDigit, ['w'] = Word, ['W'] = NotWord, ['s'] = Space, ['S'] = NotSpace,
        };

    private static readonly IReadOnlyDictionary<int, int> ControlEscapes =
        new Dictionary<int, int> { ['t'] = 9, ['n'] = 10, ['v'] = 11, ['f'] = 12, ['r'] = 13 };

    private static readonly ISet<int> SyntaxChars = new HashSet<int>
    {
        '^', '$', '\\', '.', '*', '+', '?', '(', ')', '[', ']', '{', '}', '|', '/',
    };

    private static FormatException Unsupported() => new(UnsupportedToken);
    private static FormatException Reject(string token) => new(token);

    private static CodePointRange[] ExcludeSurrogates(CodePointRange range)
    {
        if (range.Start > range.End) return [];
        if (range.End < SurrogateStart || range.Start > SurrogateEnd) return [range];
        var result = new List<CodePointRange>(2);
        if (range.Start < SurrogateStart) result.Add(new(range.Start, SurrogateStart - 1));
        if (range.End > SurrogateEnd) result.Add(new(SurrogateEnd + 1, range.End));
        return result.ToArray();
    }

    private static CodePointRange[] NormalizeRanges(IEnumerable<CodePointRange> ranges)
    {
        var split = ranges.SelectMany(ExcludeSurrogates).ToList();
        if (split.Count <= 1) return split.ToArray();
        split.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.End.CompareTo(b.End));
        var merged = new List<CodePointRange> { split[0] };
        for (var i = 1; i < split.Count; i++)
        {
            var previous = merged[^1];
            var current = split[i];
            if (current.Start <= previous.End + 1)
                merged[^1] = new(previous.Start, Math.Max(previous.End, current.End));
            else merged.Add(current);
        }
        return merged.ToArray();
    }

    private static CodePointRange[] ComplementRanges(IEnumerable<CodePointRange> ranges)
    {
        var excluded = NormalizeRanges(ranges.Concat([Surrogate]));
        var result = new List<CodePointRange>();
        var cursor = 0;
        foreach (var range in excluded)
        {
            if (range.Start > cursor) result.AddRange(ExcludeSurrogates(new(cursor, range.Start - 1)));
            cursor = range.End + 1;
        }
        if (cursor <= MaxCodePoint) result.AddRange(ExcludeSurrogates(new(cursor, MaxCodePoint)));
        return result.ToArray();
    }

    private static bool Overlap(CodePointRange[] left, CodePointRange[] right)
    {
        var i = 0;
        var j = 0;
        while (i < left.Length && j < right.Length)
        {
            if (left[i].End < right[j].Start) i++;
            else if (right[j].End < left[i].Start) j++;
            else return true;
        }
        return false;
    }

    private static int CountCodePoints(string input)
    {
        var count = 0;
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (c is >= '\ud800' and <= '\udbff' && i + 1 < input.Length &&
                input[i + 1] is >= '\udc00' and <= '\udfff') i++;
            count++;
        }
        return count;
    }

    private sealed class RegexSyntaxException : Exception;

    private static int[] ToCodePoints(string input)
    {
        var result = new List<int>(input.Length);
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (c is >= '\ud800' and <= '\udbff')
            {
                if (i + 1 >= input.Length || input[i + 1] is not (>= '\udc00' and <= '\udfff'))
                    throw new RegexSyntaxException();
                var low = input[++i];
                result.Add(0x10000 + ((c - '\ud800') << 10) + (low - '\udc00'));
            }
            else if (c is >= '\udc00' and <= '\udfff') throw new RegexSyntaxException();
            else result.Add(c);
        }
        return result.ToArray();
    }

    private sealed class Scanner
    {
        private readonly int[] _cps;
        public int Position { get; private set; }
        public int LookaheadDepth { get; set; }
        public bool Eof => Position >= _cps.Length;
        public Scanner(int[] cps) => _cps = cps;
        public int Peek(int offset = 0)
        {
            var index = Position + offset;
            return index >= 0 && index < _cps.Length ? _cps[index] : -1;
        }
        public int Next() => Eof ? throw new RegexSyntaxException() : _cps[Position++];
        public bool Eat(int c)
        {
            if (Peek() != c) return false;
            Position++;
            return true;
        }
    }

    private static bool IsDigit(int c) => c is >= '0' and <= '9';
    private static bool IsSurrogate(int c) => c is >= SurrogateStart and <= SurrogateEnd;
    private static bool RangeIncludesSurrogates(int left, int right) =>
        left <= SurrogateEnd && right >= SurrogateStart;
    private static bool IsQuantifierStart(int c) => c is '*' or '+' or '?' or '{';
    private static int HexValue(int c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'A' and <= 'F' => c - 'A' + 10,
        >= 'a' and <= 'f' => c - 'a' + 10,
        _ => -1,
    };

    private static int ParseFixedHex(Scanner scanner, int digits)
    {
        var value = 0;
        for (var i = 0; i < digits; i++)
        {
            var digit = HexValue(scanner.Peek());
            if (digit < 0) throw new RegexSyntaxException();
            scanner.Next();
            value = (value << 4) | digit;
        }
        return value;
    }

    private static int ParseUnicodeEscape(Scanner scanner)
    {
        if (!scanner.Eat('{'))
        {
            var fixedValue = ParseFixedHex(scanner, 4);
            if (fixedValue is >= SurrogateStart and <= SurrogateEnd) throw new RegexSyntaxException();
            return fixedValue;
        }
        long value = 0;
        var count = 0;
        while (!scanner.Eof && scanner.Peek() != '}')
        {
            var digit = HexValue(scanner.Peek());
            if (digit < 0) throw new RegexSyntaxException();
            scanner.Next();
            value = value * 16 + digit;
            count++;
            if (value > MaxCodePoint) throw new RegexSyntaxException();
        }
        if (count == 0 || !scanner.Eat('}') || value is >= SurrogateStart and <= SurrogateEnd)
            throw new RegexSyntaxException();
        return (int)value;
    }

    private enum EscapeKind { Single, Ranges, Anchor }
    private readonly record struct EscapeResult(EscapeKind Kind, int Value = 0,
        CodePointRange[]? Ranges = null, RegexAnchorKind Anchor = RegexAnchorKind.Start, bool SurrogateMatch = false);
    private static EscapeResult SingleEscape(int value) => new(EscapeKind.Single, value);
    private static EscapeResult RangeEscape(CodePointRange[] ranges, bool surrogateMatch = false) =>
        new(EscapeKind.Ranges, Ranges: ranges, SurrogateMatch: surrogateMatch);
    private static EscapeResult AnchorEscape(RegexAnchorKind anchor) => new(EscapeKind.Anchor, Anchor: anchor);

    private static int? ParseNumericOrHexEscape(Scanner scanner, int c)
    {
        if (c == '0')
        {
            if (IsDigit(scanner.Peek())) throw new RegexSyntaxException();
            return 0;
        }
        if (c is >= '1' and <= '9') throw new RegexSyntaxException();
        if (c == 'x') return ParseFixedHex(scanner, 2);
        if (c == 'u') return ParseUnicodeEscape(scanner);
        return null;
    }

    private static EscapeResult ParseEscape(Scanner scanner, bool inClass)
    {
        if (scanner.Eof) throw new RegexSyntaxException();
        var c = scanner.Next();
        if (c == 'b') return inClass ? SingleEscape(8) : AnchorEscape(RegexAnchorKind.WordBoundary);
        if (c == 'B')
        {
            if (inClass) throw new RegexSyntaxException();
            return AnchorEscape(RegexAnchorKind.NotWordBoundary);
        }
        if (ClassEscapes.TryGetValue(c, out var ranges)) return RangeEscape(ranges, c is 'D' or 'W' or 'S');
        if (ControlEscapes.TryGetValue(c, out var control)) return SingleEscape(control);
        var numericOrHex = ParseNumericOrHexEscape(scanner, c);
        if (numericOrHex is { } value) return SingleEscape(value);
        if (SyntaxChars.Contains(c) || inClass && c == '-') return SingleEscape(c);
        throw new RegexSyntaxException();
    }

    private readonly record struct ClassAtom(int? Single, CodePointRange[] Ranges, bool SurrogateMatch = false);
    private readonly record struct ClassItem(CodePointRange[] Ranges, bool SurrogateMatch);

    private static ClassAtom ParseClassAtom(Scanner scanner)
    {
        var c = scanner.Peek();
        if (c == '\\')
        {
            scanner.Next();
            var escape = ParseEscape(scanner, true);
            if (escape.Kind == EscapeKind.Single)
                return new(escape.Value, [new(escape.Value, escape.Value)],
                    escape.SurrogateMatch || IsSurrogate(escape.Value));
            if (escape.Kind == EscapeKind.Ranges) return new(null, escape.Ranges!, escape.SurrogateMatch);
            throw new RegexSyntaxException();
        }
        if (c == '[' || c == '&' && scanner.Peek(1) == '&') throw new RegexSyntaxException();
        var literal = scanner.Next();
        return new(literal, [new(literal, literal)], IsSurrogate(literal));
    }

    private static ClassItem ParseClassItem(Scanner scanner)
    {
        var first = ParseClassAtom(scanner);
        if (scanner.Peek() != '-' || scanner.Peek(1) == ']') return new(first.Ranges, first.SurrogateMatch);
        scanner.Next();
        if (scanner.Peek() == '-') throw new RegexSyntaxException();
        var second = ParseClassAtom(scanner);
        if (first.Single is not { } left || second.Single is not { } right || left > right)
            throw new RegexSyntaxException();
        // Keep membership from the original range. Normalizing for safety
        // removes surrogates, but matching must still see a range that spans them.
        return new([new(left, right)], RangeIncludesSurrogates(left, right));
    }

    private static RegexNode ParseClass(Scanner scanner)
    {
        var negated = scanner.Eat('^');
        var ranges = new List<CodePointRange>();
        var matchSurrogates = false;
        while (!scanner.Eof && scanner.Peek() != ']')
        {
            var item = ParseClassItem(scanner);
            ranges.AddRange(item.Ranges);
            matchSurrogates |= item.SurrogateMatch;
        }
        if (!scanner.Eat(']') || ranges.Count == 0) throw new RegexSyntaxException();
        var normalized = NormalizeRanges(ranges);
        return RegexNode.CharSet(negated ? ComplementRanges(normalized) : normalized,
            negated ? !matchSurrogates : matchSurrogates);
    }

    private static int? ParseDecimalInt(Scanner scanner)
    {
        if (!IsDigit(scanner.Peek())) return null;
        long value = 0;
        while (IsDigit(scanner.Peek()))
        {
            value = value * 10 + scanner.Next() - '0';
            if (value > MaxQuantifierBound) throw new RegexSyntaxException();
        }
        return (int)value;
    }

    private static (int Min, int? Max) ParseBracedBounds(Scanner scanner)
    {
        var min = ParseDecimalInt(scanner) ?? throw new RegexSyntaxException();
        if (scanner.Eat('}')) return (min, min);
        if (!scanner.Eat(',')) throw new RegexSyntaxException();
        if (scanner.Eat('}')) return (min, null);
        var max = ParseDecimalInt(scanner) ?? throw new RegexSyntaxException();
        if (!scanner.Eat('}') || max < min) throw new RegexSyntaxException();
        return (min, max);
    }

    private static RegexNode ParseQuantifier(Scanner scanner, RegexNode child)
    {
        var q = scanner.Next();
        int min;
        int? max;
        if (q == '*') (min, max) = (0, null);
        else if (q == '+') (min, max) = (1, null);
        else if (q == '?') (min, max) = (0, 1);
        else
        {
            var bounds = ParseBracedBounds(scanner);
            (min, max) = bounds;
        }
        var lazy = scanner.Eat('?');
        if (IsQuantifierStart(scanner.Peek())) throw new RegexSyntaxException();
        return RegexNode.Repeat(child, min, max, lazy);
    }

    private static RegexNode ParseGroup(Scanner scanner)
    {
        if (!scanner.Eat('?'))
        {
            var capturingBody = ParseDisjunction(scanner);
            if (!scanner.Eat(')')) throw new RegexSyntaxException();
            return RegexNode.Group(capturingBody);
        }
        var modifier = scanner.Next();
        if (modifier == ':')
        {
            var nonCapturingBody = ParseDisjunction(scanner);
            if (!scanner.Eat(')')) throw new RegexSyntaxException();
            return RegexNode.Group(nonCapturingBody, false);
        }
        if (modifier is not ('=' or '!') || scanner.LookaheadDepth > 0) throw new RegexSyntaxException();
        scanner.LookaheadDepth++;
        RegexNode lookaheadBody;
        try { lookaheadBody = ParseDisjunction(scanner); }
        finally { scanner.LookaheadDepth--; }
        if (!scanner.Eat(')')) throw new RegexSyntaxException();
        return RegexNode.Lookahead(lookaheadBody, modifier == '!');
    }

    private static RegexNode ParseAtom(Scanner scanner)
    {
        var c = scanner.Next();
        if (c == '^') return RegexNode.Assertion(RegexAnchorKind.Start);
        if (c == '$') return RegexNode.Assertion(RegexAnchorKind.End);
        if (c == '.') return RegexNode.CharSet(Dot, true);
        if (c == '[') return ParseClass(scanner);
        if (c == '(') return ParseGroup(scanner);
        if (c == '\\')
        {
            var escape = ParseEscape(scanner, false);
            return escape.Kind switch
            {
                EscapeKind.Anchor => RegexNode.Assertion(escape.Anchor),
                EscapeKind.Ranges => RegexNode.CharSet(escape.Ranges!, escape.SurrogateMatch),
                _ => RegexNode.CharSet([new(escape.Value, escape.Value)]),
            };
        }
        if (c is '{' or '}' or ']') throw new RegexSyntaxException();
        if (c is '*' or '+' or '?') throw new RegexSyntaxException();
        return RegexNode.CharSet([new(c, c)]);
    }

    private static RegexNode ParseTerm(Scanner scanner)
    {
        var atom = ParseAtom(scanner);
        if (!IsQuantifierStart(scanner.Peek())) return atom;
        if (atom.Kind is RegexNodeKind.Anchor or RegexNodeKind.Lookahead) throw new RegexSyntaxException();
        return ParseQuantifier(scanner, atom);
    }

    private static RegexNode ParseAlternative(Scanner scanner)
    {
        var items = new List<RegexNode>();
        while (!scanner.Eof && scanner.Peek() is not ('|' or ')')) items.Add(ParseTerm(scanner));
        return items.Count switch
        {
            0 => RegexNode.Empty(),
            1 => items[0],
            _ => RegexNode.Concat(items.ToArray()),
        };
    }

    private static RegexNode ParseDisjunction(Scanner scanner)
    {
        var branches = new List<RegexNode> { ParseAlternative(scanner) };
        while (scanner.Eat('|')) branches.Add(ParseAlternative(scanner));
        return branches.Count == 1 ? branches[0] : RegexNode.Alt(branches.ToArray());
    }

    internal static RegexNode ParseAndCheck(string pattern)
    {
        if (CountCodePoints(pattern) > MaxPatternCodePoints) throw new FormatException("PATTERN_TOO_LONG");
        RegexNode tree;
        try
        {
            var scanner = new Scanner(ToCodePoints(pattern));
            tree = ParseDisjunction(scanner);
            if (!scanner.Eof) throw new RegexSyntaxException();
        }
        catch (RegexSyntaxException) { throw Unsupported(); }
        var rejection = CheckSafety(pattern, tree);
        if (rejection is not null) throw Reject(rejection);
        return tree;
    }

    private static RegexNode Unwrap(RegexNode node)
    {
        while (node.Kind == RegexNodeKind.Group) node = node.Child!;
        return node;
    }

    private static bool Nullable(RegexNode node) => node.Kind switch
    {
        RegexNodeKind.Empty or RegexNodeKind.Anchor or RegexNodeKind.Lookahead => true,
        RegexNodeKind.CharSet => false,
        RegexNodeKind.Group => Nullable(node.Child!),
        RegexNodeKind.Repeat => node.Min == 0 || Nullable(node.Child!),
        RegexNodeKind.Concat => node.Items.All(Nullable),
        RegexNodeKind.Alt => node.Items.Any(Nullable),
        _ => false,
    };

    private static CodePointRange[] First(RegexNode node)
    {
        switch (node.Kind)
        {
            case RegexNodeKind.Empty:
            case RegexNodeKind.Anchor:
            case RegexNodeKind.Lookahead:
                return EmptyRanges;
            case RegexNodeKind.CharSet:
                return node.Ranges;
            case RegexNodeKind.Group:
                return First(node.Child!);
            case RegexNodeKind.Repeat:
                return node.Max == 0 ? EmptyRanges : First(node.Child!);
            case RegexNodeKind.Alt:
                return NormalizeRanges(node.Items.SelectMany(First));
            case RegexNodeKind.Concat:
                var result = new List<CodePointRange>();
                foreach (var item in node.Items)
                {
                    result.AddRange(First(item));
                    if (!Nullable(item)) break;
                }
                return NormalizeRanges(result);
            default:
                return EmptyRanges;
        }
    }

    private static CodePointRange[] Last(RegexNode node)
    {
        switch (node.Kind)
        {
            case RegexNodeKind.Empty:
            case RegexNodeKind.Anchor:
            case RegexNodeKind.Lookahead:
                return EmptyRanges;
            case RegexNodeKind.CharSet:
                return node.Ranges;
            case RegexNodeKind.Group:
                return Last(node.Child!);
            case RegexNodeKind.Repeat:
                return node.Max == 0 ? EmptyRanges : Last(node.Child!);
            case RegexNodeKind.Alt:
                return NormalizeRanges(node.Items.SelectMany(Last));
            case RegexNodeKind.Concat:
                var result = new List<CodePointRange>();
                for (var i = node.Items.Length - 1; i >= 0; i--)
                {
                    result.AddRange(Last(node.Items[i]));
                    if (!Nullable(node.Items[i])) break;
                }
                return NormalizeRanges(result);
            default:
                return EmptyRanges;
        }
    }

    private static CodePointRange[] Chars(RegexNode node)
    {
        switch (node.Kind)
        {
            case RegexNodeKind.Empty:
            case RegexNodeKind.Anchor:
            case RegexNodeKind.Lookahead:
                return EmptyRanges;
            case RegexNodeKind.CharSet:
                return node.Ranges;
            case RegexNodeKind.Group:
                return Chars(node.Child!);
            case RegexNodeKind.Repeat:
                return node.Max == 0 ? EmptyRanges : Chars(node.Child!);
            case RegexNodeKind.Concat:
            case RegexNodeKind.Alt:
                return NormalizeRanges(node.Items.SelectMany(Chars));
            default:
                return EmptyRanges;
        }
    }

    private static bool HasUnbounded(RegexNode node) => node.Kind switch
    {
        RegexNodeKind.Empty or RegexNodeKind.CharSet or RegexNodeKind.Anchor => false,
        RegexNodeKind.Group or RegexNodeKind.Lookahead => HasUnbounded(node.Child!),
        RegexNodeKind.Repeat => node.Max is null || HasUnbounded(node.Child!),
        RegexNodeKind.Concat or RegexNodeKind.Alt => node.Items.Any(HasUnbounded),
        _ => false,
    };

    private static int SatAdd(int a, int b, int limit)
    {
        var sum = (long)a + b;
        return sum > limit ? limit + 1 : (int)sum;
    }

    private static int SatMul(int a, int b, int limit)
    {
        if (a == 0 || b == 0) return 0;
        if (a > limit || b > limit || a > limit / b) return limit + 1;
        return a * b;
    }

    private static long SatMulLong(long a, long b, long limit)
    {
        if (a == 0 || b == 0) return 0;
        if (a > limit || b > limit || a > limit / b) return limit + 1;
        return a * b;
    }

    private static int SatPow(int baseValue, int exponent, int limit)
    {
        if (baseValue <= 1 || exponent <= 0) return 1;
        var result = 1;
        var factor = baseValue;
        var power = exponent;
        while (power > 0)
        {
            if ((power & 1) != 0)
            {
                result = SatMul(result, factor, limit);
                if (result > limit) return result;
            }
            power >>= 1;
            if (power > 0) factor = SatMul(factor, factor, limit);
        }
        return result;
    }

    private static long SatPowLong(long baseValue, long exponent, long limit)
    {
        if (baseValue <= 1 || exponent <= 0) return 1;
        var result = 1L;
        var factor = baseValue;
        var power = exponent;
        while (power > 0)
        {
            if ((power & 1) != 0)
            {
                result = SatMulLong(result, factor, limit);
                if (result > limit) return result;
            }
            power >>= 1;
            if (power > 0) factor = SatMulLong(factor, factor, limit);
        }
        return result;
    }

    private static bool HasNestedLookahead(RegexNode node, bool insideLookahead)
    {
        switch (node.Kind)
        {
            case RegexNodeKind.Empty:
            case RegexNodeKind.CharSet:
            case RegexNodeKind.Anchor:
                return false;
            case RegexNodeKind.Group:
            case RegexNodeKind.Repeat:
                return HasNestedLookahead(node.Child!, insideLookahead);
            case RegexNodeKind.Lookahead:
                return insideLookahead || HasNestedLookahead(node.Child!, true);
            case RegexNodeKind.Concat:
            case RegexNodeKind.Alt:
                return node.Items.Any(item => HasNestedLookahead(item, insideLookahead));
            default:
                return false;
        }
    }

    private static bool HasLeadingLookahead(RegexNode node)
    {
        switch (node.Kind)
        {
            case RegexNodeKind.Empty:
            case RegexNodeKind.CharSet:
            case RegexNodeKind.Anchor:
                return false;
            case RegexNodeKind.Lookahead:
                return true;
            case RegexNodeKind.Group:
                return HasLeadingLookahead(node.Child!);
            case RegexNodeKind.Repeat:
                return node.Max != 0 && HasLeadingLookahead(node.Child!);
            case RegexNodeKind.Alt:
                return node.Items.Any(HasLeadingLookahead);
            case RegexNodeKind.Concat:
                foreach (var item in node.Items)
                {
                    if (HasLeadingLookahead(item)) return true;
                    if (!Nullable(item)) break;
                }
                return false;
            default:
                return false;
        }
    }

    private static bool HasStartAnchor(RegexNode node)
    {
        switch (node.Kind)
        {
            case RegexNodeKind.Anchor:
                return node.Anchor == RegexAnchorKind.Start;
            case RegexNodeKind.Empty:
            case RegexNodeKind.CharSet:
            case RegexNodeKind.Lookahead:
                return false;
            case RegexNodeKind.Group:
                return HasStartAnchor(node.Child!);
            case RegexNodeKind.Repeat:
                return node.Min > 0 && HasStartAnchor(node.Child!);
            case RegexNodeKind.Alt:
                return node.Items.All(HasStartAnchor);
            case RegexNodeKind.Concat:
                foreach (var item in node.Items)
                {
                    if (item.Kind == RegexNodeKind.Empty) continue;
                    return HasStartAnchor(item);
                }
                return false;
            default:
                return false;
        }
    }

    private static bool HasNestedQuantifier(RegexNode node)
    {
        switch (node.Kind)
        {
            case RegexNodeKind.Empty:
            case RegexNodeKind.CharSet:
            case RegexNodeKind.Anchor:
                return false;
            case RegexNodeKind.Group:
            case RegexNodeKind.Lookahead:
                return HasNestedQuantifier(node.Child!);
            case RegexNodeKind.Repeat:
                if (node.Max is { } max && max <= 1) return HasNestedQuantifier(node.Child!);
                if (HasUnbounded(node.Child!)) return true;
                var inner = Unwrap(node.Child!);
                var innerFirst = First(inner);
                if (Nullable(inner) && innerFirst.Length > 0) return true;
                if (innerFirst.Length == 0 && (node.Max is null || node.Max > MaxZeroWidthRepeat)) return true;
                return HasNestedQuantifier(node.Child!);
            case RegexNodeKind.Concat:
            case RegexNodeKind.Alt:
                return node.Items.Any(HasNestedQuantifier);
            default:
                return false;
        }
    }

    private static bool BranchesOverlap(RegexNode[] branches)
    {
        var firstSets = branches.Select(branch => First(Unwrap(branch))).ToArray();
        for (var i = 0; i < firstSets.Length; i++)
            for (var j = i + 1; j < firstSets.Length; j++)
                if (Overlap(firstSets[i], firstSets[j])) return true;
        return false;
    }

    private static bool HasOverlappingAlternation(RegexNode node, long repeatMultiplier)
    {
        switch (node.Kind)
        {
            case RegexNodeKind.Empty:
            case RegexNodeKind.CharSet:
            case RegexNodeKind.Anchor:
                return false;
            case RegexNodeKind.Group:
            case RegexNodeKind.Lookahead:
                return HasOverlappingAlternation(node.Child!, repeatMultiplier);
            case RegexNodeKind.Repeat:
                if (node.Max == 0) return false;
                var nextMultiplier = node.Max is null
                    ? long.MaxValue
                    : SatMulLong(repeatMultiplier, node.Max.Value, MaxBoundedChoices);
                return HasOverlappingAlternation(node.Child!, nextMultiplier);
            case RegexNodeKind.Concat:
                return node.Items.Any(item => HasOverlappingAlternation(item, repeatMultiplier));
            case RegexNodeKind.Alt:
                if (BranchesOverlap(node.Items))
                {
                    if (repeatMultiplier == long.MaxValue) return true;
                    if (repeatMultiplier > 1 &&
                        SatPowLong(node.Items.Length, repeatMultiplier, MaxBoundedChoices) > MaxBoundedChoices)
                        return true;
                }
                return node.Items.Any(branch => HasOverlappingAlternation(branch, repeatMultiplier));
            default:
                return false;
        }
    }

    private static bool ContainsOverlappingAlt(RegexNode node)
    {
        switch (node.Kind)
        {
            case RegexNodeKind.Empty:
            case RegexNodeKind.CharSet:
            case RegexNodeKind.Anchor:
                return false;
            case RegexNodeKind.Group:
            case RegexNodeKind.Lookahead:
            case RegexNodeKind.Repeat:
                return ContainsOverlappingAlt(node.Child!);
            case RegexNodeKind.Concat:
                return node.Items.Any(ContainsOverlappingAlt);
            case RegexNodeKind.Alt:
                return BranchesOverlap(node.Items) || node.Items.Any(ContainsOverlappingAlt);
            default:
                return false;
        }
    }

    private sealed record WorkEstimate(
        int Work,
        int Backtrack,
        int BoundedChoices,
        bool AmbiguousRepeat,
        string? SingleQuantifierOverflow,
        int? UnitSteps);

    private static WorkEstimate Estimate(int work, int backtrack, int boundedChoices, bool ambiguousRepeat = false,
        string? singleQuantifierOverflow = null, int? unitSteps = 1) =>
        new(work, backtrack, boundedChoices, ambiguousRepeat, singleQuantifierOverflow, unitSteps);

    private static WorkEstimate AnalyzeWork(RegexNode node, CodePointRange[] follow, bool followHasLookahead)
    {
        switch (node.Kind)
        {
            case RegexNodeKind.Empty:
            case RegexNodeKind.Anchor:
            case RegexNodeKind.CharSet:
                return Estimate(1, 1, 1);
            case RegexNodeKind.Group:
                return AnalyzeWork(node.Child!, follow, followHasLookahead);
            case RegexNodeKind.Lookahead:
            {
                var inner = AnalyzeWork(node.Child!, EmptyRanges, false);
                return Estimate(inner.Work, 1,
                    inner.BoundedChoices > MaxBoundedChoices ? MaxBoundedChoices + 1 : 1,
                    inner.AmbiguousRepeat, inner.SingleQuantifierOverflow, null);
            }
            case RegexNodeKind.Alt:
            {
                var estimates = node.Items.Select(branch => AnalyzeWork(branch, follow, followHasLookahead)).ToArray();
                var nullableCount = node.Items.Count(Nullable);
                var ambiguousRepeat = estimates.Any(estimate => estimate.AmbiguousRepeat);
                var singleOverflow = estimates.Select(estimate => estimate.SingleQuantifierOverflow)
                    .FirstOrDefault(reason => reason is not null);
                var ambiguous = BranchesOverlap(node.Items) || nullableCount > 1 ||
                    nullableCount > 0 && (Overlap(First(node), follow) || followHasLookahead);
                if (ambiguous)
                {
                    var work = 0;
                    var backtrack = 0;
                    var boundedChoices = 0;
                    foreach (var estimate in estimates)
                    {
                        work = SatAdd(work, estimate.Work, MaxBacktrackWork);
                        backtrack = SatAdd(backtrack, estimate.Backtrack, MaxBacktrackWork);
                        boundedChoices = SatAdd(boundedChoices, estimate.BoundedChoices, MaxBoundedChoices);
                    }
                    return Estimate(work, backtrack, boundedChoices, ambiguousRepeat, singleOverflow, null);
                }
                var deterministicWork = 1;
                var deterministicBacktrack = 1;
                var deterministicBounded = 1;
                var allUnit = true;
                var totalUnitSteps = 0;
                foreach (var estimate in estimates)
                {
                    deterministicWork = Math.Max(deterministicWork, estimate.Work);
                    deterministicBacktrack = Math.Max(deterministicBacktrack, estimate.Backtrack);
                    deterministicBounded = Math.Max(deterministicBounded, estimate.BoundedChoices);
                    if (estimate.UnitSteps is { } steps) totalUnitSteps += steps;
                    else allUnit = false;
                }
                return Estimate(deterministicWork, deterministicBacktrack, deterministicBounded,
                    ambiguousRepeat, singleOverflow, allUnit ? totalUnitSteps : null);
            }
            case RegexNodeKind.Concat:
            {
                var length = node.Items.Length;
                var itemFollows = new CodePointRange[length][];
                var itemLookaheads = new bool[length];
                var suffixFirst = EmptyRanges;
                var suffixNullable = true;
                var suffixHasLookahead = false;
                for (var i = length - 1; i >= 0; i--)
                {
                    var item = node.Items[i];
                    itemFollows[i] = suffixNullable
                        ? NormalizeRanges(suffixFirst.Concat(follow))
                        : suffixFirst;
                    itemLookaheads[i] = suffixHasLookahead || suffixNullable && followHasLookahead;
                    var itemLook = HasLeadingLookahead(item);
                    if (Nullable(item))
                    {
                        suffixFirst = NormalizeRanges(First(item).Concat(suffixFirst));
                        suffixHasLookahead = itemLook || suffixHasLookahead;
                    }
                    else
                    {
                        suffixFirst = First(item);
                        suffixNullable = false;
                        suffixHasLookahead = itemLook;
                    }
                }
                var totalWork = 0;
                var prefixBacktrack = 1;
                var boundedChoices = 1;
                var ambiguousRepeat = false;
                string? singleOverflow = null;
                var unitRunLength = 0;
                var allUnit = true;
                var totalUnitSteps = 0;
                void FlushUnitRun()
                {
                    if (unitRunLength == 0) return;
                    var chunks = unitRunLength / UnitLiteralRunChunk;
                    var runWork = chunks > 0 ? SatMul(prefixBacktrack, chunks, MaxBacktrackWork) : 1;
                    totalWork = SatAdd(totalWork, runWork, MaxBacktrackWork);
                    unitRunLength = 0;
                }
                for (var i = 0; i < length; i++)
                {
                    var estimate = AnalyzeWork(node.Items[i], itemFollows[i], itemLookaheads[i]);
                    if (estimate.UnitSteps is { } steps)
                    {
                        unitRunLength += steps;
                        totalUnitSteps += steps;
                        continue;
                    }
                    allUnit = false;
                    FlushUnitRun();
                    totalWork = SatAdd(totalWork, SatMul(prefixBacktrack, estimate.Work, MaxBacktrackWork), MaxBacktrackWork);
                    prefixBacktrack = SatMul(prefixBacktrack, estimate.Backtrack, MaxBacktrackWork);
                    boundedChoices = SatMul(boundedChoices, estimate.BoundedChoices, MaxBoundedChoices);
                    if (estimate.AmbiguousRepeat) ambiguousRepeat = true;
                    if (singleOverflow is null && estimate.SingleQuantifierOverflow is not null)
                        singleOverflow = estimate.SingleQuantifierOverflow;
                }
                FlushUnitRun();
                return Estimate(Math.Max(1, totalWork), prefixBacktrack, boundedChoices,
                    ambiguousRepeat, singleOverflow, allUnit ? totalUnitSteps : null);
            }
            case RegexNodeKind.Repeat:
            {
                if (node.Max == 0) return Estimate(1, 1, 1, unitSteps: 0);
                var repeatsMultiple = node.Max is null || node.Max > 1;
                var childFollow = repeatsMultiple
                    ? NormalizeRanges(First(node.Child!).Concat(follow))
                    : follow;
                var childFollowHasLookahead = repeatsMultiple && HasLeadingLookahead(node.Child!) || followHasLookahead;
                var child = AnalyzeWork(node.Child!, childFollow, childFollowHasLookahead);
                var canBacktrackToSuffix = Overlap(Chars(node.Child!), follow) || followHasLookahead;
                if (node.Max is null)
                {
                    if (child.Backtrack > 1 || child.BoundedChoices > 1)
                        return Estimate(MaxBacktrackWork + 1, MaxBacktrackWork + 1, MaxBoundedChoices + 1,
                            true, child.SingleQuantifierOverflow, null);
                    return Estimate(SatMul(MaxValueCodePoints, child.Work, MaxBacktrackWork),
                        canBacktrackToSuffix ? MaxValueCodePoints : 1,
                        canBacktrackToSuffix ? UnboundedBoundedChoiceFactor : 1,
                        child.AmbiguousRepeat, child.SingleQuantifierOverflow, null);
                }
                var max = node.Max.Value;
                var bodyBacktrack = SatPow(child.Backtrack, max, MaxBacktrackWork);
                var bodyBounded = SatPow(child.BoundedChoices, max, MaxBoundedChoices);
                var bodyWork = child.Backtrack > 1
                    ? SatMul(bodyBacktrack, child.Work, MaxBacktrackWork)
                    : SatMul(Math.Min(max, MaxValueCodePoints), child.Work, MaxBacktrackWork);
                var span = node.Min < max ? Math.Min(max - node.Min + 1, MaxValueCodePoints) : 1;
                var quantifierBacktrack = canBacktrackToSuffix ? span : 1;
                var backtrack = SatMul(bodyBacktrack, quantifierBacktrack, MaxBacktrackWork);
                var boundedChoices = SatMul(bodyBounded, quantifierBacktrack, MaxBoundedChoices);
                var selfWork = Math.Max(bodyWork, backtrack);
                var selfAmbiguousRepeat = repeatsMultiple &&
                    (bodyBounded > MaxBoundedChoices || bodyBacktrack > MaxBacktrackWork);
                var singleOverflow = child.SingleQuantifierOverflow;
                if (singleOverflow is null && repeatsMultiple && child.BoundedChoices <= MaxBoundedChoices &&
                    child.Work <= MaxBacktrackWork && (boundedChoices > MaxBoundedChoices || selfWork > MaxBacktrackWork))
                    singleOverflow = ContainsOverlappingAlt(node.Child!) ? OverlappingAlternationToken : NestedQuantifierToken;
                return Estimate(selfWork, backtrack, boundedChoices,
                    child.AmbiguousRepeat || selfAmbiguousRepeat, singleOverflow,
                    node.Min == 1 && max == 1 ? child.UnitSteps : null);
            }
            default:
                return Estimate(1, 1, 1);
        }
    }

    private static CodePointRange[] EdgeQuantifiedChars(RegexNode node, bool leading,
        Func<int, int?, RegexNode, CodePointRange[]?> extract)
    {
        switch (node.Kind)
        {
            case RegexNodeKind.Empty:
            case RegexNodeKind.CharSet:
            case RegexNodeKind.Anchor:
            case RegexNodeKind.Lookahead:
                return EmptyRanges;
            case RegexNodeKind.Group:
                return EdgeQuantifiedChars(node.Child!, leading, extract);
            case RegexNodeKind.Repeat:
                if (node.Max == 0) return EmptyRanges;
                var extracted = extract(node.Min, node.Max, node.Child!);
                return extracted ?? EdgeQuantifiedChars(node.Child!, leading, extract);
            case RegexNodeKind.Alt:
                return NormalizeRanges(node.Items.SelectMany(item => EdgeQuantifiedChars(item, leading, extract)));
            case RegexNodeKind.Concat:
                var result = new List<CodePointRange>();
                if (leading)
                {
                    foreach (var item in node.Items)
                    {
                        result.AddRange(EdgeQuantifiedChars(item, true, extract));
                        if (!Nullable(item)) break;
                    }
                }
                else
                {
                    for (var i = node.Items.Length - 1; i >= 0; i--)
                    {
                        result.AddRange(EdgeQuantifiedChars(node.Items[i], false, extract));
                        if (!Nullable(node.Items[i])) break;
                    }
                }
                return NormalizeRanges(result);
            default:
                return EmptyRanges;
        }
    }

    private static CodePointRange[]? ExtractUnbounded(int min, int? max, RegexNode child) =>
        max is null ? Chars(child) : null;

    private static CodePointRange[]? ExtractLeadingLargeBounded(int min, int? max, RegexNode child) =>
        max is null ? EmptyRanges : max - min > MaxAdjacentBoundedSpan ? First(child) : null;

    private static CodePointRange[]? ExtractTrailingLargeBounded(int min, int? max, RegexNode child) =>
        max is null ? EmptyRanges : max - min > MaxAdjacentBoundedSpan ? Last(child) : null;

    private static bool ConcatHasAdjacentOverlap(RegexNode[] items)
    {
        for (var i = 0; i < items.Length; i++)
        {
            var trailUnbounded = EdgeQuantifiedChars(items[i], false, ExtractUnbounded);
            var trailLargeBounded = EdgeQuantifiedChars(items[i], false, ExtractTrailingLargeBounded);
            if (trailUnbounded.Length == 0 && trailLargeBounded.Length == 0) continue;
            for (var j = i + 1; j < items.Length; j++)
            {
                var leadUnbounded = EdgeQuantifiedChars(items[j], true, ExtractUnbounded);
                if (trailUnbounded.Length > 0)
                {
                    if (leadUnbounded.Length > 0 && Overlap(trailUnbounded, leadUnbounded)) return true;
                    var leadLargeBounded = EdgeQuantifiedChars(items[j], true, ExtractLeadingLargeBounded);
                    if (leadLargeBounded.Length > 0 && Overlap(trailUnbounded, leadLargeBounded)) return true;
                }
                if (trailLargeBounded.Length > 0 && leadUnbounded.Length > 0 && Overlap(trailLargeBounded, leadUnbounded))
                    return true;
                if (!Nullable(items[j])) break;
            }
        }
        return false;
    }

    private static bool HasAdjacentOverlap(RegexNode node)
    {
        switch (node.Kind)
        {
            case RegexNodeKind.Empty:
            case RegexNodeKind.CharSet:
            case RegexNodeKind.Anchor:
                return false;
            case RegexNodeKind.Group:
            case RegexNodeKind.Lookahead:
            case RegexNodeKind.Repeat:
                return HasAdjacentOverlap(node.Child!);
            case RegexNodeKind.Concat:
                return ConcatHasAdjacentOverlap(node.Items) || node.Items.Any(HasAdjacentOverlap);
            case RegexNodeKind.Alt:
                return node.Items.Any(HasAdjacentOverlap);
            default:
                return false;
        }
    }

    private static bool HasAnyQuantifier(RegexNode node)
    {
        switch (node.Kind)
        {
            case RegexNodeKind.Empty:
            case RegexNodeKind.CharSet:
            case RegexNodeKind.Anchor:
                return false;
            case RegexNodeKind.Group:
            case RegexNodeKind.Lookahead:
                return HasAnyQuantifier(node.Child!);
            case RegexNodeKind.Repeat:
                if (node.Max == 0) return false;
                if (node.Min == 1 && node.Max == 1) return HasAnyQuantifier(node.Child!);
                return true;
            case RegexNodeKind.Concat:
            case RegexNodeKind.Alt:
                return node.Items.Any(HasAnyQuantifier);
            default:
                return false;
        }
    }

    private static string? SingleQuantifierBudgetReason(RegexNode node)
    {
        var count = 0;
        RegexNode? singleRepeat = null;
        void Walk(RegexNode current)
        {
            if (count > 1) return;
            switch (current.Kind)
            {
                case RegexNodeKind.Empty:
                case RegexNodeKind.CharSet:
                case RegexNodeKind.Anchor:
                    return;
                case RegexNodeKind.Group:
                case RegexNodeKind.Lookahead:
                    Walk(current.Child!);
                    return;
                case RegexNodeKind.Repeat:
                    if (current.Max == 0) return;
                    if (current.Min == 1 && current.Max == 1)
                    {
                        Walk(current.Child!);
                        return;
                    }
                    count++;
                    singleRepeat = current;
                    return;
                case RegexNodeKind.Concat:
                    foreach (var item in current.Items)
                    {
                        Walk(item);
                        if (count > 1) return;
                    }
                    return;
                case RegexNodeKind.Alt:
                {
                    var maxBranchCount = 0;
                    RegexNode? candidate = null;
                    foreach (var branch in current.Items)
                    {
                        var previousCount = count;
                        var previousRepeat = singleRepeat;
                        count = 0;
                        singleRepeat = null;
                        Walk(branch);
                        if (count > maxBranchCount)
                        {
                            maxBranchCount = count;
                            candidate = singleRepeat;
                        }
                        count = previousCount;
                        singleRepeat = previousRepeat;
                    }
                    count += maxBranchCount;
                    if (count == 1 && singleRepeat is null) singleRepeat = candidate;
                    return;
                }
            }
        }
        Walk(node);
        if (count != 1 || singleRepeat is null) return null;
        if (ContainsOverlappingAlt(singleRepeat.Child!)) return OverlappingAlternationToken;
        if (HasAnyQuantifier(singleRepeat.Child!)) return NestedQuantifierToken;
        return null;
    }

    private static string? CheckSafety(string pattern, RegexNode tree)
    {
        if (CountCodePoints(pattern) > MaxPatternCodePoints) return "PATTERN_TOO_LONG";
        if (HasNestedLookahead(tree, false)) return UnsupportedToken;
        if (HasNestedQuantifier(tree)) return NestedQuantifierToken;
        if (HasOverlappingAlternation(tree, 1)) return OverlappingAlternationToken;
        var root = AnalyzeWork(tree, EmptyRanges, false);
        if (root.AmbiguousRepeat) return NestedQuantifierToken;
        if (root.SingleQuantifierOverflow is not null) return root.SingleQuantifierOverflow;
        if (HasAdjacentOverlap(tree)) return AdjacentOverlapToken;
        var startFactor = HasStartAnchor(tree) ? 1 : MaxValueCodePoints;
        var totalWork = SatMul(startFactor, root.Work, MaxBacktrackWork);
        if (root.BoundedChoices > MaxBoundedChoices || totalWork > MaxBacktrackWork)
            return SingleQuantifierBudgetReason(tree) ?? AdjacentOverlapToken;
        return null;
    }
}
