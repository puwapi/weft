namespace Weft.Core.Merge;

/// <summary>A region both sides changed differently: only a person can settle it.</summary>
/// <param name="BaseStart">Where in the base the disagreement begins.</param>
public sealed record Diff3Conflict(
    int BaseStart,
    IReadOnlyList<string> Base,
    IReadOnlyList<string> Ours,
    IReadOnlyList<string> Theirs);

public sealed record Diff3Result(
    IReadOnlyList<string> Lines,
    IReadOnlyList<Diff3Conflict> Conflicts)
{
    public bool Clean => Conflicts.Count == 0;
}

/// <remarks>
/// The common ancestor tells "they added a line" from "I deleted one". Independent changes
/// are both applied; the same region changed differently is a conflict, unless changed to
/// the same thing.
/// </remarks>
public static class Diff3
{
    public static Diff3Result Merge(
        IReadOnlyList<string> baseLines,
        IReadOnlyList<string> ours,
        IReadOnlyList<string> theirs,
        int maxEdits = LineDiff.DefaultMaxEdits)
    {
        var ourHunks = LineDiff.Compute(baseLines, ours, maxEdits);
        var theirHunks = LineDiff.Compute(baseLines, theirs, maxEdits);

        if (ourHunks.Count == 0) return new Diff3Result(theirs, []);
        if (theirHunks.Count == 0) return new Diff3Result(ours, []);

        var output = new List<string>(Math.Max(ours.Count, theirs.Count));
        var conflicts = new List<Diff3Conflict>();

        var basePos = 0;
        var oi = 0;
        var ti = 0;

        while (oi < ourHunks.Count || ti < theirHunks.Count)
        {
            var nextOur = oi < ourHunks.Count ? ourHunks[oi].BaseStart : int.MaxValue;
            var nextTheir = ti < theirHunks.Count ? theirHunks[ti].BaseStart : int.MaxValue;
            var nextChange = Math.Min(nextOur, nextTheir);

            // Base lines neither side touched are copied through untouched.
            for (; basePos < nextChange; basePos++) output.Add(baseLines[basePos]);

            // Grow the window until it holds whole hunks from both sides: cutting one would drop part
            // of an edit silently.
            var start = nextChange;
            var oStart = oi;
            var tStart = ti;

            // Everything beginning exactly here: two insertions at one point are a real conflict, their
            // order cannot be inferred.
            var end = start;
            while (oi < ourHunks.Count && ourHunks[oi].BaseStart == start)
            { end = Math.Max(end, ourHunks[oi].BaseEnd); oi++; }
            while (ti < theirHunks.Count && theirHunks[ti].BaseStart == start)
            { end = Math.Max(end, theirHunks[ti].BaseEnd); ti++; }

            // Then whatever begins STRICTLY INSIDE the window: a hunk starting where this one ends
            // touched none of its lines. '<=' made adjacent edits collide, which diff3 resolves.
            bool grew;
            do
            {
                grew = false;

                while (oi < ourHunks.Count && ourHunks[oi].BaseStart < end)
                { end = Math.Max(end, ourHunks[oi].BaseEnd); oi++; grew = true; }

                while (ti < theirHunks.Count && theirHunks[ti].BaseStart < end)
                { end = Math.Max(end, theirHunks[ti].BaseEnd); ti++; grew = true; }
            }
            while (grew);

            end = Math.Min(end, baseLines.Count);

            var ourText = Project(baseLines, ours, ourHunks, oStart, oi, start, end);
            var theirText = Project(baseLines, theirs, theirHunks, tStart, ti, start, end);

            var touchedByUs = oi > oStart;
            var touchedByThem = ti > tStart;

            if (touchedByUs && touchedByThem)
            {
                if (Same(ourText, theirText))
                {
                    // Same edit on both sides: not a disagreement.
                    output.AddRange(ourText);
                }
                else
                {
                    conflicts.Add(new Diff3Conflict(
                        start, Sub(baseLines, start, end), ourText, theirText));

                    // Nothing written for a conflict: a half-merged file on disk looks finished.
                }
            }
            else
            {
                output.AddRange(touchedByUs ? ourText : theirText);
            }

            basePos = end;
        }

        for (; basePos < baseLines.Count; basePos++) output.Add(baseLines[basePos]);

        return new Diff3Result(output, conflicts);
    }

    /// <summary>What one side says in place of base lines [start, end).</summary>
    private static List<string> Project(
        IReadOnlyList<string> baseLines, IReadOnlyList<string> side,
        IReadOnlyList<Hunk> hunks, int from, int to, int start, int end)
    {
        var result = new List<string>();
        var at = start;

        for (var i = from; i < to; i++)
        {
            var h = hunks[i];

            for (var b = at; b < Math.Min(h.BaseStart, end); b++) result.Add(baseLines[b]);

            for (var o = h.OtherStart; o < h.OtherEnd; o++) result.Add(side[o]);
            at = Math.Max(at, h.BaseEnd);
        }

        for (var b = at; b < end; b++) result.Add(baseLines[b]);
        return result;
    }

    private static List<string> Sub(IReadOnlyList<string> src, int start, int end)
    {
        var r = new List<string>(Math.Max(0, end - start));
        for (var i = start; i < end && i < src.Count; i++) r.Add(src[i]);
        return r;
    }

    private static bool Same(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
        return true;
    }
}
