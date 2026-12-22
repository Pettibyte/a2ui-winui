using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Xunit;

public sealed class CatalogFixtureTests
{
    [Fact]
    public void StandardExportMatchesReviewedBytesAndInventory()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "CopilotKit");
        var pin = JsonNode.Parse(File.ReadAllBytes(Path.Combine(directory, "source.lock.json")))!;
        var bytes = File.ReadAllBytes(Path.Combine(directory, "standard-catalog.json"));
        Assert.Equal(pin["sha256"]!.GetValue<string>(), Convert.ToHexStringLower(SHA256.HashData(bytes)));

        var document = JsonNode.Parse(bytes)!;
        Assert.Equal("1.0", document["protocolVersion"]!.GetValue<string>());
        Assert.Equal(pin["catalogId"]!.GetValue<string>(), document["catalogId"]!.GetValue<string>());
        foreach (var kind in new[] { "components", "functions" })
        {
            var expected = pin[kind]!.AsArray().Select(n => n!.GetValue<string>());
            Assert.Equal(expected, document[kind]!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
        }
    }
}
