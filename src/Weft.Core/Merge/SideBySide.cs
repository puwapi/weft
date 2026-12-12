namespace Weft.Core.Merge;

public enum SideKind
{
    /// <summary>Both sides say the same thing.</summary>
    Same,

    /// <summary>Both sides have a line here and they differ.</summary>
    Changed,

    /// <summary>Only the left side has this line.</summary>
    OnlyLeft,

    /// <summary>Only the right side has this line.</summary>
    OnlyRight,
}

/// <param name="LeftNumber">1-based, 0 when absent.</param>
/// <param name="RightNumber">1-based, 0 when absent.</param>
public readonly record struct SideRow(SideKind Kind, string? Left, string? Right, int LeftNumber, int RightNumber);

/// <remarks>
/// Built on the merge's own diff, so the screen cannot show a difference the merge did not
/// see. Rows are padded, not compacted, so the two columns stay in step.
/// </remarks>
public static class SideBySide
{
    public static IReadOnlyList<SideRow> Align(
        IReadOnlyList<string> left, IReadOnlyList<string> right, int maxEdits = LineDiff.DefaultMaxEdits)
    {
        var hunks = LineDiff.Compute(left, right, maxEdits);
        var rows = new List<SideRow>(Math.Max(left.Count, right.Count));

        var l = 0;
        var r = 0;

        foreach (var h in hunks)
        {
            // Unchanged run before the hunk. Both sides advance together.
            while (l < h.BaseStart)
            {
                rows.Add(new SideRow(SideKind.Same, left[l], right[r], l + 1, r + 1));
                l++;
                r++;
            }

            var take = Math.Max(h.BaseLength, h.OtherLength);
            for (var i = 0; i < take; i++)
            {
                var hasLeft = i < h.BaseLength;
                var hasRight = i < h.OtherLength;

                var kind = hasLeft && hasRight ? SideKind.Changed
                         : hasLeft ? SideKind.OnlyLeft
                         : SideKind.OnlyRight;

                rows.Add(new SideRow(
                    kind,
                    hasLeft ? left[h.BaseStart + i] : null,
                    hasRight ? right[h.OtherStart + i] : null,
                    hasLeft ? h.BaseStart + i + 1 : 0,
                    hasRight ? h.OtherStart + i + 1 : 0));
            }

            l = h.BaseEnd;
            r = h.OtherEnd;
        }

        while (l < left.Count && r < right.Count)
        {
            rows.Add(new SideRow(SideKind.Same, left[l], right[r], l + 1, r + 1));
            l++;
            r++;
        }

        return rows;
    }

    /// <summary>Lets a reader jump past a long identical prefix.</summary>
    public static IReadOnlyList<int> DifferingRows(IReadOnlyList<SideRow> rows)
    {
        var result = new List<int>();
        for (var i = 0; i < rows.Count; i++)
            if (rows[i].Kind != SideKind.Same) result.Add(i);
        return result;
    }
}

/// <summary>
/// Two long lines differing near their end truncate to the same prefix: cutting from the
/// left puts the difference on screen.
/// </summary>
public static class LineFraming
{
    /// <param name="width">Characters available for the text itself.</param>
    /// <param name="margin">How much context to keep before the first difference.</param>
    public static (string Left, string Right) Frame(string? left, string? right, int width, int margin = 8)
    {
        if (width < 8) width = 8;

        var l = Flatten(left);
        var r = Flatten(right);

        // One side absent, or both the same: nothing to align on.
        if (left is null || right is null)
            return (Clip(l, width), Clip(r, width));

        var diff = FirstDifference(l, r);
        if (diff < 0) return (Clip(l, width), Clip(r, width));

        if (diff < width - 1) return (Clip(l, width), Clip(r, width));

        var from = Math.Max(0, diff - margin);
        return (Shift(l, from, width), Shift(r, from, width));
    }

    private static int FirstDifference(string a, string b)
    {
        var n = Math.Min(a.Length, b.Length);
        for (var i = 0; i < n; i++) if (a[i] != b[i]) return i;
        return a.Length == b.Length ? -1 : n;
    }

    private static string Shift(string text, int from, int width)
    {
        if (from >= text.Length) return "…";

        var rest = text[from..];
        return "…" + (rest.Length <= width - 1 ? rest : rest[..Math.Max(1, width - 2)] + "…");
    }

    private static string Clip(string text, int width)
        => text.Length <= width ? text : text[..Math.Max(1, width - 1)] + "…";

    private static string Flatten(string? text)
        => text is null ? "" : text.Replace('\t', ' ');
}
