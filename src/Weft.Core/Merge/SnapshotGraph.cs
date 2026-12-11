using Weft.Core.Store;

namespace Weft.Core.Merge;

public sealed class SnapshotGraph(ObjectStore store)
{
    private readonly Dictionary<ChunkId, Snapshot> _cache = [];

    public Snapshot Load(ChunkId id)
    {
        if (_cache.TryGetValue(id, out var cached)) return cached;

        var snapshot = Snapshot.Parse(store.Get(id));
        _cache[id] = snapshot;
        return snapshot;
    }

    /// <summary>True when <paramref name="ancestor"/> is reachable from <paramref name="from"/>.</summary>
    public bool IsAncestorOf(ChunkId ancestor, ChunkId from)
    {
        if (ancestor == from) return true;

        var seen = new HashSet<ChunkId>();
        var queue = new Queue<ChunkId>([from]);

        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!seen.Add(id)) continue;
            if (id == ancestor) return true;

            foreach (var p in Parents(id)) queue.Enqueue(p);
        }

        return false;
    }

    /// <summary>Null when they share nothing.</summary>
    /// <remarks>
    /// Legitimate for workspaces set up apart then pointed at one server: everything reads as
    /// "added on one side", and nothing is lost.
    /// </remarks>
    public ChunkId? MergeBase(ChunkId ours, ChunkId theirs)
    {
        if (ours == theirs) return ours;

        var ourAncestry = new HashSet<ChunkId>();
        var stack = new Stack<ChunkId>([ours]);

        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (!ourAncestry.Add(id)) continue;
            foreach (var p in Parents(id)) stack.Push(p);
        }

        // Breadth-first from their side: the nearest common ancestor, so differences agreed on long
        // ago are not reported again.
        var seen = new HashSet<ChunkId>();
        var queue = new Queue<ChunkId>([theirs]);

        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!seen.Add(id)) continue;
            if (ourAncestry.Contains(id)) return id;

            foreach (var p in Parents(id)) queue.Enqueue(p);
        }

        return null;
    }

    private IEnumerable<ChunkId> Parents(ChunkId id)
    {
        Snapshot snapshot;
        try { snapshot = Load(id); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            // Never fetched or pruned: a root, which only makes the merge more conservative.
            yield break;
        }

        foreach (var p in snapshot.Parents) yield return p;
    }
}
