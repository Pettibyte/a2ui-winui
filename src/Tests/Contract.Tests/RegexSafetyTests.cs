using A2UI.WinUI.Expressions;
using Xunit;

public sealed class RegexSafetyTests
{
    private static void Rejected(string pattern, string token)
    {
        var error = Assert.Throws<FormatException>(() => RestrictedRegex.Matches(pattern, ""));
        Assert.Equal(token, error.Message);
    }

    private static void Accepted(string pattern) => _ = RestrictedRegex.Matches(pattern, "");

    [Fact]
    public void PortableGrammarAcceptsAndRejectsTheSpecifiedSyntax()
    {
        string[] valid =
        [
            "", "abc", @"^[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}$",
            @"^(?:cat|dog)s?$", @"^(?=.*[A-Z])(?=.*\d)[A-Za-z\d]{8,}$", @"^(?!.*\s).+$",
            @"^\d{3}-\d{4}$", @"^[\x20-\x7E\u00A0-\u00FF]+$", @"^\u{1F600}+$",
            @"\bword\b", @"\Binner\B", @"[\b]", @"\0", @"[\0-\x1F]", @"[-a-z]", @"[a-z-]",
            @"[^0-9]", @"a*?b+?c??d{1,3}?e{2,}?", @"\t\n\v\f\r",
            @"\^\$\\\.\*\+\?\(\)\[\]\{\}\|\/", @"[\-]",
        ];
        foreach (var pattern in valid) Accepted(pattern);

        string[] unsupported =
        [
            @"(a)\1", @"(a)(b)\2", @"\k<id>", @"(?<=a)b", @"(?<!a)b", @"(?<id>\w+)",
            @"(?i)abc", @"(?m)^abc$", @"\p{L}", @"\P{N}", @"\cA", @"\01", @"\1", @"\a", @"\-",
            @"[a&&b]", @"[a--b]", @"[[a-z]]", @"[\B]", "a{", "a{invalid}", "a{1,x}", "{", "}", "]",
            "^*", "$+", @"\b?", "(?=a)+", "(?!a)*", "a++", "a*+", @"\uD800", @"\u{DFFF}",
            "\uD800", "\uDC00", "(?=a(?=b))", "^.*(?=a.*(?=a.*(?=a.*b)))$",
        ];
        foreach (var pattern in unsupported) Rejected(pattern, "UNSUPPORTED_SYNTAX");

        string[] malformed =
        [
            "[invalid(", "(unclosed", "(?:unclosed", "abc)", @"[z-a]", @"[\d-z]", "a{5,2}",
            "*abc", "+abc", "?abc", @"abc\", @"\xGG", @"\u123G", @"\u{}", @"\u{110000}",
            "a{65536}", "a{0,65536}",
        ];
        foreach (var pattern in malformed) Rejected(pattern, "UNSUPPORTED_SYNTAX");
    }

    [Fact]
    public void HardenedRepetitionRulesRejectAmbiguousAndExcessiveRepeats()
    {
        string[] rejected =
        [
            "(a+)+", "(a*)*", "(a+)*", "(a*){2,5}", "(?:a+){2}", "([a-z]*)*", "(a|b+)+",
            "((?:a+))+", @"(\d+){2,}", "(a?){1000}a{1000}", "(a?){500}a{500}",
            "(?:a?){1000}a{1000}", "((a?)){1000}a{1000}", "(a?b?){100}a{1000}",
            "(a|b?){1000}a{1000}", "(a|){1000}a{1000}", "(a|){30}", "(a{0,2}){2}",
            "((?:a?){1}){2}", "(a?){1000,}a{1000}", "(a?){500,}a{500}", "(a?){19,}b",
            "(a?a?)+c", "(a{0,2})+b", "(a?)+", "(a?)*", "(?:){65535}", "(?:)+",
            "(a{1,2})+", "^(a{1,2}){30}$", "^(?:a?a)+$", "^(?:aa?)+$", "^(?:a?ba?)+$",
            "^(?:a?ba?){30}$", "^(?:a?a?b)+$", "^(?:a{1,2}|b)+$", "^(?:a{1,2}b?){30}$",
            "((?:a{1,2}b){1,4})+", "^(?:a{1,2}){11,12}a$", "(?:){17}",
        ];
        foreach (var pattern in rejected) Rejected(pattern, "NESTED_QUANTIFIER");

        string[] accepted =
        [
            "(?:ab+)?c", "(a+){0,1}", @"(\d{1,3}){1,4}", @"(?:\d{2,4}){2}", "(?:ab?){3}c",
            "(?:ab?){0,2}", "(?:ab?)+c", "(?:a?b)+c", "(a|b){2,4}", "(a?){1}", "(a?){0,1}",
            "((?=a?)){2}", "(?:^^){2}", "(|){2}", "(a{0}){2}", @"^(\d{1,3}\.){3}\d{1,3}$",
            @"^([0-9a-fA-F]{4}:){7}[0-9a-fA-F]{4}$", @"^([a-z0-9]{1,63}\.)+[a-z]{2,63}$",
            "(?:){16}",
        ];
        foreach (var pattern in accepted) Accepted(pattern);
    }

