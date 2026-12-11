using System.Collections.Concurrent;

namespace Weft.Core.Git;

public sealed class RepoDiscovery
{
    private readonly string _root;
    private readonly GitRunner _git;

    public RepoDiscovery(string root, GitRunner git)
    {
        _root = Path.GetFullPath(root);
        _git = git;
    }

    /// <summary>Groups linked worktrees under their repository, including those outside the root.</summary>
    /// <param name="checkoutRoots">Relative to the root, as returned by the walk.</param>
    /// <param name="maxParallel">
    /// 49 repositories resolve in ~100 ms at 8; 16 buys nothing, the cost is process startup.
    /// </param>
    public async Task<IReadOnlyList<Repository>> ResolveAsync(
        IReadOnlyList<string> checkoutRoots,
        int maxParallel = 8,
        CancellationToken ct = default)
    {
        var found = new ConcurrentBag<Checkout>();

        await Parallel.ForEachAsync(
            checkoutRoots,
            new ParallelOptions { MaxDegreeOfParallelism = maxParallel, CancellationToken = ct },
            async (rel, token) =>
            {
                var abs = rel == "." ? _root : Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
                var c = await ResolveOneAsync(abs, token).ConfigureAwait(false);
                if (c is not null) found.Add(c);
            }).ConfigureAwait(false);

        // Grouped by the shared git directory, not the path: that identifies a repository.
        var byCommonDir = found.GroupBy(c => c.CommonDir, StringComparer.Ordinal)
                               .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        // Only the worktree list reveals trees outside the root: weft cannot sync them, but the
        // user needs to know they exist.
        await Parallel.ForEachAsync(
            byCommonDir.Keys.ToList(),
            new ParallelOptions { MaxDegreeOfParallelism = maxParallel, CancellationToken = ct },
            async (commonDir, token) =>
            {
                var anchor = byCommonDir[commonDir][0].AbsolutePath;
                var r = await _git.RunAsync(anchor, token, "worktree", "list", "--porcelain").ConfigureAwait(false);
                if (!r.Ok) return;

                var known = byCommonDir[commonDir]
                    .Select(c => c.AbsolutePath)
                    .ToHashSet(StringComparer.Ordinal);

                foreach (var line in r.Lines)
                {
                    if (!line.StartsWith("worktree ", StringComparison.Ordinal)) continue;

                    var path = Path.GetFullPath(line["worktree ".Length..].Trim());
                    lock (known)
                    {
                        if (!known.Add(path)) continue;
                    }

                    lock (byCommonDir)
                    {
                        byCommonDir[commonDir].Add(new Checkout
                        {
                            RelativePath = ToRelative(path),
                            AbsolutePath = path,
                            CommonDir = commonDir,
                            IsPrimary = false,
                        });
                    }
                }
            }).ConfigureAwait(false);

        return byCommonDir
            .Select(kv => new Repository
            {
                CommonDir = kv.Key,
                Primary = kv.Value.FirstOrDefault(c => c.IsPrimary),
                Checkouts = kv.Value.OrderByDescending(c => c.IsPrimary)
                                    .ThenBy(c => c.Display, StringComparer.Ordinal)
                                    .ToList(),
            })
            .OrderBy(r => r.Name, StringComparer.Ordinal)
            .ToList();
    }

    private async Task<Checkout?> ResolveOneAsync(string absolutePath, CancellationToken ct)
    {
        // One invocation for both values: process startup dominates.
        var r = await _git.RunAsync(absolutePath, ct,
            "rev-parse", "--absolute-git-dir", "--path-format=absolute", "--git-common-dir").ConfigureAwait(false);

        if (!r.Ok) return null;

        var lines = r.Lines;
        if (lines.Length < 2) return null;

        var gitDir = Path.GetFullPath(lines[0]);
        var commonDir = Path.GetFullPath(lines[1]);

        return new Checkout
        {
            RelativePath = ToRelative(absolutePath),
            AbsolutePath = absolutePath,
            CommonDir = commonDir,

            // A linked worktree's git dir is '<common>/worktrees/<name>'; the primary's IS the common
            // dir.
            IsPrimary = string.Equals(gitDir, commonDir, StringComparison.Ordinal),
        };
    }

    /// <summary>Null when outside the weft root.</summary>
    private string? ToRelative(string absolute)
    {
        var rel = Path.GetRelativePath(_root, absolute);
        if (rel == ".") return ".";
        if (rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel)) return null;
        return rel.Replace(Path.DirectorySeparatorChar, '/');
    }
}
