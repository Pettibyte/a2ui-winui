namespace A2UI.WinUI.Rendering;

/// <summary>Tracks live resolver occurrences and parents with omitted children.</summary>
internal sealed class ResolverBudget
{
    private sealed record Snapshot(int Count, int Reserved, MountedComponent[] Truncated, bool Reported);

    private readonly int _maxNodes;
    private readonly HashSet<MountedComponent> _truncated = [];
    private Action? _report;
    private Snapshot? _snapshot;
    private int _count;
    private int _reserved;
    private bool _reported;

    internal ResolverBudget(int maxNodes, Action? report = null)
    {
        if (maxNodes < 1) throw new ArgumentOutOfRangeException(nameof(maxNodes));
        _maxNodes = maxNodes;
        _report = report;
    }

    internal int Count => _count;
    internal bool HasTruncated => _truncated.Count != 0;

    internal bool TryAcquire()
    {
        if (_count - _reserved >= _maxNodes) return false;
        _count++;
        return true;
    }

    internal void Release(MountedComponent owner)
    {
        if (_count > 0) _count--;
        _truncated.Remove(owner);
    }

    internal void Reserve(int count)
    {
        _reserved += count;
    }

    internal void ClearReserve() => _reserved = 0;

    internal void MarkTruncated(MountedComponent parent, bool truncated)
    {
        if (truncated) _truncated.Add(parent);
        else _truncated.Remove(parent);
    }

    internal void Begin()
    {
        _snapshot ??= new(_count, _reserved, _truncated.ToArray(), _reported);
    }

    internal void Rollback()
    {
        if (_snapshot is not { } snapshot) return;
        _count = snapshot.Count;
        _reserved = snapshot.Reserved;
        _truncated.Clear();
        _truncated.UnionWith(snapshot.Truncated);
        _reported = snapshot.Reported;
        _snapshot = null;
    }

    internal void Commit()
    {
        _snapshot = null;
        Sync();
    }

    internal void Sync()
    {
        _truncated.RemoveWhere(parent => parent.Disposed);
        if (_truncated.Count == 0)
        {
            _reported = false;
            return;
        }
        if (_reported) return;
        _reported = true;
        _report?.Invoke();
    }

    internal void Dispose()
    {
        _truncated.Clear();
        _reserved = 0;
        _report = null;
        _snapshot = null;
    }
}