    [Fact]
    public void HardenedAlternationRulesEnforceBoundedChoiceBudgets()
    {
        string[] rejected =
        [
            "(a|ab)+", "(a|ab)*c", @"(\d|[0-5])+", @"(\w|\d)+", "([a-m]|[g-z])*",
            "^(a|a){1,1000}$", "^(a|a){30}$", "(a|aa){1000}b", "(a|ab){13}", "^(x(a|a))+$",
            "^(a(b|b)){30}$", "^(?:a(?:b|bc)){30}$", "^(?:a|ab){11,12}a$", "^(?:a|ab|c){8}$",
            "(?:a|ab|ac|ad){6}a", "(?:a{1,5}b|a{1,5}c){11}",
        ];
        foreach (var pattern in rejected) Rejected(pattern, "OVERLAPPING_ALTERNATION");

        string[] accepted =
        [
            "(a|b)*c", "(cat|dog)+", "(a|ab)", "(a|ab)?", @"(\d|[a-f])+",
            "^(?:foo|bar|baz){1,5}$", "^(?:ab|ac){1,2}$", "^(?:a|ab){11,12}$", "^(?:a|ab){11,12}c$",
            "^(AL|AK|AZ|AR|CA|CO|CT|DE|FL|GA|HI|ID|IL|IN|IA|KS|KY|LA|ME|MD|MA|MI|MN|MS|MO|MT|NE|NV|NH|NJ|NM|NY|NC|ND|OH|OK|OR|PA|RI|SC|SD|TN|TX|UT|VT|VA|WA|WV|WI|WY)$",
            "^(01|02|03|04|05|06|07|08|09|10|11|12|13|14|15|16|17|18|19|20|21|22|23|24|25|26|27|28|29|30|31)$",
        ];
        foreach (var pattern in accepted) Accepted(pattern);
    }

