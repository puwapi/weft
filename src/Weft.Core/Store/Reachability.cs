namespace Weft.Core.Store;

/// <summary>
/// Its own object, manifest chunks, file content and carried patches: what a push sends and
/// a pull fetches. One function on purpose: two copies once forgot carried patches, and
/// 'weft land' failed on an object nobody had ever sent.
/// </summary>
public static class Reachability
{
    public static HashSet<ChunkId> ChunksOf(ChunkId snapshotId, Snapshot snapshot, Manifest manifest)
    {
        var needed = new HashSet<ChunkId> { snapshotId };

        foreach (var c in snapshot.ManifestChunks) needed.Add(c);
        foreach (var c in manifest.Entries.SelectMany(e => e.Chunks)) needed.Add(c);
        foreach (var c in snapshot.Carried.SelectMany(w => w.PatchChunks)) needed.Add(c);

        // Parents are NOT followed: older snapshots are already on the server, and walking the
        // chain would make every push cost proportional to the workspace's age.
        return needed;
    }
}
