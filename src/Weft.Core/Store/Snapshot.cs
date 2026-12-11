using System.Globalization;
using System.Text;

namespace Weft.Core.Store;

/// <param name="Path">Relative to the workspace root.</param>
/// <param name="Remote">Empty when none. What makes a lost repository recoverable.</param>
/// <param name="Branch">Empty when detached.</param>
/// <param name="IsPrimary">False for a linked worktree.</param>
/// <param name="DirtyFiles">Modified or untracked files; zero means clean.</param>
public sealed record RepoState(
    string Path,
    string Remote,
    string Branch,
    string Head,
    bool IsPrimary,
    int DirtyFiles);

/// <param name="BaseCommit">The commit the patch applies to.</param>
/// <param name="Branch">Empty when detached.</param>
/// <param name="PatchBytes">So it can be reported without fetching it.</param>
/// <param name="StagedFiles">So landing can say what it did not restore.</param>
public sealed record CarriedWork(
    string RepoPath,
    string BaseCommit,
    string Branch,
    IReadOnlyList<ChunkId> PatchChunks,
    long PatchBytes,
    int ChangedFiles,
    int StagedFiles);

/// <remarks>
/// Its id is the hash of its serialised form, so it cannot be edited unnoticed. Repo state
/// lives here, not in the manifest: it is where git stood, which weft records but does not
/// own, and mixing them invites merging branch names like file contents.
/// </remarks>
public sealed record Snapshot
{
    public const string Header = "weft-snapshot 1";

    /// <summary>
    /// Hash of the whole manifest: chunks verify individually, but a reordered list would still
    /// pass. This closes that hole.
    /// </summary>
    public required ChunkId ManifestId { get; init; }

    /// <summary>
    /// In order. Chunked like any file, which is what makes snapshots incremental: one new file
    /// rewrites one chunk instead of re-uploading 1.4 MB of manifest.
    /// </summary>
    public required IReadOnlyList<ChunkId> ManifestChunks { get; init; }

    /// <summary>Empty for the first; more than one after a merge.</summary>
    public required IReadOnlyList<ChunkId> Parents { get; init; }

    public required string MachineId { get; init; }
    public required string MachineName { get; init; }
    public required DateTimeOffset CreatedUtc { get; init; }

    /// <summary>Never merged across machines.</summary>
    public required IReadOnlyList<RepoState> Repos { get; init; }

    /// <summary>
    /// Recorded, never applied: landing it is an explicit command, since silently writing a
    /// patch into a working tree destroys what a parallel session was doing there.
    /// </summary>
    public IReadOnlyList<CarriedWork> Carried { get; init; } = [];

    public required int FileCount { get; init; }
    public required long TotalBytes { get; init; }

