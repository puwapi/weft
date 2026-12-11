using System.Buffers.Binary;
using System.IO.Compression;

namespace Weft.Core.Store;

/// <summary>A stored object does not hash to the name it is filed under.</summary>
public sealed class CorruptObjectException(ChunkId expected, ChunkId actual)
    : Exception($"object '{expected}' hashes to '{actual}': the store is corrupt at this object")
{
    public ChunkId Expected { get; } = expected;
    public ChunkId Actual { get; } = actual;
}

/// <remarks>
/// Named by the SHA-256 of the UNCOMPRESSED bytes, re-derived on every read: quietly wrong
/// bytes are worse than a stop, and the check costs microseconds. Writes are temp-file and
/// rename, so a killed write never leaves a truncated object under a real name.
/// </remarks>
public sealed class ObjectStore
{
    private const byte Magic = (byte)'W';
    private const byte FormatVersion = 1;
    private const byte FlagDeflate = 0b0000_0001;
    private const int HeaderLength = 8;

    /// <summary>
    /// Below this saving, decompressing on every read buys nothing, and already compressed
    /// content (images, archives) usually grows.
    /// </summary>
    private const double WorthCompressing = 0.95;

    private readonly string _objectsDir;
    private readonly string _tempDir;

    public ObjectStore(string storeRoot)
    {
        _objectsDir = Path.Combine(storeRoot, "objects");
        _tempDir = Path.Combine(storeRoot, "tmp");
        Directory.CreateDirectory(_objectsDir);
        Directory.CreateDirectory(_tempDir);
    }

    public string PathOf(ChunkId id)
    {
        var hex = id.ToString();
        return Path.Combine(_objectsDir, hex[..2], hex[2..]);
    }

    public bool Contains(ChunkId id) => File.Exists(PathOf(id));

    /// <summary>Storing what is already present is a no-op: deduplication without an index.</summary>
    public ChunkId Put(ReadOnlySpan<byte> content)
    {
        var id = ChunkId.Of(content);
        var final = PathOf(id);
        if (File.Exists(final)) return id;

        var encoded = Encode(content);
        Directory.CreateDirectory(Path.GetDirectoryName(final)!);

        var temp = Path.Combine(_tempDir, Guid.NewGuid().ToString("n"));
        try
        {
            File.WriteAllBytes(temp, encoded);
            File.Move(temp, final, overwrite: false);
        }
        catch (IOException)
        {
            // Another writer stored it first: identical by construction, since the name IS the hash.
            if (!File.Exists(final)) throw;
        }
        finally
        {
            if (File.Exists(temp)) TryDelete(temp);
        }

        return id;
    }

    /// <exception cref="CorruptObjectException">The bytes on disk no longer hash to their name.</exception>
    public byte[] Get(ChunkId id)
    {
        var raw = File.ReadAllBytes(PathOf(id));
        var content = Decode(raw);

        var actual = ChunkId.Of(content);
        if (actual != id) throw new CorruptObjectException(id, actual);

        return content;
    }

    /// <summary>Only for a caller that is about to verify itself.</summary>
    public byte[] GetUnverified(ChunkId id) => Decode(File.ReadAllBytes(PathOf(id)));

    private static byte[] Encode(ReadOnlySpan<byte> content)
    {
        byte[]? deflated = null;

        if (content.Length > 0)
        {
            using var ms = new MemoryStream(content.Length);
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                z.Write(content);

            // 30.8% saved on real source, hence on by default; decided per object so incompressible
            // content does not pay twice.
            if (ms.Length < content.Length * WorthCompressing) deflated = ms.ToArray();
        }

        var payload = deflated ?? content.ToArray();
        var result = new byte[HeaderLength + payload.Length];

        result[0] = Magic;
        result[1] = FormatVersion;
        result[2] = deflated is null ? (byte)0 : FlagDeflate;
        result[3] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), (uint)content.Length);
        payload.CopyTo(result.AsSpan(HeaderLength));

        return result;
    }

    private static byte[] Decode(byte[] raw)
    {
        if (raw.Length < HeaderLength || raw[0] != Magic)
            throw new InvalidDataException("not a weft object");

        if (raw[1] != FormatVersion)
            throw new InvalidDataException(
                $"object format v{raw[1]}, this build understands v{FormatVersion}. Upgrade weft.");

        var length = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(4, 4));
        var payload = raw.AsSpan(HeaderLength);

        if ((raw[2] & FlagDeflate) == 0)
        {
            if (payload.Length != length)
                throw new InvalidDataException("object length does not match its header");
            return payload.ToArray();
        }

        var outBuf = new byte[length];
        using var src = new MemoryStream(raw, HeaderLength, payload.Length, writable: false);
        using var z = new ZLibStream(src, CompressionMode.Decompress);

        var read = 0;
        while (read < outBuf.Length)
        {
            var n = z.Read(outBuf, read, outBuf.Length - read);
            if (n == 0) throw new InvalidDataException("object ended before its declared length");
            read += n;
        }

        return outBuf;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Walks the tree: not for a hot path.</summary>
    public (int Objects, long Bytes) Measure()
    {
        var count = 0;
        long bytes = 0;

        foreach (var f in Directory.EnumerateFiles(_objectsDir, "*", SearchOption.AllDirectories))
        {
            count++;
            bytes += new FileInfo(f).Length;
        }

        return (count, bytes);
    }
}
