using System.Globalization;

namespace Weft.Core.Release;

public enum UpdateVerdict
{
    UpToDate,

    /// <summary>A newer one exists.</summary>
    Available,

    /// <summary>Newer than anything published: normally a local build.</summary>
    Ahead,

    /// <summary>One of the two versions could not be read.</summary>
    Unknown,
}

public sealed record UpdateDecision(UpdateVerdict Verdict, Version? Current, Version? Latest)
{
    /// <remarks>
    /// Tags carry a leading 'v', builds do not. Refusing to decide on an unreadable version is
    /// deliberate: treating it as older would push an update onto a self-made build.
    /// </remarks>
    public static UpdateDecision Between(string currentVersion, string latestTag)
    {
        var current = Parse(currentVersion);
        var latest = Parse(latestTag);

        if (current is null || latest is null) return new UpdateDecision(UpdateVerdict.Unknown, current, latest);

        return new UpdateDecision(
            latest > current ? UpdateVerdict.Available
            : latest == current ? UpdateVerdict.UpToDate
            : UpdateVerdict.Ahead,
            current, latest);
    }

    private static Version? Parse(string text)
    {
        var t = text.Trim();
        if (t.StartsWith('v') || t.StartsWith('V')) t = t[1..];

        // '0.3.0+abc123' is '0.3.0': compared as strings, it would offer the running version.
        var cut = t.IndexOfAny(['+', '-']);
        if (cut > 0) t = t[..cut];

        return Version.TryParse(t, out var v) ? v : null;
    }

    public string Describe() => Verdict switch
    {
        UpdateVerdict.UpToDate => $"already on {Current}",
        UpdateVerdict.Available => $"{Current} is installed, {Latest} is published",
        UpdateVerdict.Ahead => $"{Current} is newer than the published {Latest}",
        _ => "could not compare versions",
    };

    public override string ToString() => Describe();

    public static string Tag(Version v) => "v" + v.ToString(3);

    internal static string Invariant(int n) => n.ToString(CultureInfo.InvariantCulture);
}