    public byte[] Serialise()
    {
        var sb = new StringBuilder(512 + Repos.Count * 160);
        sb.Append(Header).Append('\n');
        sb.Append("manifest ").Append(ManifestId).Append('\n');
        sb.Append("mchunks ").Append(string.Join(',', ManifestChunks)).Append('\n');

        foreach (var p in Parents) sb.Append("parent ").Append(p).Append('\n');

        sb.Append("machine ").Append(MachineId).Append('\n');
        sb.Append("name ").Append(Line(MachineName)).Append('\n');
        sb.Append("time ").Append(CreatedUtc.ToUnixTimeMilliseconds()).Append('\n');
        sb.Append("files ").Append(FileCount).Append('\n');
        sb.Append("bytes ").Append(TotalBytes).Append('\n');

        foreach (var c in Carried.OrderBy(c => c.RepoPath, StringComparer.Ordinal))
            sb.Append("carry ")
              .Append(Line(c.RepoPath)).Append('\t')
              .Append(c.BaseCommit).Append('\t')
              .Append(Line(c.Branch)).Append('\t')
              .Append(string.Join(',', c.PatchChunks)).Append('\t')
              .Append(c.PatchBytes.ToString(CultureInfo.InvariantCulture)).Append('\t')
              .Append(c.ChangedFiles.ToString(CultureInfo.InvariantCulture)).Append('\t')
              .Append(c.StagedFiles.ToString(CultureInfo.InvariantCulture)).Append('\n');

        foreach (var r in Repos.OrderBy(r => r.Path, StringComparer.Ordinal))
            sb.Append("repo ")
              .Append(Line(r.Path)).Append('\t')
              .Append(Line(r.Remote)).Append('\t')
              .Append(Line(r.Branch)).Append('\t')
              .Append(r.Head).Append('\t')
              .Append(r.IsPrimary ? 'p' : 'w').Append('\t')
              .Append(r.DirtyFiles).Append('\n');

        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    public static Snapshot Parse(ReadOnlySpan<byte> data)
    {
        var lines = Encoding.UTF8.GetString(data).Split('\n');
        if (lines.Length == 0 || lines[0] != Header)
            throw new InvalidDataException($"not a weft snapshot (expected '{Header}')");

        ChunkId? manifest = null;
        var manifestChunks = new List<ChunkId>();
        var parents = new List<ChunkId>();
        var repos = new List<RepoState>();
        var carried = new List<CarriedWork>();
        string machineId = "", machineName = "";
        long time = 0, bytes = 0;
        var files = 0;

        foreach (var line in lines.Skip(1))
        {
            if (line.Length == 0) continue;

            var sp = line.IndexOf(' ');
            if (sp < 0) throw new InvalidDataException($"malformed snapshot line: '{line}'");

            var key = line[..sp];
            var value = line[(sp + 1)..];

            switch (key)
            {
                case "manifest": manifest = ChunkId.Parse(value); break;

                case "mchunks":
                    if (value.Length > 0)
                        manifestChunks.AddRange(value.Split(',').Select(h => ChunkId.Parse(h)));
                    break;
                case "parent": parents.Add(ChunkId.Parse(value)); break;
                case "machine": machineId = value; break;
                case "name": machineName = value; break;
                case "time": time = long.Parse(value, CultureInfo.InvariantCulture); break;
                case "files": files = int.Parse(value, CultureInfo.InvariantCulture); break;
                case "bytes": bytes = long.Parse(value, CultureInfo.InvariantCulture); break;

                case "carry":
                    var cf = value.Split('\t');
                    if (cf.Length != 7) throw new InvalidDataException($"malformed carry line: '{line}'");
                    carried.Add(new CarriedWork(
                        cf[0], cf[1], cf[2],
                        cf[3].Length == 0 ? [] : cf[3].Split(',').Select(h => ChunkId.Parse(h)).ToList(),
                        long.Parse(cf[4], CultureInfo.InvariantCulture),
                        int.Parse(cf[5], CultureInfo.InvariantCulture),
                        int.Parse(cf[6], CultureInfo.InvariantCulture)));
                    break;

                case "repo":
                    var f = value.Split('\t');
                    if (f.Length != 6) throw new InvalidDataException($"malformed repo line: '{line}'");
                    repos.Add(new RepoState(f[0], f[1], f[2], f[3], f[4] == "p",
                        int.Parse(f[5], CultureInfo.InvariantCulture)));
                    break;

                // Unknown keys are ignored, so a snapshot from a newer weft still parses here.
                default: break;
            }
        }

        if (manifest is null) throw new InvalidDataException("snapshot has no manifest");

        return new Snapshot
        {
            ManifestId = manifest.Value,
            ManifestChunks = manifestChunks,
            Parents = parents,
            MachineId = machineId,
            MachineName = machineName,
            CreatedUtc = DateTimeOffset.FromUnixTimeMilliseconds(time),
            Repos = repos,
            Carried = carried,
            FileCount = files,
            TotalBytes = bytes,
        };
    }

    public ChunkId Id() => ChunkId.Of(Serialise());

    /// <summary>Strips what would break the line format.</summary>
    private static string Line(string s) => s.Replace('\t', ' ').Replace('\n', ' ');
}
