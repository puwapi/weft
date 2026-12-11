namespace Weft.Core.Store;

/// <summary>
/// Content-defined boundaries re-align a few kilobytes past an edit, so an edit costs one
/// chunk instead of re-uploading a file whose fixed blocks all shifted. FastCDC with
/// normalised chunking (Xia et al., 2016): stricter mask before the target, looser after.
/// </summary>
public static class FastCdc
{
    /// <summary>No boundary is looked for below this.</summary>
    public const int MinSize = 2 * 1024;

    /// <summary>Target average.</summary>
    public const int AvgSize = 8 * 1024;

    /// <summary>A cut is forced here whatever the content says.</summary>
    public const int MaxSize = 64 * 1024;

    // Masks from the FastCDC paper for an 8 KB target; the resulting distribution is checked
    // by test, not assumed.
    private const ulong MaskS = 0x0003590703530000UL;
    private const ulong MaskL = 0x0000d90003530000UL;

    /// <summary>Length of the chunk at the start of <paramref name="data"/>.</summary>
    public static int NextCut(ReadOnlySpan<byte> data)
    {
        var n = data.Length;
        if (n <= MinSize) return n;
        if (n > MaxSize) n = MaxSize;

        // Hoisted: indexed once per byte scanned.
        var gear = Gear.Table;

        var normal = Math.Min(AvgSize, n);
        ulong fp = 0;
        var i = MinSize;

        // Below the target size: strict mask, boundaries are rare.
        for (; i < normal; i++)
        {
            fp = (fp << 1) + gear[data[i]];
            if ((fp & MaskS) == 0) return i;
        }

        // Past the target size: loose mask, a boundary turns up quickly.
        for (; i < n; i++)
        {
            fp = (fp << 1) + gear[data[i]];
            if ((fp & MaskL) == 0) return i;
        }

        return n;
    }

    public static IEnumerable<(int Offset, int Length)> Split(ReadOnlyMemory<byte> data)
    {
        var offset = 0;
        while (offset < data.Length)
        {
            var len = NextCut(data.Span[offset..]);
            yield return (offset, len);
            offset += len;
        }
    }
}
