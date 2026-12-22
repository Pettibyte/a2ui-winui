// Identify JsonNode theory rows without changing the accepted xUnit test names.
// Example: CardInput.Record(output, "numeric", "cases.json", row).
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

internal static class CardInput
{
    internal static void Record(ITestOutputHelper output, string card, string file, JsonNode input)
    {
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", card, file));
        var rows = JsonNode.Parse(bytes)!.AsArray();
        var index = Enumerable.Range(0, rows.Count).Single(i => JsonNode.DeepEquals(rows[i], input));
        output.WriteLine(new Receipt.CardInput(card, Convert.ToHexStringLower(SHA256.HashData(bytes)), index).Json());
    }
}
