namespace Weft.Core.Ignore;

public enum IgnoreVerdict
{
    Include = 0,

    /// <summary>Regenerable output; overridable.</summary>
    Ignored = 1,

    /// <summary>Confidential: keys, certificates, environment files. NOT overridable, not by --force.</summary>
    Never = 2,
}

/// <remarks>
/// Two sets that must not be merged. <b>ignore</b> is cleanliness and overridable.
/// <b>never</b> is confidentiality: checked first, beats every negation, no flag defeats it.
/// As in git, nothing comes back under an excluded directory, which makes pruning sound.
/// </remarks>
public sealed class IgnorePolicy
{
    private readonly List<(Glob Pattern, bool Negated)> _ignore;
    private readonly List<Glob> _never;
    private readonly HashSet<string> _exempt;

    private IgnorePolicy(List<(Glob, bool)> ignore, List<Glob> never, HashSet<string> exempt)
    {
        _ignore = ignore;
        _never = never;
        _exempt = exempt;
    }

    public static IgnorePolicy Parse(string ignoreText, string neverText)
    {
        var ignore = new List<(Glob, bool)>();
        foreach (var raw in SplitLines(ignoreText))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;

            var negated = line[0] == '!';
            if (negated) line = line[1..];

            var g = Glob.Parse(line);
            if (g is not null) ignore.Add((g, negated));
        }

        var never = new List<Glob>();
        var exempt = new HashSet<string>(StringComparer.Ordinal);

        foreach (var raw in SplitLines(neverText))
        {
            var line = raw.Trim();

            // '=name' exempts one exact name, deliberately NOT a negation glob that could re-include a
            // class: blast radius of one filename. Needed so '.env.example' survives '.env.*'.
            if (line.StartsWith('='))
            {
                var name = line[1..].Trim();
                if (name.Length == 0) continue;
                if (name.AsSpan().IndexOfAny('*', '?', '[') >= 0)
                    throw new InvalidOperationException(
                        $"An exemption must be a literal name, not a pattern: '{raw}'. " +
                        "Patterns here would reopen the confidentiality boundary.");
                exempt.Add(name);
                continue;
            }

            // '!' in the never set would poke a hole in confidentiality: rejected loudly, since dropping
            // it silently would let someone believe the exception applied.
            if (line.StartsWith('!'))
                throw new InvalidOperationException(
                    $"Negation is not allowed in the 'never' set: '{raw}'. " +
                    "The never set is a confidentiality boundary, not a filter.");

            var g = Glob.Parse(line);
            if (g is not null) never.Add(g);
        }

        return new IgnorePolicy(ignore, never, exempt);
    }

    /// <summary>Path relative to the weft root, '/'-separated.</summary>
    public IgnoreVerdict Match(string relativePath, bool isDirectory)
    {
        if (!IsExempt(relativePath))
        {
            foreach (var g in _never)
                if (g.IsMatch(relativePath, isDirectory))
                    return IgnoreVerdict.Never;
        }

        // Later rules win, so scan backwards and stop at the first hit.
        for (var i = _ignore.Count - 1; i >= 0; i--)
        {
            var (pattern, negated) = _ignore[i];
            if (pattern.IsMatch(relativePath, isDirectory))
                return negated ? IgnoreVerdict.Include : IgnoreVerdict.Ignored;
        }

        return IgnoreVerdict.Include;
    }

    /// <summary>
    /// The most performance-relevant call: 1.8 million entries become ~43 000, 'node_modules'
    /// being rejected once at its own entry.
    /// </summary>
    public bool ShouldDescend(string relativeDirPath)
        => Match(relativeDirPath, isDirectory: true) == IgnoreVerdict.Include;

    private bool IsExempt(string relativePath)
    {
        if (_exempt.Count == 0) return false;
        if (_exempt.Contains(relativePath)) return true;

        var slash = relativePath.LastIndexOf('/');
        return slash >= 0 && _exempt.Contains(relativePath[(slash + 1)..]);
    }

    private static IEnumerable<string> SplitLines(string text)
        => text.Split('\n', StringSplitOptions.None).Select(l => l.TrimEnd('\r'));
}
