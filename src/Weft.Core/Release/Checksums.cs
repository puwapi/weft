namespace Weft.Core.Release;

/// <summary>
/// Parsed rather than substring-matched: a download verified against the wrong line reports
/// success, which is worse than no check.
/// </summary>
public static class Checksums
{
    /// <summary>Null when the asset is not listed.</summary>
    public static string? For(string sumsFile, string assetName)
    {
        foreach (var raw in sumsFile.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            // Split on whitespace: sha256sum separates with two spaces in text mode, ' *' in binary.
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;

            var digest = parts[0];
            if (digest.Length != 64) continue;

            var name = parts[^1].TrimStart('*');

            // Compared whole: a future 'weft-linux-x64-musl' would match 'weft-linux-x64' as a prefix.
            if (string.Equals(name, assetName, StringComparison.Ordinal))
                return digest.ToLowerInvariant();
        }

        return null;
    }
}
