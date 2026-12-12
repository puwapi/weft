using System.Text.Json;
using System.Text.Json.Serialization;
using Weft.Core.Store;
using Weft.Core.Workspace;

namespace Weft.Core.Merge;

public sealed record ApplyResult
{
    public required int Written { get; init; }
    public required int Deleted { get; init; }
    public required IReadOnlyList<string> Conflicts { get; init; }

    /// <summary>Files whose resolution was not obvious, with what happened.</summary>
    public required IReadOnlyList<(string Path, string Note)> Notes { get; init; }
}

/// <summary>A merge that is under way and waiting on a person.</summary>
public sealed record MergeState(
    [property: JsonPropertyName("ours")] string Ours,
    [property: JsonPropertyName("theirs")] string Theirs,
    [property: JsonPropertyName("conflicts")] IReadOnlyList<string> Conflicts,
    [property: JsonPropertyName("startedUtc")] DateTimeOffset StartedUtc);

[JsonSerializable(typeof(MergeState))]
[JsonSourceGenerationOptions(WriteIndented = true)]
public sealed partial class MergeStateJson : JsonSerializerContext;

/// <remarks>
/// The only part of weft that touches the working tree, and only loose files: the walk stops
/// at every repository, so no path here can reach one. Conflict markers are never written:
/// the file keeps this machine's working version and the other one goes beside it.
/// </remarks>
public sealed class MergeApplier(WeftRoot root, ObjectStore store)
{
    public const string TheirsSuffix = ".weft-theirs";

    /// <summary>The common ancestor, so a manual three-way merge is possible.</summary>
    public const string BaseSuffix = ".weft-base";

    public const string StateFile = "MERGE";

    public ApplyResult Apply(MergeOutcome outcome)
    {
        var written = 0;
        var deleted = 0;
        var conflicts = new List<string>();
        var notes = new List<(string, string)>();

        // 'README.md' and 'readme.md' coexist on Linux but are one file on macOS and Windows:
        // writing both would silently drop one machine's content.
        var colliding = CaseCollisions(outcome);

        foreach (var item in outcome.Items)
        {
            if (colliding.Contains(item.Path))
            {
                conflicts.Add(item.Path);
                continue;
            }

            switch (item.Action)
            {
                case MergeAction.Unchanged:
                case MergeAction.KeepOurs:
                    break;

                case MergeAction.TakeTheirs:
                case MergeAction.Write:
                    WriteFile(item.Path, item.Content!);
                    written++;
                    if (item.Note is not null) notes.Add((item.Path, item.Note));
                    break;

                case MergeAction.Delete:
                    if (DeleteFile(item.Path)) deleted++;
                    break;

                case MergeAction.Conflict:
                    MaterialiseConflict(outcome, item);
                    conflicts.Add(item.Path);
                    break;

                default:
                    throw new InvalidOperationException($"unhandled merge action {item.Action}");
            }
        }

        SaveState(conflicts.Count == 0
            ? null
            : new MergeState(outcome.Ours.ToString(), outcome.Theirs.ToString(), conflicts, DateTimeOffset.UtcNow));

        return new ApplyResult
        {
            Written = written,
            Deleted = deleted,
            Conflicts = conflicts,
            Notes = notes,
        };
    }

    /// <remarks>
    /// Reported as conflicts: picking one decides which machine's file survives, and writing both
    /// in turn decides it by arrival order, silently.
    /// </remarks>
    private HashSet<string> CaseCollisions(MergeOutcome outcome)
        => FindCaseCollisions(outcome.Items, CaseInsensitive.Value);

    /// <summary>Exposed so both branches can be tested without a second filesystem.</summary>
    public static HashSet<string> FindCaseCollisions(IReadOnlyList<MergeItem> items, bool caseInsensitive)
    {
        if (!caseInsensitive) return [];

        var groups = items
            .Where(i => i.Action is MergeAction.TakeTheirs or MergeAction.Write or MergeAction.KeepOurs)
            .GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Select(i => i.Path).Distinct(StringComparer.Ordinal).Count() > 1);

