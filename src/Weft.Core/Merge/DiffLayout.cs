namespace Weft.Core.Merge;

public readonly record struct DiffCells(
    SideKind Kind, string LeftNumber, string Left, string RightNumber, string Right);

/// <remarks>
/// Padded here, not by a table that sizes columns from content: unequal columns wrap one
/// side and bias a choice between equals. Pure, so it is testable without a terminal.
/// </remarks>
public static class DiffLayout
{
    /// <summary>Width of each line-number gutter.</summary>
    public const int GutterWidth = 4;

    /// <summary>Characters the frame and separators take.</summary>
    public const int Chrome = 13;

    /// <summary>How wide each text column can be, for a given total width.</summary>
    public static int ColumnFor(int totalWidth)
        => Math.Max(10, (totalWidth - Chrome - GutterWidth * 2) / 2);

    /// <param name="first">First row to lay out.</param>
    /// <param name="count">How many rows.</param>
    public static IReadOnlyList<DiffCells> Lay(
        IReadOnlyList<SideRow> rows, int first, int count, int column)
    {
        var result = new List<DiffCells>(count);

        for (var i = first; i < Math.Min(rows.Count, first + count); i++)
        {
            var row = rows[i];
            var (left, right) = LineFraming.Frame(row.Left, row.Right, column);

            result.Add(new DiffCells(
                row.Kind,
                Number(row.LeftNumber),
                Pad(row.Kind is SideKind.OnlyRight ? "·" : left, column),
                Number(row.RightNumber),
                Pad(row.Kind is SideKind.OnlyLeft ? "·" : right, column)));
        }

        return result;
    }

    private static string Number(int n)
        => (n == 0 ? "" : n.ToString()).PadLeft(GutterWidth)[^GutterWidth..];

    /// <summary>
    /// Exactly the column: one character too wide pushes the right side off screen. The
    /// truncation is unreached defence in depth, kept independent of LineFraming's bound.
    /// </summary>
    private static string Pad(string text, int column)
        => text.Length >= column ? text[..column] : text.PadRight(column);
}
