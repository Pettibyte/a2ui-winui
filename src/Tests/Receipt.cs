// Shared by the two test executables only. Example: new Receipt.Passed(suite, name).Json().
using System.Text.Json;

internal abstract record Receipt(string Type)
{
    public int Version => 1;

    internal string Json() => JsonSerializer.Serialize(this, GetType(), JsonSerializerOptions.Web);

    internal sealed record CardInput(string Card, string Sha256, int Index) : Receipt("cardInput");
    internal sealed record Renderer(string Sha256) : Receipt("renderer");
    internal sealed record ContractSource(string Sha256) : Receipt("contractSource");
    internal sealed record ContractWhole(int Ordinal, string Digest) : Receipt("contractWhole");
    internal sealed record Indexed(int Ordinal, string Name) : Receipt("indexed");
    internal sealed record Binding(int Ordinal, string Name, string Digest) : Receipt("binding");
    internal sealed record Arguments(string Suffix, string[] Checks) : Receipt("arguments");
    internal sealed record ContractCase(string Suite, string Name) : Receipt("contractCase");
    internal sealed record Parse(string File) : Receipt("parse");
    internal sealed record Schema(string File) : Receipt("schema");
    internal sealed record Passed(string Suite, string Name) : Receipt("passed");
    internal sealed record Check(string Id) : Receipt("check");
    internal sealed record Probe(string Id, string Subject, string Substitute) : Receipt("probe");
    internal sealed record Accessibility(string Name) : Receipt("accessibility");
    internal sealed record Boundary(string Name) : Receipt("boundary");
    internal sealed record Shared(string Name, string Assertion, string Sha256) : Receipt("shared");
    internal sealed record Example(string File, string State, string[] Errors, bool Mounted) : Receipt("example");
    internal sealed record Rendered(string File, string Sha256) : Receipt("rendered");
    internal sealed record AgentWire(string Sha256) : Receipt("agentWire");
    internal sealed record Conversations(string Sha256) : Receipt("conversations");
    internal sealed record Transcript(string Name, string Mode, int Turns) : Receipt("transcript");
    internal sealed record Whole(int Ordinal, string Digest, string Status) : Receipt("whole");
    internal sealed record Composed(int Ordinal, string Digest, string Status) : Receipt("composed");
    internal sealed record Production(string Sha256) : Receipt("production");
    internal sealed record Lifetime() : Receipt("lifetime");
    internal sealed record Fixtures(string Sha256) : Receipt("fixtures");
    internal sealed record Completed(string Sha256) : Receipt("completed");
}