    [Fact]
    public void HardenedWorkRulesRejectChainedAndLookaheadBacktracking()
    {
        string[] rejected =
        [
            @"\d+\d+", ".*.*", @"\d+\s*\d+", @"\w+\d+", "a+a+", ".*a?.*", @"\s*.*",
            @"(\d+)(\d+)", @"\d+\b\d+", "(?:a+b?)(?:a+b?)c", "(?:x|a+)(?:y|a+)b",
            "^(?:^a+)(?:a+$)", "^a+(a{1,4096})?b$", "^a+a{1,4096}b$", "^a+a{0,65}b$",
            "^a{1,4096}a+b$", "^(?:x+|a{1,4096})a+b$", "^(?:a{1,4096}x*)a+b$",
            "^(?:x+|a{1,4096})(?:y+|a+)b$", "^(?:ab)+(?:ab){0,100}c$", "^(?:ab){0,100}(?:ab)+c$",
            "^(?:[a-z]-?){0,65}[a-z]+$", "^.*a.*a.*a.*b$", "(?:.*a)(?:.*a)(?:.*a)b",
            "^(?=.*a.*a.*a.*b).*$", @"^.*@.*\..*$", "^a+aa+aa+b$", "^a+aa+aa+$", ".*a.*b",
            ".*?a.*?b", "[ab]+a[ab]+c", "a+aa+b", "a{1,2000}a{1,2000}b", "a{1,64}a{1,64}a{1,64}b",
            "(?:a{1,64}){2}a{1,64}b", "(?=.*a.*b).*", "(?=.*a.*b)^", "^.*a.*a{1,64}b$",
            "^a+a{1,64}a{1,64}a{1,64}c$", "^.*a.*" + string.Concat(Enumerable.Repeat("a?", 12)) + "ab$",
            "^.*a.*" + string.Concat(Enumerable.Repeat("(a|.)", 11)) + "b$", "^.*a.*(a{1,64}){2}b$",
            "^.*a.*aa{1,4096}b$", "^.*(?:a|aa){12}z$", "^a+aa{1,4096}a{1,4096}b$",
            "^.*(?=.*a.*b)a$", "^.*(?=.*a.*b)$", "^.*a.*(?=.*a.*b)a$", "^.*(?=[a-z]+a[a-z]+c)a$",
            @"^.*(?=.*a.*\d)a$", "^.*a.*(?=a{1,2000}a{1,2000}b)a$",
            "^" + string.Concat(Enumerable.Repeat("a?", 25)) + string.Concat(Enumerable.Repeat("a", 25)) + "$",
            "^" + string.Concat(Enumerable.Repeat("(a|.)", 22)) + "b$",
            "^.*a.*" + string.Concat(Enumerable.Repeat("(a|b)", 45)) + "$",
            ".*" + string.Concat(Enumerable.Repeat("(a|b)", 45)) + "$",
            "^.*a.*" + string.Concat(Enumerable.Repeat("(?:a|b)", 30)) + "$",
            "^.*a.*" + string.Concat(Enumerable.Repeat("(?=a)", 45)) + "$",
            "^.*a.*" + string.Concat(Enumerable.Repeat("a", 240)) + "$",
            ".*" + string.Concat(Enumerable.Repeat("a", 240)) + "$",
            "^.*a.*" + string.Concat(Enumerable.Repeat("(?:aaaaaaaaaaaaaaa)", 12)) + "$",
            "^a{1,2000}a{1,2000}a{1,2000}b$", "^a{1,100}a{1,100}a{1,100}b$",
        ];
        foreach (var pattern in rejected) Rejected(pattern, "ADJACENT_OVERLAP");

        string[] accepted =
        [
            @"\w+\s+\w+", @"^[a-z]+@[a-z]+\.com$", @"^(?=.*\d).{8,}$", @"\d+-\d+", @"[a-z]+\d+",
            @"^https?:\/\/[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}(?:\/[^\s]*)?$",
            @"^https?:\/\/[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}(?:\/[^\s]{1,200})?$",
            @"^[0-9]+(?:\.[0-9]{1,20})?$", @"^[0-9]+(?:\.[0-9]{1,100})?$", @"^[a-z]+(?:-[a-z0-9]{1,100})?$",
            @"^(?:[a-z]{1,100}-)[a-z]+$", @"^(?:[a-z]{1,100}-){0,65}[a-z]+$", "^a+(?:b.{1,100})?$",
            "^a+(?:ba){0,65}$", "^a+a{1,65}b$", "^.*(?:foo|bar|baz){1,5}$", "a+(?:a(?:a{0,100}){0})b",
            @"^.{1,4096}\.pdf$", @"^[^@\s]+@[^@\s]+\.[^@\s]+$", ".*abcd", "foo.*bar", "^.*foo.*bar$",
            "^.*foo.*(?:a)(?:b)(?:c)(?:d)$", @"^.*@.*\.com$", @"^https?:\/\/.*\/.*\.pdf$",
            @"^https?:\/\/[a-zA-Z0-9.-]+\.[a-zA-Z0-9.-]+\.com$", "^(?=.*foo.*bar).*$",
            "^(?=.*a.*b)(?=.*c.*d).*$", @"^\+?[0-9]{1,3}[-.\s]?\(?[0-9]{3}\)?[-.\s]?[0-9]{3}[-.\s]?[0-9]{4}$",
            @"^(?=.*[A-Z])(?=.*[a-z])(?=.*\d)(?=.*[@$!%*?&]).{8,}$",
        ];
        foreach (var pattern in accepted) Accepted(pattern);
    }

    [Fact]
    public void UnanchoredDisjointAlternationMatchesAtValueLimitWithoutExhaustingWork()
    {
        // Each branch consumes exactly one distinct character. The safety analyzer
        // accepts this repeat and the value is exactly at the 4,096-code-point limit.
        // Leave the pattern unanchored so search starts at every input position.
        // Adding ^ would reduce the initial set to one position and hide the bug.
        //
        // After one iteration, every possible end position (1 through 4,096)
        // already satisfies the minimum of one. Reprocessing those positions
        // produces successively smaller subsets of the same answers. Charging
        // the group, alternation and six branches for each subset exhausts the
        // work budget. A valid match must return true without REGEX_WORK_LIMIT.
        Assert.True(RestrictedRegex.Matches("(a|b|c|d|e|f)+", new string('a', 4096)));
    }

