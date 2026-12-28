// Parse formatString templates without executing calls. Example: ExpressionTemplate.Parse("Hi ${/name}").
using A2UI.WinUI.Protocol;
using System.Globalization;
using System.Text;

namespace A2UI.WinUI.Expressions;

internal abstract record Expression;
internal sealed record Literal(object? Value) : Expression;
internal sealed record Reference(string Path) : Expression;
internal sealed record Invocation(string Name, IReadOnlyDictionary<string, Expression> Arguments) : Expression;

/// <summary>Bounded, single-pass parser. Catalog and scope resolution belong to evaluation.</summary>
internal sealed class ExpressionTemplate(string input)
{
    private const int MaxDepth = 100;
    private const int MaxNodes = 4096;
    private const int MaxLength = 65536;
    private int _position;
    private int _remaining = MaxNodes;
    private char Current => _position < input.Length ? input[_position] : '\0';

    internal static IReadOnlyList<Expression> Parse(string input)
    {
        if (input.Length > MaxLength) throw new FormatException("Template is too long.");
        return new ExpressionTemplate(input).Parts();
    }

    private bool Take(string token)
    {
        if (!input.AsSpan(_position).StartsWith(token, StringComparison.Ordinal)) return false;
        _position += token.Length;
        return true;
    }

    private void Space()
    {
        while (char.IsWhiteSpace(Current)) _position++;
    }

    private List<Expression> Parts()
    {
        var parts = new List<Expression>();
        var text = new StringBuilder();
        void Flush()
        {
            if (text.Length == 0) return;
            parts.Add(new Literal(text.ToString()));
            text.Clear();
        }
        while (_position < input.Length)
        {
            if (Take("\\${")) text.Append("${");
            else if (Take("${"))
            {
                var item = Interpolation(1);
                if (item is Literal { Value: string value }) text.Append(value);
                else if (item is Literal { Value: null }) { } // Null interpolation contributes no text.
                else { Flush(); parts.Add(item); }
            }
            else text.Append(input[_position++]);
        }
        Flush();
        return parts;
    }

    private Expression Interpolation(int depth)
    {
        var result = Value(depth);
        Space();
        if (!Take("}")) throw new FormatException(_position == input.Length ? "Unclosed interpolation" : "Unexpected characters");
        return result;
    }

    private Expression Value(int depth)
    {
        if (depth > MaxDepth) throw new FormatException("Max recursion depth exceeded.");
        if (--_remaining < 0) throw new FormatException("Too many expressions.");
        Space();
        if (Take("${")) return Interpolation(depth + 1);
        if (Current is '\'' or '"') return new Literal(Quoted());
        var start = _position;
        if (Current is '+' or '-') _position++;
        if (char.IsAsciiDigit(Current) || Current == '.' && _position + 1 < input.Length && char.IsAsciiDigit(input[_position + 1]))
            return Number(start);
        _position = start;
        var system = Take(EnvelopeKeys.Prefix);
        while (_position < input.Length && Rune.TryGetRuneAt(input, _position, out var rune) &&
            (Continue(rune) || rune.Value is '/' or '.' or '-' or '~')) _position += rune.Utf16SequenceLength;
        var token = input[start.._position];
        Space();
        if (Take("("))
        {
            if (!Identifier(system ? token[1..] : token)) throw new FormatException("Invalid function name");
            return new Invocation(token, Arguments(depth));
        }
        if (system || token.Length == 0) throw new FormatException("Unexpected characters");
        return token switch
        {
            "true" => new Literal(true), "false" => new Literal(false), "null" => new Literal(null),
            _ => new Reference(token),
        };
    }

    private Dictionary<string, Expression> Arguments(int depth)
    {
        var args = new Dictionary<string, Expression>(StringComparer.Ordinal);
        Space();
        while (!Take(")"))
        {
            if (Current == ':') throw new FormatException("Expected argument name before ':'");
            var start = _position;
            while (_position < input.Length && Rune.TryGetRuneAt(input, _position, out var rune) && Continue(rune)) _position += rune.Utf16SequenceLength;
            var key = input[start.._position];
            Space();
            if (!Identifier(key) || !Take(":")) throw new FormatException("Expected ':' after argument name");
            if (!args.TryAdd(key, Value(depth + 1))) throw new FormatException("Duplicate argument.");
            Space();
            if (Take(")")) break;
            if (!Take(",")) throw new FormatException("Expected ')' after function arguments");
            Space();
        }
        return args;
    }

    internal static bool Identifier(string name) => Protocol.Identifier.Valid(name);
    private static bool Continue(Rune rune) => Protocol.Identifier.Continue(rune);

    private Literal Number(int start)
    {
        while (char.IsAsciiDigit(Current) || Current is '.' or 'e' or 'E' or '+' or '-') _position++;
        if (!double.TryParse(input.AsSpan(start, _position - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            throw new FormatException("Invalid number literal");
        if (!double.IsFinite(value)) throw new FormatException("Number out of range");
        return new Literal(value);
    }

    private string Quoted()
    {
        var quote = input[_position++];
        var value = new StringBuilder();
        while (_position < input.Length)
        {
            var c = input[_position++];
            if (c == quote) return value.ToString();
            if (c == '\\' && _position < input.Length)
                c = input[_position++] switch { 'n' => '\n', 'r' => '\r', 't' => '\t', var escaped => escaped };
            value.Append(c);
        }
        throw new FormatException("Unclosed string.");
    }
}
