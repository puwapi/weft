using System.Security.Cryptography;

namespace Weft.Core.Store;

/// <remarks>
/// Two 128-bit halves, so an id is a 32-byte value type: hundreds of thousands of them as
/// objects would cost a header and a pointer chase per lookup. SHA-256, not a faster hash: a
/// collision would serve other content than asked for, and it runs only on changed content.
/// </remarks>
public readonly record struct ChunkId(UInt128 High, UInt128 Low)
{
    public const int ByteLength = 32;
    public const int HexLength = 64;

    public static ChunkId Of(ReadOnlySpan<byte> content)
    {
        Span<byte> digest = stackalloc byte[ByteLength];
        SHA256.HashData(content, digest);
        return FromBytes(digest);
    }

    public static ChunkId FromBytes(ReadOnlySpan<byte> digest)
    {
        if (digest.Length != ByteLength)
            throw new ArgumentException($"a chunk id is {ByteLength} bytes, got {digest.Length}", nameof(digest));

        return new ChunkId(
            High: ReadBigEndian(digest[..16]),
            Low: ReadBigEndian(digest[16..]));
    }

    public void WriteTo(Span<byte> destination)
    {
        if (destination.Length < ByteLength)
            throw new ArgumentException("destination too small", nameof(destination));

        WriteBigEndian(destination[..16], High);
        WriteBigEndian(destination[16..32], Low);
    }

    /// <summary>Lowercase hex, 64 characters.</summary>
    public override string ToString()
    {
        Span<byte> b = stackalloc byte[ByteLength];
        WriteTo(b);
        return Convert.ToHexStringLower(b);
    }

    public static ChunkId Parse(ReadOnlySpan<char> hex)
    {
        if (hex.Length != HexLength)
            throw new FormatException($"a chunk id is {HexLength} hex characters, got {hex.Length}");

        Span<byte> b = stackalloc byte[ByteLength];
        if (!TryDecodeHex(hex, b)) throw new FormatException("not a valid hex chunk id");

        return FromBytes(b);
    }

    public static bool TryParse(ReadOnlySpan<char> hex, out ChunkId id)
    {
        id = default;
        if (hex.Length != HexLength) return false;

        Span<byte> b = stackalloc byte[ByteLength];
        if (!TryDecodeHex(hex, b)) return false;

        id = FromBytes(b);
        return true;
    }

    /// <summary>Sharding on the first byte keeps directories small enough for filesystems and tooling.</summary>
    public string Shard() => ToString()[..2];

    /// <summary>Without allocating and without throwing on bad input.</summary>
    private static bool TryDecodeHex(ReadOnlySpan<char> hex, Span<byte> destination)
    {
        if (hex.Length != destination.Length * 2) return false;

        for (var i = 0; i < destination.Length; i++)
        {
            var hi = Nibble(hex[i * 2]);
            var lo = Nibble(hex[i * 2 + 1]);
            if (hi < 0 || lo < 0) return false;
            destination[i] = (byte)((hi << 4) | lo);
        }

        return true;

        static int Nibble(char c) => c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'f' => c - 'a' + 10,
            >= 'A' and <= 'F' => c - 'A' + 10,
            _ => -1,
        };
    }

    private static UInt128 ReadBigEndian(ReadOnlySpan<byte> b)
    {
        UInt128 v = 0;
        foreach (var x in b) v = (v << 8) | x;
        return v;
    }

    private static void WriteBigEndian(Span<byte> b, UInt128 v)
    {
        for (var i = b.Length - 1; i >= 0; i--)
        {
            b[i] = (byte)(v & 0xFF);
            v >>= 8;
        }
    }
}
