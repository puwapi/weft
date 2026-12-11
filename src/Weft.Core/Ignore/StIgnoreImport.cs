namespace Weft.Core.Ignore;

public sealed record StIgnoreImport
{
    public required IReadOnlyList<string> Ignore { get; init; }

    /// <summary>
    /// Routed to '.weftnever' by guess, so always reported: a rule moved where it cannot be
    /// overridden has to be visible.
    /// </summary>
    public required IReadOnlyList<string> Never { get; init; }

    /// <summary>Carried as comments: weft has no equivalent.</summary>
    public required IReadOnlyList<string> Unsupported { get; init; }
}

/// <remarks>
/// Adopters already have a hand-tuned '.stignore', whose least obvious rules are the ones
/// most worth keeping.
/// </remarks>
public static class StIgnoreReader
{
    /// <remarks>
    /// Biased towards over-classifying: a misplaced 'never' costs one file not syncing, and the
    /// user is told; the opposite sends a secret to the remote, silently.
    /// </remarks>
    private static readonly string[] ConfidentialHints =
    [
        "secret", "credential", "password", "passwd", "token", "apikey", "api_key",
        "key", "cert", "pem", "pfx", ".p12", "keystore", "private",
        ".env", ".cer", "audit", "rgpd", "gdpr", "id_rsa", "id_ed25519",
    ];

    /// <remarks>
    /// Intent lives in the comment above a rule ('// Sensitive documents'), not in patterns like
    /// 'internal-docs/'. Both languages are covered: people write these in their own.
    /// </remarks>
    private static readonly string[] SectionHints =
    [
        "sensitive", "sensible", "secret", "confidential", "confidentiel",
        "private", "prive", "privé", "never", "jamais",
        "credential", "identifiant", "rgpd", "gdpr", "audit",
        "cryptograph", "certificat", "certificate",
    ];

    public static StIgnoreImport Parse(string text)
    {
        var ignore = new List<string>();
        var never = new List<string>();
        var unsupported = new List<string>();

        // A blank line ends a section, as these files are laid out in practice.
        var sectionIsConfidential = false;

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r').Trim();
            if (line.Length == 0)
            {
                sectionIsConfidential = false;
                continue;
            }

            // Syncthing comments start with '//', weft's with '#'.
            if (line.StartsWith("//", StringComparison.Ordinal))
            {
                var comment = line[2..].Trim();
                if (comment.Length > 0 && MentionsConfidentiality(comment))
                    sectionIsConfidential = true;
                ignore.Add("# " + comment);
                continue;
            }

            if (line.StartsWith("#include", StringComparison.OrdinalIgnoreCase))
            {
                unsupported.Add(line);
                continue;
            }

            // '(?i)' and '(?d)' have no weft equivalent: drop the flag, keep the pattern, never lose
            // the rule.
            var flagged = false;
            while (line.StartsWith("(?", StringComparison.Ordinal))
            {
                var close = line.IndexOf(')');
                if (close < 0) break;
                line = line[(close + 1)..].Trim();
                flagged = true;
            }
            if (line.Length == 0) continue;

            var negated = line.StartsWith('!');
            var body = negated ? line[1..] : line;

            if (!negated && (sectionIsConfidential || LooksConfidential(body)))
            {
                never.Add(body);
                if (flagged) unsupported.Add($"{raw.Trim()}  (flags dropped)");
                continue;
            }

            ignore.Add(line);
            if (flagged) unsupported.Add($"{raw.Trim()}  (flags dropped)");
        }

        return new StIgnoreImport { Ignore = ignore, Never = never, Unsupported = unsupported };
    }

    private static bool LooksConfidential(string pattern)
    {
        var p = pattern.ToLowerInvariant();
        return ConfidentialHints.Any(h => p.Contains(h, StringComparison.Ordinal));
    }

    private static bool MentionsConfidentiality(string comment)
    {
        var c = comment.ToLowerInvariant();
        return SectionHints.Any(h => c.Contains(h, StringComparison.Ordinal));
    }
}
