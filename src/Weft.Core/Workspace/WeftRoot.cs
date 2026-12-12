using Weft.Core.Ignore;

namespace Weft.Core.Workspace;

public sealed class WeftRoot
{
    public const string MetaDir = ".weft";
    public const string IgnoreFile = ".weftignore";
    public const string NeverFile = ".weftnever";

    public required string Path { get; init; }
    public required IgnorePolicy Policy { get; init; }

    /// <summary>False without a '.weft' directory: rules fall back to the built-in defaults.</summary>
    public required bool IsInitialised { get; init; }

    public string MetaPath => System.IO.Path.Combine(Path, MetaDir);

    public string StorePath => System.IO.Path.Combine(MetaPath, "store");

    /// <remarks>
    /// Without one, the start directory is used with built-in rules so read-only commands work.
    /// Anything that writes must check <see cref="IsInitialised"/>: initialising by accident
    /// would be hard to undo.
    /// </remarks>
    public static WeftRoot Discover(string startDir)
    {
        var dir = new DirectoryInfo(System.IO.Path.GetFullPath(startDir));

        for (var d = dir; d is not null; d = d.Parent)
        {
            if (!Directory.Exists(System.IO.Path.Combine(d.FullName, MetaDir))) continue;

            return new WeftRoot
            {
                Path = d.FullName,
                Policy = LoadPolicy(d.FullName),
                IsInitialised = true,
            };
        }

        return new WeftRoot
        {
            Path = dir.FullName,
            Policy = IgnorePolicy.Parse(DefaultRules.Ignore, DefaultRules.Never),
            IsInitialised = false,
        };
    }

    private static IgnorePolicy LoadPolicy(string root)
    {
        var ignore = ReadOr(System.IO.Path.Combine(root, IgnoreFile), DefaultRules.Ignore);

        // A missing .weftnever falls back to the defaults, never to "nothing is confidential".
        var never = ReadOr(System.IO.Path.Combine(root, NeverFile), DefaultRules.Never);

        return IgnorePolicy.Parse(ignore, never);
    }

    private static string ReadOr(string path, string fallback)
        => File.Exists(path) ? File.ReadAllText(path) : fallback;
}
