// Exact, case-sensitive wire names. Example: definition[EnvelopeKeys.CatalogId].
using A2UI.WinUI.Expressions;

namespace A2UI.WinUI.Protocol;

internal static class ProtocolVersions
{
    internal const string V08 = "v0.8";
    internal const string V09 = "v0.9";
    internal const string V091 = "v0.9.1";
    internal const string V1 = "1.0";
}

internal static class EnvelopeKeys
{
    internal const string Prefix = "@";
    internal const string CatalogId = Prefix + "catalogId";
    internal const string Call = Prefix + "call";
    internal const string Path = Prefix + "path";
    internal const string Index = Prefix + "index";
    internal const string Metadata = Prefix + "metadata";
    internal const string Checks = Prefix + "checks";
    internal const string Accessibility = Prefix + "accessibility";

    internal static IReadOnlyList<(string Field, string Annotation)> ComponentAnnotations { get; } =
        new[] { CatalogId, Metadata, Accessibility, Checks }.Select(key => (key[Prefix.Length..], key)).ToArray();

    internal static bool Reserved(string name) => name.StartsWith(Prefix, StringComparison.Ordinal);
    internal static bool Escaped(string name) => name.StartsWith(Prefix + Prefix, StringComparison.Ordinal);
}

internal enum EnvelopeOperation
{
    CreateSurface,
    UpdateComponents,
    UpdateDataModel,
    DeleteSurface,
    CallRendererFunction,
    AgentFunctionResponse,
}

internal static class CallerPolicy
{
    internal static Callers Parse(string? value) =>
        TryParse(value) ?? throw new FormatException("Invalid allowedCallers");

    internal static Callers? TryParse(string? value) => value switch
    {
        null or "rendererOnly" => Callers.RendererOnly,
        "agentOnly" => Callers.AgentOnly,
        "rendererOrAgent" => Callers.Both,
        _ => null,
    };
}
