// Both languages consume the same exact UTF-8 examples, including every native-only type.
using Xunit;

public class ReceiptTests
{
    [Fact]
    public void SerializerMatchesGoldenLines()
    {
        string sha = new('a', 64);
        string digest = new string('A', 43) + "=";
        Receipt[] examples =
        [
            new Receipt.CardInput("email", sha, 2),
            new Receipt.Renderer(sha),
            new Receipt.ContractSource(sha),
            new Receipt.ContractWhole(3, digest),
            new Receipt.Indexed(3, "example"),
            new Receipt.Binding(3, "example", digest),
            new Receipt.Arguments("example", ["first","second"]),
            new Receipt.ContractCase("core/example.yaml", "example"),
            new Receipt.Parse("sample.json"),
            new Receipt.Schema("sample.json"),
            new Receipt.Passed("core/example.yaml", "example"),
            new Receipt.Check("inline-text"),
            new Receipt.Probe("inline-text", "Text", "Card"),
            new Receipt.Accessibility("example"),
            new Receipt.Boundary("example"),
            new Receipt.Shared("example", "disclosure", sha),
            new Receipt.Example("sample.json", "created", [], true),
            new Receipt.Rendered("sample.json", sha),
            new Receipt.AgentWire(sha),
            new Receipt.Conversations(sha),
            new Receipt.Transcript("example", "express/single", 2),
            new Receipt.Whole(3, digest, "passed"),
            new Receipt.Composed(3, digest, "passed"),
            new Receipt.Production(sha),
            new Receipt.Lifetime(),
            new Receipt.Fixtures(sha),
            new Receipt.Completed(sha),
        ];
        var expected = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "golden.jsonl"));
        Assert.Equal(expected, examples.Select(row => row.Json()));
    }
}
