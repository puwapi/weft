using System.Globalization;
using System.Text;

namespace Weft.Core.Store;

/// <param name="Path">Relative to the workspace root, '/'-separated.</param>
/// <param name="ModifiedUtc">To the millisecond.</param>
/// <param name="Executable">
/// The only permission bit carried: read and write bits belong to the receiving account,
/// and copying them between users makes files unreadable on arrival.
/// </param>
/// <param name="Chunks">In order: their concatenation reproduces the file exactly.</param>
public sealed record FileEntry(
    string Path,
    long Size,
    DateTimeOffset ModifiedUtc,
    bool Executable,
    IReadOnlyList<ChunkId> Chunks);

/// <remarks>
/// Stored as an ordinary object, chunked by content: since entries are sorted, adding a file
/// changes the one chunk its line lands in. Incrementality comes from storage, with no delta
/// chain, compaction or periodic full manifest (9 113 files make ~1.4 MB).
/// </remarks>
public sealed class Manifest
{
    public const string Header = "weft-manifest 1";

    /// <summary>
    /// Sorted ordinally, never by culture: a locale-dependent order would give two machines
    /// different bytes for identical content and defeat deduplication.
    /// </summary>
    public IReadOnlyList<FileEntry> Entries { get; }

    public Manifest(IEnumerable<FileEntry> entries)
        => Entries = entries.OrderBy(e => e.Path, StringComparer.Ordinal).ToList();

    public long TotalBytes => Entries.Sum(e => e.Size);

    public byte[] Serialise()
    {
        var sb = new StringBuilder(Entries.Count * 128);
        sb.Append(Header).Append('\n');

        foreach (var e in Entries)
        {
            sb.Append(Escape(e.Path)).Append('\t')
              .Append(e.Size.ToString(CultureInfo.InvariantCulture)).Append('\t')
              .Append(e.ModifiedUtc.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)).Append('\t')
              .Append(e.Executable ? 'x' : '-').Append('\t');

            for (var i = 0; i < e.Chunks.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(e.Chunks[i].ToString());
            }

            sb.Append('\n');
        }

        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    public static Manifest Parse(ReadOnlySpan<byte> data)
    {
        var text = Encoding.UTF8.GetString(data);
        var lines = text.Split('\n');

        if (lines.Length == 0 || lines[0] != Header)
            throw new InvalidDataException(
                $"not a weft manifest, or a format this build does not understand (expected '{Header}')");

        var entries = new List<FileEntry>(lines.Length);

        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0) continue;

            var f = line.Split('\t');
            if (f.Length != 5) throw new InvalidDataException($"malformed manifest line {i + 1}");

            var chunks = f[4].Length == 0
                ? []
                : f[4].Split(',').Select(h => ChunkId.Parse(h)).ToList();

            entries.Add(new FileEntry(
                Unescape(f[0]),
                long.Parse(f[1], CultureInfo.InvariantCulture),
                DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(f[2], CultureInfo.InvariantCulture)),
                f[3] == "x",
                chunks));
        }

        return new Manifest(entries);
    }

    /// <summary>A tab or newline in a filename is legal everywhere and would corrupt the line format.</summary>
    private static string Escape(string path)
    {
        if (path.AsSpan().IndexOfAny('\\', '\t', '\n') < 0) return path;

        var sb = new StringBuilder(path.Length + 8);
        foreach (var c in path)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '\t': sb.Append("\\t"); break;
                case '\n': sb.Append("\\n"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    private static string Unescape(string path)
    {
        if (!path.Contains('\\')) return path;

        var sb = new StringBuilder(path.Length);
        for (var i = 0; i < path.Length; i++)
        {
            if (path[i] != '\\' || i + 1 >= path.Length) { sb.Append(path[i]); continue; }

            switch (path[++i])
            {
                case '\\': sb.Append('\\'); break;
                case 't': sb.Append('\t'); break;
                case 'n': sb.Append('\n'); break;
                default: sb.Append('\\').Append(path[i]); break;
            }
        }
        return sb.ToString();
    }
}
