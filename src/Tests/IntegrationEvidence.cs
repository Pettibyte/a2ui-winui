// Both standalone runners use the same source manifest and exact imported JSON bytes.
// Example: IntegrationEvidence.Cases(root, "contract") yields the contract-owned scenarios.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class IntegrationEvidence
{
    internal static int AcceptedRows(string projection) =>
        JsonNode.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "acceptance.lock.json")))!
            ["projections"]![projection]!.GetValue<int>();

    internal static string Source()
    {
        const string prefix = "A2UISource/";
        static Dictionary<string, string> Manifest(Type type) => type.Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>()
            .Where(item => item.Key.StartsWith(prefix, StringComparison.Ordinal))
            .ToDictionary(item => item.Key[prefix.Length..].Replace('\\', '/'), item => item.Value!.ToLowerInvariant());
        var entries = Manifest(typeof(IntegrationEvidence));
        var renderer = Manifest(typeof(A2UI.WinUI.Hosting.A2UIRouter));
        var expected = entries.Where(p => !p.Key.StartsWith("Tests/", StringComparison.Ordinal) &&
            !p.Key.StartsWith("Sample/", StringComparison.Ordinal));
        if (renderer.Count == 0 || !expected.OrderBy(p => p.Key).SequenceEqual(renderer.OrderBy(p => p.Key)))
            throw new InvalidOperationException("Renderer and runner build manifests differ.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in entries.Keys.Order(StringComparer.Ordinal))
            hash.AppendData(Encoding.UTF8.GetBytes(entries[path] + "  " + path + "\n"));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    internal static IEnumerable<(int Ordinal, string Digest, string Suite, JsonObject Test)> Cases(string root, string runner)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "integrated.json")));
        int ordinal = -1;
        foreach (var row in document.RootElement.EnumerateArray())
        {
            ordinal++;
            if (row.GetProperty("runner").GetString() != runner) continue;
            var digest = SHA256.HashData(Encoding.UTF8.GetBytes(row.GetRawText()));
            yield return (ordinal, Convert.ToBase64String(digest), row.GetProperty("suite").GetString()!, JsonNode.Parse(row.GetProperty("case").GetRawText())!.AsObject());
        }
    }
}
