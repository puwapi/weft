using System.Text;
using System.Text.RegularExpressions;

namespace Weft.Core.Safety;

/// <param name="Line">1-based.</param>
/// <param name="Excerpt">Enough context to find it, with the secret itself masked.</param>
public sealed record SecretFinding(string Kind, int Line, string Excerpt);

/// <remarks>
/// Carried work is a patch over tracked files, which path rules cannot catch, and everything
/// recorded reaches the server: this is the last place. Deliberately narrow: false positives
/// train people to pass --force, and a scanner everyone bypasses is worse than none.
/// </remarks>
public static partial class SecretScanner
{
    private static readonly (string Kind, Regex Pattern)[] Patterns =
    [
        ("private key",        PrivateKey()),
        ("AWS access key",     AwsKey()),
        ("GitHub token",       GitHubToken()),
        ("Stripe live key",    StripeLive()),
        ("Slack token",        SlackToken()),
        ("Google API key",     GoogleKey()),
        ("OpenAI key",         OpenAiKey()),
        ("Anthropic key",      AnthropicKey()),
        ("JSON Web Token",     JsonWebToken()),
        ("connection string with password", ConnectionString()),
        ("PEM certificate bundle",          PemBlock()),
    ];

    /// <summary>UTF-8 only: a false positive on a JPEG helps nobody.</summary>
    public static IReadOnlyList<SecretFinding> Scan(ReadOnlySpan<byte> content)
    {
        if (content.IndexOf((byte)0) >= 0) return [];

        var text = Encoding.UTF8.GetString(content);
        var findings = new List<SecretFinding>();
        var lines = text.Split('\n');

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length is 0 or > 4000) continue;   // a minified bundle is not where secrets hide

            foreach (var (kind, pattern) in Patterns)
            {
                var m = pattern.Match(line);
                if (!m.Success) continue;

                findings.Add(new SecretFinding(kind, i + 1, Mask(line, m)));
                break;   // one finding per line is enough to stop the snapshot
            }
        }

        return findings;
    }

    /// <summary>
    /// None of the secret: the message lands in scrollback and pastes, and printing the key would
    /// be its own leak.
    /// </summary>
    private static string Mask(string line, Match match)
    {
        var trimmed = line.TrimStart();
        var offset = match.Index - (line.Length - trimmed.Length);

        var masked = offset >= 0 && offset < trimmed.Length
            ? string.Concat(
                trimmed.AsSpan(0, offset),
                match.Length > 8 ? match.Value[..4] + new string('*', 12) : new string('*', 8),
                trimmed.AsSpan(Math.Min(trimmed.Length, offset + match.Length)))
            : new string('*', 16);

        return masked.Length > 120 ? masked[..120] + "..." : masked;
    }

    // A prefix plus a fixed length, issued by one service: not something typed by accident.
    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----")] private static partial Regex PrivateKey();
    [GeneratedRegex(@"-----BEGIN CERTIFICATE-----")] private static partial Regex PemBlock();
    [GeneratedRegex(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b")] private static partial Regex AwsKey();
    [GeneratedRegex(@"\bgh[pousr]_[A-Za-z0-9]{36,}\b")] private static partial Regex GitHubToken();
    [GeneratedRegex(@"\b(?:sk|rk)_live_[A-Za-z0-9]{20,}\b")] private static partial Regex StripeLive();
    [GeneratedRegex(@"\bxox[abposr]-[A-Za-z0-9-]{10,}\b")] private static partial Regex SlackToken();
    [GeneratedRegex(@"\bAIza[0-9A-Za-z_\-]{35}\b")] private static partial Regex GoogleKey();
    [GeneratedRegex(@"\bsk-[A-Za-z0-9]{20,}\b")] private static partial Regex OpenAiKey();
    [GeneratedRegex(@"\bsk-ant-[A-Za-z0-9\-_]{20,}\b")] private static partial Regex AnthropicKey();
    [GeneratedRegex(@"\beyJ[A-Za-z0-9_\-]{10,}\.eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}")] private static partial Regex JsonWebToken();

    // A password inside a URL: the scheme list keeps it to connection strings, and a
    // non-trivial password keeps it off placeholders.
    [GeneratedRegex(@"\b(?:postgres(?:ql)?|mysql|mongodb(?:\+srv)?|redis|amqp|mssql)://[^\s:/@]+:(?!password\b|changeme\b|xxx+\b|\*+\b|<)[^\s:/@]{6,}@")]
    private static partial Regex ConnectionString();
}
