// ComponentGraph.Check validates a candidate adjacency list before mounting. The same
// traversal supports closed-document validation and streaming slots (late children).
namespace A2UI.WinUI.Protocol;

/// <summary>Linear-time cycle, longest path, missing-child and reachability checks.</summary>
internal static class ComponentGraph
{
    internal static string? Check(IReadOnlyDictionary<string, string[]> edges, string root, int maxEdges, bool complete, bool allowOrphans = false)
    {
        if (complete && !edges.ContainsKey(root)) return "Missing root component";
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var heights = new Dictionary<string, int>(StringComparer.Ordinal);
        string? Visit(string id, int depth)
        {
            if (depth > maxEdges) return "Global recursion limit exceeded";
            if (!edges.TryGetValue(id, out var children)) return complete
                ? $"Dangling reference: component references non-existent component '{id}'" : null;
            if (heights.TryGetValue(id, out var cached)) return depth + cached > maxEdges ? "Global recursion limit exceeded" : null;
            if (!visiting.Add(id)) return "Circular component reference";
            var height = 0;
            foreach (var child in children)
            {
                if (child == id) return "Self-reference detected";
                if (Visit(child, depth + 1) is { } error) return error;
                height = Math.Max(height, heights.GetValueOrDefault(child) + 1);
            }
            visiting.Remove(id);
            heights.Add(id, height);
            return null;
        }
        if (Visit(root, 0) is { } error) return error;
        foreach (var id in edges.Keys)
        {
            if (heights.ContainsKey(id)) continue;
            if (complete && !allowOrphans) return $"Component '{id}' is not reachable from '{root}'";
            if (Visit(id, 0) is { } disconnected) return disconnected;
        }
        return null;
    }
}
