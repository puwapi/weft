using System.Collections.Concurrent;
using Weft.Core.Store;

namespace Weft.Core.Git;

public sealed class RepoStateReader(GitRunner git)
{
    /// <remarks>
    /// Checkouts outside the workspace are skipped (never reconcilable), and so is one git will
    /// not answer about: blank fields would read as a repository with no remote and no branch.
    /// </remarks>
    public async Task<IReadOnlyList<RepoState>> ReadAsync(
        IReadOnlyList<Repository> repos, int maxParallel = 8, CancellationToken ct = default)
    {
        var checkouts = repos.SelectMany(r => r.Checkouts).Where(c => c.IsInsideRoot).ToList();
        var states = new ConcurrentBag<RepoState>();

        await Parallel.ForEachAsync(
            checkouts,
            new ParallelOptions { MaxDegreeOfParallelism = maxParallel, CancellationToken = ct },
            async (c, token) =>
            {
                var s = await ReadOneAsync(c, token).ConfigureAwait(false);
                if (s is not null) states.Add(s);
            }).ConfigureAwait(false);

        return states.OrderBy(s => s.Path, StringComparer.Ordinal).ToList();
    }

    private async Task<RepoState?> ReadOneAsync(Checkout c, CancellationToken ct)
    {
        var dir = c.AbsolutePath;

        // One invocation answers branch, HEAD and tree state: process startup is the whole cost.
        var status = await git.RunAsync(dir, ct,
            "status", "--porcelain=v2", "--branch", "--untracked-files=all").ConfigureAwait(false);
        if (!status.Ok) return null;

        var branch = "";
        var head = "";
        var dirty = 0;

        foreach (var line in status.Lines)
        {
            if (line.StartsWith("# branch.head ", StringComparison.Ordinal))
            {
                branch = line["# branch.head ".Length..].Trim();
                // '(detached)' is a state, not a name.
                if (branch == "(detached)") branch = "";
            }
            else if (line.StartsWith("# branch.oid ", StringComparison.Ordinal))
            {
                head = line["# branch.oid ".Length..].Trim();
                if (head == "(initial)") head = "";
            }
            else if (line.Length > 0 && line[0] != '#')
            {
                dirty++;
            }
        }

        var remote = await git.RunAsync(dir, ct, "remote", "get-url", "origin").ConfigureAwait(false);

        return new RepoState(
            Path: c.RelativePath!,
            Remote: remote.Ok ? remote.StdOut.Trim() : "",
            Branch: branch,
            Head: head,
            IsPrimary: c.IsPrimary,
            DirtyFiles: dirty);
    }
}
