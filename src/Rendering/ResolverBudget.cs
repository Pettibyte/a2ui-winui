namespace A2UI.WinUI.Rendering;

/// <summary>Tracks live resolver occurrences and parents with omitted children.</summary>
internal sealed class ResolverBudget
{
    private sealed record Snapshot(int Count, MountedComponent[] Truncated, bool Reported);

    private readonly int _maxNodes;
    private readonly OrderedDictionary<MountedComponent, bool> _truncated = [];
    private readonly List<MountedComponent> _changed = [];
    private Action? _report;
    private Snapshot? _snapshot;
    private int _count;
    private int _reserved;
    private bool _reported;
    private long _nextOrder;

    internal ResolverBudget(int maxNodes, Action? report = null, ResolverBudget? previous = null)
    {
        if (maxNodes < 1) throw new ArgumentOutOfRangeException(nameof(maxNodes));
        _maxNodes = maxNodes;
        _report = report;
        // A remount may continue the same episode. Commit clears the flag
        // when the replacement tree fits, even if it uses the last slot.
        _reported = previous?._reported ?? false;
    }

    internal int Count => _count;
    internal long NextOrder() => _nextOrder++;
    internal bool CanAcquire => _count - _reserved < _maxNodes;

    internal bool TryAcquire()
    {
        if (!CanAcquire) return false;
        _count++;
        return true;
    }

    internal void Release(MountedComponent owner)
    {
        if (_count > 0) _count--;
        _truncated.Remove(owner);
    }

    // First account for all retiring subtrees. No new children are allocated
    // until every expansion watcher has seen the candidate data.
    internal void Queue(MountedComponent parent, int released)
    {
        _changed.Add(parent);
        _reserved += released;
    }

    internal Action<bool>? Prepare()
    {
        if (_changed.Count == 0 && (!CanAcquire || _truncated.Count == 0)) return null;

        // Changed plans run in mount order, then previously omitted slots in
        // truncation order. Reservations already cover every release, so
        // allocation can only consume capacity. One pass reaches a fixed point.
        _changed.Sort((a, b) => a.MountOrder.CompareTo(b.MountOrder));
        var staged = new List<Action<bool>>();
        void Finish(bool commit)
        {
            foreach (var finish in staged) finish(commit);
            _reserved = 0;
        }
        try
        {
            foreach (var parent in _changed) staged.Add(parent.Reconcile());
            foreach (var parent in _snapshot!.Truncated)
            {
                if (!CanAcquire) break;
                if (parent.Retained && !_changed.Contains(parent)) staged.Add(parent.Reconcile());
            }
        }
        catch
        {
            Finish(false);
            throw;
        }
        finally { _changed.Clear(); }
        return Finish;
    }

    internal void MarkTruncated(MountedComponent parent, bool truncated)
    {
        if (truncated) _truncated.TryAdd(parent, true);
        else _truncated.Remove(parent);
    }

    internal void Begin()
    {
        _snapshot ??= new(_count, _truncated.Keys.ToArray(), _reported);
    }

    internal void Rollback()
    {
        if (_snapshot is not { } snapshot) return;
        _count = snapshot.Count;
        _reserved = 0;
        _changed.Clear();
        _truncated.Clear();
        foreach (var parent in snapshot.Truncated) _truncated.Add(parent, true);
        _reported = snapshot.Reported;
        _snapshot = null;
    }

    internal void Commit()
    {
        _snapshot = null;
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
        _changed.Clear();
        _reserved = 0;
        _report = null;
        _snapshot = null;
    }
}
