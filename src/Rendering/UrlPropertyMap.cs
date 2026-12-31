using System.Collections.ObjectModel;
using A2UI.WinUI.Protocol;

namespace A2UI.WinUI.Rendering;

internal static class UrlPropertyMapSnapshot
{
    internal static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>> Empty =
        new ReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>>(
            new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>>());

    internal static IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>> Capture(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>>? input)
    {
        if (input is null || input.Count == 0) return Empty;

        var catalogs = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>>(StringComparer.Ordinal);
        foreach (var (catalogId, components) in input)
        {
            if (string.IsNullOrWhiteSpace(catalogId))
                throw new ArgumentException("URL property catalog IDs must not be empty.", nameof(input));
            if (components is null)
                throw new ArgumentException("URL property component maps must not be null.", nameof(input));

            var componentMap = new Dictionary<string, IReadOnlyDictionary<string, UrlContext?>>(StringComparer.Ordinal);
            foreach (var (component, properties) in components)
            {
                if (string.IsNullOrEmpty(component) || !Identifier.Valid(component))
                    throw new ArgumentException("URL property component names must be valid identifiers.", nameof(input));
                if (properties is null)
                    throw new ArgumentException("URL property maps must not be null.", nameof(input));

                var propertyMap = new Dictionary<string, UrlContext?>(StringComparer.Ordinal);
                foreach (var (property, context) in properties)
                {
                    if (string.IsNullOrEmpty(property) || !Identifier.Valid(property))
                        throw new ArgumentException("URL property overrides must use top-level property identifiers.", nameof(input));
                    var normalized = context == UrlContext.None ? null : context;
                    if (normalized is not null && normalized is not (UrlContext.Media or UrlContext.Navigation or UrlContext.Embed))
                        throw new ArgumentException("URL property contexts must be media, navigation, embed, none, or null.", nameof(input));
                    propertyMap.Add(property, normalized);
                }
                componentMap.Add(component, new ReadOnlyDictionary<string, UrlContext?>(propertyMap));
            }
            catalogs.Add(catalogId, new ReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>(componentMap));
        }

        return new ReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>>(catalogs);
    }

    internal static IReadOnlyDictionary<string, UrlContext?>? ForComponent(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>>? map,
        string catalogId,
        string component)
    {
        if (map is null || !map.TryGetValue(catalogId, out var components)) return null;
        return components.TryGetValue(component, out var properties) ? properties : null;
    }
}