    [Theory]
    [InlineData(@"^[\uD7FF-\uE000]$", true)]
    [InlineData(@"^[^\uD7FF-\uE000]$", false)]
    public void RangeSpanningSurrogateBlockMatchesWebForLoneSurrogate(string pattern, bool expected)
    {
        // Both range endpoints are legal Unicode scalars immediately outside
        // the surrogate block. The pattern contains only ASCII escape syntax.
        // Only the input contains an unpaired UTF-16 code unit.
        //
        // Web's RegExp in Unicode mode includes that code unit in the positive
        // range and excludes it from the negated class. Normalizing the range
        // into scalar intervals drops the entire block, so matching must retain
        // its original membership separately and apply negation exactly once.
        Assert.Equal(expected, RestrictedRegex.Matches(pattern, "\uD800"));
    }

    [Fact]
    public void RegexMatchingPreservesUnicodeSearchAndValueBoundaries()
    {
        Assert.False(RestrictedRegex.Matches(@"^abc$", "abc\n"));
        Assert.False(RestrictedRegex.Matches(@"^\d+$", "١٢٣"));
        Assert.False(RestrictedRegex.Matches(@"^\w+$", "café"));
        Assert.False(RestrictedRegex.Matches("^a.b$", "a\nb"));
        Assert.False(RestrictedRegex.Matches("^abc$", "ABC"));
        Assert.False(RestrictedRegex.Matches(@"\b", "é"));
        Assert.True(RestrictedRegex.Matches("abc", "xxabcxx"));
        Assert.True(RestrictedRegex.Matches("^.$", "😀"));
        Assert.True(RestrictedRegex.Matches(@"^\u{1F600}+$", "😀😀"));
        Assert.True(RestrictedRegex.Matches(@"^[\b]$", "\b"));
        Assert.True(RestrictedRegex.Matches("^$", ""));
        Assert.True(RestrictedRegex.Matches("a*", ""));
        Assert.True(RestrictedRegex.Matches("a{2}", "aa"));
        Assert.False(RestrictedRegex.Matches("a{2}", "a"));
        Assert.True(RestrictedRegex.Matches(@"^(?=.*\d).{8,}$", "abcdefg1"));
        Assert.False(RestrictedRegex.Matches(@"^(?=.*\d).{8,}$", "abcdefgh"));
        Assert.True(RestrictedRegex.Matches(@"\bcat\b", "a cat!"));
        Assert.True(RestrictedRegex.Matches(@"\bcat\b", "écat"));
        Assert.True(RestrictedRegex.Matches(@"^\w+$", "foo_1"));
        Assert.True(RestrictedRegex.Matches(@"^\d+$", "123"));
        Assert.True(RestrictedRegex.Matches(@"^\u{00000041}$", "A"));
        Assert.True(RestrictedRegex.Matches(@"^[^\s]+$", "abc"));
        Assert.False(RestrictedRegex.Matches(@"^[^\s]+$", "a b"));
        Assert.True(RestrictedRegex.Matches("(a|b){2,4}", "ab"));
        Assert.True(RestrictedRegex.Matches("(?:ab?)+c", "ababc"));
        Assert.True(RestrictedRegex.Matches(@"^.*foo.*bar$", "xxfoo-middle-bar"));
        Assert.True(RestrictedRegex.Matches(@"^[a-z]+@[a-z]+\.com$", "a@b.com"));
        Assert.True(RestrictedRegex.Matches(@"^.{1,4096}\.pdf$", new string('a', 4090) + ".pdf"));
        Assert.True(RestrictedRegex.Matches("^.$", "\uD800"));
        Assert.False(RestrictedRegex.Matches("^.$", "\uD800\uD800"));
        Assert.False(RestrictedRegex.Matches(@"^\uFFFD$", "\uD800"));
        Assert.True(RestrictedRegex.Matches(@"^\uFFFD$", "\uFFFD"));
        Assert.True(RestrictedRegex.Matches(@"^[\s\S]$", "\uD800"));
        Assert.True(RestrictedRegex.Matches(@"^[^\s]$", "\uD800"));
        Assert.False(RestrictedRegex.Matches(@"^[^\S]$", "\uD800"));
        Assert.True(RestrictedRegex.Matches("^a+$", new string('a', 4096)));
        Assert.False(RestrictedRegex.Matches("a", new string('a', 4097)));
        Assert.True(RestrictedRegex.Matches("(?:){16}", ""));
    }
}
