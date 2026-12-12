using System.Security.Cryptography;
using System.Text;

namespace Weft.Core.Store;

/// <remarks>
/// <b>Frozen forever.</b> Every chunk boundary ever written depends on these values: changing
/// one re-cuts every file and the whole store silently re-uploads. A format break, not a
/// tweak. Derived from SHA-256 so anyone can re-check it, unlike a transcribed magic table.
/// </remarks>
public static class Gear
{
    /// <summary>Part of the frozen definition: changing it changes every value.</summary>
    private const string Seed = "weft/gear/v1/";

    /// <summary>
    /// An array, not a span accessor: indexed once per byte of every file read. Treat as
    /// read-only.
    /// </summary>
    public static readonly ulong[] Table = Build();

    private static ulong[] Build()
    {
        var t = new ulong[256];
        Span<byte> digest = stackalloc byte[32];

        for (var i = 0; i < 256; i++)
        {
            var input = Encoding.ASCII.GetBytes(Seed + i.ToString());
            SHA256.HashData(input, digest);
            t[i] = BitConverter.ToUInt64(digest[..8]);
        }

        return t;
    }
}
