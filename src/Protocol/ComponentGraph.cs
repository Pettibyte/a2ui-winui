// ComponentGraph.Check validates a candidate adjacency list before mounting. The same
// traversal supports closed-document validation and streaming slots (late children).
namespace A2UI.WinUI.Protocol;

internal enum GraphIssue { MissingRoot, DepthLimit, Dangling, Cycle, SelfReference, Unreachable, ExpandedNodeLimit }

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
        GraphIssue.ExpandedNodeLimit => "Expanded component tree limit exceeded",
        _ => throw new ArgumentOutOfRangeException(nameof(Issue)),
    };
}

/// <summary>Linear-time cycle, longest path, missing-child and reachability checks.</summary>
internal static class ComponentGraph
{
    internal const int MaxExpandedNodes = 10_000;
    internal static GraphDiagnostic? Check(IReadOnlyDictionary<string, string[]> edges, string root, int maxEdges, bool complete, bool allowOrphans = false, int? maxExpandedNodes = null)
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
        return maxExpandedNodes is null
            ? null
            : CheckExpandedNodes(edges, root, maxExpandedNodes.Value,
                !edges.ContainsKey(root) || (allowOrphans && !complete));
    }

    private sealed class ExpandedFrame(string id, string[] children)
    {
        internal string Id { get; } = id;
        internal string[] Children { get; } = children;
        internal int NextChild { get; set; }
        internal long Count { get; set; } = 1;
    }

    private static GraphDiagnostic? CheckExpandedNodes(IReadOnlyDictionary<string, string[]> edges,
        string root, int limit, bool countAll)
    {
        if (limit < 1) return new(GraphIssue.ExpandedNodeLimit, root);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);

        GraphDiagnostic? CountFrom(string start)
        {
            if (counts.ContainsKey(start)) return null;
            var stack = new Stack<ExpandedFrame>();
            var active = new HashSet<string>(StringComparer.Ordinal);
            var firstChildren = edges.TryGetValue(start, out var existing) ? existing : Array.Empty<string>();
            stack.Push(new(start, firstChildren));
            active.Add(start);
            while (stack.Count > 0)
            {
                var frame = stack.Peek();
                if (frame.NextChild < frame.Children.Length)
                {
                    var child = frame.Children[frame.NextChild++];
                    long childCount;
                    if (!edges.TryGetValue(child, out var childChildren))
                    {
                        // A missing reference is one placeholder occurrence.
                        childCount = 1;
                    }
                    else if (counts.TryGetValue(child, out var cached))
                    {
                        childCount = cached;
                    }
                    else if (active.Contains(child))
                    {
                        // The ordinary graph walk reports cycles first. Keep this
                        // guard iterative if this helper is called independently.
                        return new(GraphIssue.Cycle, child);
                    }
                    else
                    {
                        if (stack.Count >= limit) return new(GraphIssue.ExpandedNodeLimit, child);
                        var childrenForChild = edges[child];
                        stack.Push(new(child, childrenForChild));
                        active.Add(child);
                        continue;
                    }
                    if (childCount > limit - frame.Count) return new(GraphIssue.ExpandedNodeLimit, frame.Id);
                    frame.Count += childCount;
                    continue;
                }

                stack.Pop();
                active.Remove(frame.Id);
                counts[frame.Id] = (int)frame.Count;
                if (stack.Count == 0) continue;
                var parent = stack.Peek();
                if (frame.Count > limit - parent.Count) return new(GraphIssue.ExpandedNodeLimit, parent.Id);
                parent.Count += frame.Count;
            }
            return null;
        }

        if (countAll)
        {
            foreach (var id in edges.Keys)
                if (CountFrom(id) is { } error) return error;
        }
        else if (edges.ContainsKey(root))
        {
            return CountFrom(root);
        }
        return null;
    }
}
