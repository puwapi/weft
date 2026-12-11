namespace Weft.Core.Git;

/// <summary>
/// A repository's own tree or one of its linked worktrees. A linked worktree shares objects
/// and refs, so it is a VIEW, never an independent repository; its '.git' is a file with a
/// 'gitdir:' pointer, which a search for '.git' directories misses.
/// </summary>
public sealed record Checkout
{
    /// <summary>Relative to the weft root, '/'-separated. Null when outside the root.</summary>
    public required string? RelativePath { get; init; }

    public required string AbsolutePath { get; init; }

    /// <summary>Absolute shared git directory: identifies the repository.</summary>
    public required string CommonDir { get; init; }

    public required bool IsPrimary { get; init; }

    /// <summary>Outside the weft root: weft cannot sync it.</summary>
    public bool IsInsideRoot => RelativePath is not null;

    /// <summary>
    /// Surfaced loudly: worktrees under the temp directory are work that exists in one place
    /// and nothing knows it, waiting for a reboot.
    /// </summary>
    public bool IsVolatile => IsUnderTemp(AbsolutePath);

    /// <remarks>
    /// The process temp directory is asked for (per user on Windows, per session on macOS), and
    /// the fixed locations are kept for temp directories of another user or the system.
    /// </remarks>
    internal static bool IsUnderTemp(string path)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var here = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);
        if (here.Length > 1 && path.StartsWith(here + Path.DirectorySeparatorChar, comparison)) return true;

        string[] wellKnown = OperatingSystem.IsWindows()
            ? [@"\AppData\Local\Temp\", @"\Windows\Temp\"]
            : ["/tmp/", "/var/tmp/", "/var/folders/", "/private/tmp/", "/private/var/folders/"];

        return OperatingSystem.IsWindows()
            ? wellKnown.Any(w => path.Contains(w, comparison))
            : wellKnown.Any(w => path.StartsWith(w, comparison));
    }

    public string Display => RelativePath ?? AbsolutePath;
}

public sealed record Repository
{
    /// <summary>Absolute shared git directory: the repository's identity.</summary>
    public required string CommonDir { get; init; }

    /// <summary>A bare or unreachable repo has none.</summary>
    public required Checkout? Primary { get; init; }

    /// <summary>Primary included.</summary>
    public required IReadOnlyList<Checkout> Checkouts { get; init; }

    /// <summary>The primary's relative path, else the git dir's parent.</summary>
    public string Name =>
        Primary?.RelativePath
        ?? Checkouts.FirstOrDefault(c => c.IsInsideRoot)?.RelativePath
        ?? Path.GetFileName(Path.GetDirectoryName(CommonDir.TrimEnd('/')) ?? CommonDir);

    /// <summary>Outside the root, so unreachable.</summary>
    public IEnumerable<Checkout> External => Checkouts.Where(c => !c.IsInsideRoot);

    public IEnumerable<Checkout> Volatile => Checkouts.Where(c => c.IsVolatile);
}
