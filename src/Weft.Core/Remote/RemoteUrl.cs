namespace Weft.Core.Remote;

/// <param name="Url">Normalised; meaningful only when accepted.</param>
/// <param name="Refusal">Null when accepted.</param>
/// <param name="Warning">Accepted, but worth saying out loud.</param>
public sealed record UrlVerdict(string Url, string? Refusal, string? Warning)
{
    public bool Ok => Refusal is null;
}

/// <remarks>
/// Content is encrypted before it leaves, but the join secret and the bearer token travel
/// in the clear over HTTP: whoever takes them can enrol, download and fill the disk, yet not
/// read. Hence a warning about credentials, not content: an overstated refusal gets
/// bypassed by reflex. Loopback is exempt: no path to sit on, and it is the first-run path.
/// </remarks>
public static class RemoteUrl
{
    public static UrlVerdict Check(string raw, bool allowInsecure = false)
    {
        var text = (raw ?? "").Trim();

        if (text.Length == 0)
            return Refuse("A server URL is required, for example https://weft.example.");

        // A bare host gets HTTPS: assuming it can only be safer than what was typed.
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
            return Refuse($"'{raw}' is not a URL. Expected something like https://weft.example.");

        if (uri.Scheme is not ("http" or "https"))
            return Refuse($"weft speaks HTTP, not '{uri.Scheme}'. Expected https://{uri.Host}.");

        if (!string.IsNullOrEmpty(uri.UserInfo))
            return Refuse(
                "Do not put credentials in the URL. They would be written to .weft/remote.json and "
                + "repeated in every log and error message along the way. Pass --join instead.");

        var normalised = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');

        if (uri.Scheme == "https") return new UrlVerdict(normalised, null, null);

        // Loopback: nothing to intercept, and this is the first-run path.
        if (uri.IsLoopback) return new UrlVerdict(normalised, null, null);

        if (!allowInsecure)
            return Refuse(
                $"Refusing to send credentials over plain HTTP to {uri.Host}.\n"
                + "Your files would still be encrypted, but the join secret and this machine's token "
                + "would not: anyone on the path could take them, enrol, and download every object.\n"
                + $"Use https://{uri.Host}{(uri.IsDefaultPort ? "" : ":" + uri.Port)}, or pass --insecure "
                + "if that host is only reachable over a private network you trust.");

        return new UrlVerdict(normalised, null,
            $"Plain HTTP to {uri.Host}: the join secret and this machine's token travel unprotected. "
            + "Your files stay encrypted. Only do this on a network nobody else is on.");
    }

    /// <summary>
    /// A saved remote is never refused, which would strand the work: the warning is just
    /// repeated on every push and pull so it does not become invisible.
    /// </summary>
    public static string? WarnAbout(string savedUrl)
        => Uri.TryCreate(savedUrl, UriKind.Absolute, out var uri)
            && uri.Scheme == "http"
            && !uri.IsLoopback
            ? $"This workspace talks to {uri.Host} over plain HTTP. Files stay encrypted; this "
              + "machine's token does not."
            : null;

    private static UrlVerdict Refuse(string why) => new("", why, null);
}
