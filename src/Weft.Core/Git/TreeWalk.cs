using Weft.Core.Ignore;

namespace Weft.Core.Git;

public sealed record TreeWalkResult
{
    /// <summary>Directories holding a '.git' entry, relative to the root, '/'-separated.</summary>
    public required IReadOnlyList<string> CheckoutRoots { get; init; }

    /// <summary>Outside every checkout, admitted by the policy.</summary>
    public required IReadOnlyList<string> LooseFiles { get; init; }

    /// <summary>Refused by the confidentiality set: reported, never snapshotted.</summary>
    public required IReadOnlyList<string> Refused { get; init; }

    /// <summary>Diagnostic only.</summary>
    public required int PrunedDirectories { get; init; }

    /// <summary>Compare against the tree's true size.</summary>
    public required int VisitedEntries { get; init; }
}

/// <remarks>
/// One walk yields both categories: two would double the most expensive operation. It stops
/// at any '.git' entry, since git is asked directly: 1.8 million entries become a few
/// thousand.
/// </remarks>
public sealed class TreeWalk
{
    private readonly string _root;
    private readonly IgnorePolicy _policy;

    public TreeWalk(string root, IgnorePolicy policy)
    {
        _root = Path.GetFullPath(root);
        _policy = policy;
    }

    public TreeWalkResult Run(CancellationToken ct = default)
    {
        var checkouts = new List<string>();
        var loose = new List<string>();
        var refused = new List<string>();
        var pruned = 0;
        var visited = 0;

        // Explicit stack: a stack overflow is uncatchable in .NET, and a cycle must not cause one.
        var stack = new Stack<string>();
        stack.Push("");

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();

            var rel = stack.Pop();
            var abs = rel.Length == 0 ? _root : Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));

            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(abs).EnumerateFileSystemInfos();
            }
            catch (Exception e) when (e is UnauthorizedAccessException or DirectoryNotFoundException or IOException)
            {
                // The tree is live: a directory deleted mid-walk is skipped, not fatal.
                continue;
            }

            var subdirs = new List<string>();
            var files = new List<string>();
            var isCheckout = false;

            foreach (var e in entries)
            {
                visited++;

                // '.git' is a FILE in a linked worktree: testing only for a directory would snapshot every
                // worktree as loose files.
                if (e.Name == ".git") { isCheckout = true; continue; }

                // weft's own metadata, skipped structurally rather than by a removable rule: otherwise each
                // snapshot stores the previous one's object store inside itself and doubles it.
                if (rel.Length == 0 && e.Name == Workspace.WeftRoot.MetaDir) continue;

                // Merge companions and write temp files, skipped structurally: snapshotting them would
                // record the other machine's version as ours and push the conflict to everybody.
                if (e.Name.EndsWith(Merge.MergeApplier.TheirsSuffix, StringComparison.Ordinal)
                    || e.Name.EndsWith(Merge.MergeApplier.BaseSuffix, StringComparison.Ordinal)
                    || e.Name.EndsWith(".weft-tmp", StringComparison.Ordinal)) continue;

                var child = rel.Length == 0 ? e.Name : $"{rel}/{e.Name}";

                // A symlinked directory is a file entry, never followed: cycles and duplicated content.
                var isDir = e is DirectoryInfo && !e.Attributes.HasFlag(FileAttributes.ReparsePoint);

                if (isDir) subdirs.Add(child); else files.Add(child);
            }

            if (isCheckout)
            {
                // Below this is git's business.
                checkouts.Add(rel.Length == 0 ? "." : rel);
                continue;
            }

            foreach (var d in subdirs)
            {
                switch (_policy.Match(d, isDirectory: true))
                {
                    case IgnoreVerdict.Include: stack.Push(d); break;
                    case IgnoreVerdict.Never: refused.Add(d + "/"); pruned++; break;
                    default: pruned++; break;
                }
            }

            foreach (var f in files)
            {
                switch (_policy.Match(f, isDirectory: false))
                {
                    case IgnoreVerdict.Include: loose.Add(f); break;
                    case IgnoreVerdict.Never: refused.Add(f); break;
                }
            }
        }

        loose.Sort(StringComparer.Ordinal);
        checkouts.Sort(StringComparer.Ordinal);
        refused.Sort(StringComparer.Ordinal);

        return new TreeWalkResult
        {
            CheckoutRoots = checkouts,
            LooseFiles = loose,
            Refused = refused,
            PrunedDirectories = pruned,
            VisitedEntries = visited,
        };
    }
}
