// ComponentGraph.Check validates a candidate adjacency list before mounting. The same
// traversal supports closed-document validation and streaming slots (late children).
namespace A2UI.WinUI.Protocol;

internal enum GraphIssue { MissingRoot, DepthLimit, Dangling, Cycle, SelfReference, Unreachable }

internal sealed record GraphDiagnostic(GraphIssue Issue, string ComponentId, string? Root = null)
{
    internal bool IsCycle => Issue is GraphIssue.Cycle or GraphIssue.SelfReference;

    internal string Message => Issue switch
    {
        GraphIssue.MissingRoot => "Missing root component",
        GraphIssue.DepthLimit => "Global recursion limit exceeded",
        GraphIssue.Dangling => $"Dangling reference: component references non-existent component '{ComponentId}'",
        GraphIssue.Cycle => "Circular component reference",
        GraphIssue.SelfReference => "Self-reference detected",
        GraphIssue.Unreachable => $"Component '{ComponentId}' is not reachable from '{Root}'",
        _ => throw new ArgumentOutOfRangeException(nameof(Issue)),
    };
}

/// <summary>Linear-time cycle, longest path, missing-child and reachability checks.</summary>
internal static class ComponentGraph
{
    internal static GraphDiagnostic? Check(IReadOnlyDictionary<string, string[]> edges, string root, int maxEdges, bool complete, bool allowOrphans = false)
    {
        if (complete && !edges.ContainsKey(root)) return new(GraphIssue.MissingRoot, root);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var heights = new Dictionary<string, int>(StringComparer.Ordinal);
        GraphDiagnostic? Visit(string id, int depth)
        {
            if (depth > maxEdges) return new(GraphIssue.DepthLimit, id);
            if (!edges.TryGetValue(id, out var children)) return complete
                ? new(GraphIssue.Dangling, id) : null;
            if (heights.TryGetValue(id, out var cached)) return depth + cached > maxEdges ? new(GraphIssue.DepthLimit, id) : null;
            if (!visiting.Add(id)) return new(GraphIssue.Cycle, id);
            var height = 0;
            foreach (var child in children)
            {
                if (child == id) return new(GraphIssue.SelfReference, id);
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
            if (complete && !allowOrphans) return new(GraphIssue.Unreachable, id, root);
            if (Visit(id, 0) is { } disconnected) return disconnected;
        }
        return null;
    }
}