        return groups.SelectMany(g => g.Select(i => i.Path)).ToHashSet(StringComparer.Ordinal);
    }

    private Lazy<bool> CaseInsensitive => _caseInsensitive ??= new Lazy<bool>(ProbeCaseSensitivity);
    private Lazy<bool>? _caseInsensitive;

    /// <summary>
    /// Asks the filesystem, not the OS: macOS and Linux each have volumes of either kind, so a
    /// file is written and looked for under another case.
    /// </summary>
    private bool ProbeCaseSensitivity()
    {
        var name = "weft-case-probe-" + Guid.NewGuid().ToString("n");
        var lower = Path.Combine(root.MetaPath, name);

        try
        {
            Directory.CreateDirectory(root.MetaPath);
            File.WriteAllBytes(lower, []);
            return File.Exists(Path.Combine(root.MetaPath, name.ToUpperInvariant()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Cannot tell: insensitive only costs a manual conflict, the other way a lost file.
            return true;
        }
        finally
        {
            try { if (File.Exists(lower)) File.Delete(lower); } catch (IOException) { }
        }
    }

    /// <remarks>
    /// The file is left as it is, so what worked before keeps working while the decision waits.
    /// </remarks>
    private void MaterialiseConflict(MergeOutcome outcome, MergeItem item)
    {
        var theirs = FindContent(outcome.Theirs, item.Path);
        if (theirs is not null) WriteFile(item.Path + TheirsSuffix, theirs);

        if (outcome.Base is null) return;

        var ancestor = FindContent(outcome.Base.Value, item.Path);
        if (ancestor is not null) WriteFile(item.Path + BaseSuffix, ancestor);
    }

    private byte[]? FindContent(ChunkId snapshotId, string path)
    {
        try
        {
            var snapshot = new SnapshotGraph(store).Load(snapshotId);

            var manifestParts = snapshot.ManifestChunks.Select(store.Get).ToList();
            var manifestBytes = new byte[manifestParts.Sum(p => p.Length)];
            var at = 0;
            foreach (var p in manifestParts) { p.CopyTo(manifestBytes, at); at += p.Length; }

            var entry = Manifest.Parse(manifestBytes).Entries.FirstOrDefault(e => e.Path == path);
            if (entry is null) return null;

            var parts = entry.Chunks.Select(store.Get).ToList();
            var buffer = new byte[parts.Sum(p => p.Length)];
            at = 0;
            foreach (var p in parts) { p.CopyTo(buffer, at); at += p.Length; }
            return buffer;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private void WriteFile(string relativePath, byte[] content)
    {
        var full = Resolve(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        // Temp file then rename: a killed write would leave a truncated file that looks like the
        // merge's answer.
        var temp = full + ".weft-tmp";
        File.WriteAllBytes(temp, content);
        File.Move(temp, full, overwrite: true);
    }

    private bool DeleteFile(string relativePath)
    {
        var full = Resolve(relativePath);
        if (!File.Exists(full)) return false;

        File.Delete(full);

        // Empty directories left by a deletion are removed upwards, stopping at the first
        // non-empty one and never at the root.
        var dir = Path.GetDirectoryName(full);
        while (dir is not null && !PathsEqual(dir, root.Path))
        {
            if (Directory.EnumerateFileSystemEntries(dir).Any()) break;
            Directory.Delete(dir);
            dir = Path.GetDirectoryName(dir);
        }

        return true;
    }

    /// <summary>
    /// Refuses anything that escapes the workspace: the manifest comes from another machine, and
    /// '../../.ssh/authorized_keys' would otherwise be written where it points.
    /// </summary>
    private string Resolve(string relativePath)
    {
        if (Path.IsPathRooted(relativePath))
            throw new InvalidOperationException($"refusing an absolute path from a manifest: '{relativePath}'");

        var full = Path.GetFullPath(Path.Combine(root.Path, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var prefix = root.Path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        if (!full.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidOperationException($"refusing a path that escapes the workspace: '{relativePath}'");

        return full;
    }

    private static bool PathsEqual(string a, string b)
        => string.Equals(
            Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.Ordinal);

    private string StatePath => Path.Combine(root.MetaPath, StateFile);

    public MergeState? LoadState()
    {
        if (!File.Exists(StatePath)) return null;

        try { return JsonSerializer.Deserialize(File.ReadAllText(StatePath), MergeStateJson.Default.MergeState); }
        catch (JsonException) { return null; }
    }

    private void SaveState(MergeState? state)
    {
        Directory.CreateDirectory(root.MetaPath);

        if (state is null)
        {
            if (File.Exists(StatePath)) File.Delete(StatePath);
            return;
        }

        File.WriteAllText(StatePath, JsonSerializer.Serialize(state, MergeStateJson.Default.MergeState));
    }

    public void ClearState() => SaveState(null);

    /// <summary>Companion files still on disk, so still unresolved.</summary>
    public IReadOnlyList<string> UnresolvedOf(MergeState state)
        => state.Conflicts.Where(p => File.Exists(Resolve(p + TheirsSuffix))).ToList();

    public void ClearCompanions(string relativePath)
    {
        foreach (var suffix in new[] { TheirsSuffix, BaseSuffix })
        {
            var p = Resolve(relativePath + suffix);
            if (File.Exists(p)) File.Delete(p);
        }
    }
}
