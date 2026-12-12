using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Weft.Core.Merge;

public abstract record ContentResult
{
    /// <param name="Note">
    /// Set when the merge succeeded by a route worth telling the user about, so a non-obvious
    /// resolution never happens silently.
    /// </param>
    public sealed record Merged(byte[] Content, string? Note = null) : ContentResult;

    /// <summary>Nothing honest can be produced: a person has to look.</summary>
    public sealed record Conflict(string Reason, IReadOnlyList<Diff3Conflict> Regions) : ContentResult;
}

/// <remarks>
/// The order is the design: a line merge runs FIRST, even on structured formats, because it
/// keeps indentation, key order and comments; a structural merge re-serialises the whole
/// file. Structure is the fallback, which is exactly when it helps: keys added on both sides
/// conflict as text and merge as data.
/// </remarks>
public static class ContentMerge
{
    public static ContentResult Merge(string path, byte[] baseBytes, byte[] ours, byte[] theirs)
    {
        if (ours.AsSpan().SequenceEqual(theirs))
            return new ContentResult.Merged(ours);

        if (LooksBinary(ours) || LooksBinary(theirs) || LooksBinary(baseBytes))
            return new ContentResult.Conflict(
                "binary content cannot be merged; keep one version or the other", []);

        var text = MergeText(baseBytes, ours, theirs);
        if (text is ContentResult.Merged) return text;

        // The line merge failed. Structure may still settle it.
        var structural = TryStructural(path, baseBytes, ours, theirs);
        return structural ?? text;
    }

    private static ContentResult MergeText(byte[] baseBytes, byte[] ours, byte[] theirs)
    {
        var shape = TextShape.Of(ours, theirs);

        var b = shape.Split(baseBytes);
        var o = shape.Split(ours);
        var t = shape.Split(theirs);

        // Both sides only appended: as lines a conflict (insertion order cannot be inferred), as an
        // edit not, and it is how notes and logs grow. A non-empty base is required: with no shared
        // content the two files are unrelated, and stitching them would produce a file neither
        // machine wrote.
        if (b.Count > 0 && IsPrefix(b, o) && IsPrefix(b, t) && o.Count > b.Count && t.Count > b.Count)
        {
            var ourTail = o.Skip(b.Count).ToList();
            var theirTail = t.Skip(b.Count).ToList();

            // Ordered by content, never by who is asking: otherwise the two machines produce different
            // files from the same inputs and conflict again forever.
            var (first, second) = string.CompareOrdinal(string.Join('\n', ourTail), string.Join('\n', theirTail)) <= 0
                ? (ourTail, theirTail)
                : (theirTail, ourTail);

            var joined = b.Concat(first).Concat(second).ToList();
            return new ContentResult.Merged(shape.Join(joined),
                "both machines appended; kept both, ordered by content");
        }

        var result = Diff3.Merge(b, o, t);

        return result.Clean
            ? new ContentResult.Merged(shape.Join(result.Lines))
            : new ContentResult.Conflict(
                $"{result.Conflicts.Count} region(s) changed differently on both machines", result.Conflicts);
    }

    private static bool IsPrefix(IReadOnlyList<string> prefix, IReadOnlyList<string> whole)
    {
        if (prefix.Count > whole.Count) return false;
        for (var i = 0; i < prefix.Count; i++) if (prefix[i] != whole[i]) return false;
        return true;
    }

    private static ContentResult? TryStructural(string path, byte[] baseBytes, byte[] ours, byte[] theirs)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();

        return ext switch
        {
            ".json" or ".jsonc" => TryJson(baseBytes, ours, theirs),
            ".env" or ".properties" => TryKeyValue(baseBytes, ours, theirs),
            _ when Path.GetFileName(path).StartsWith(".env", StringComparison.Ordinal)
                => TryKeyValue(baseBytes, ours, theirs),
            _ => null,
        };
    }

    private static ContentResult? TryJson(byte[] baseBytes, byte[] ours, byte[] theirs)
    {
        JsonNode? b, o, t;
        try
        {
            b = Parse(baseBytes);
            o = Parse(ours);
            t = Parse(theirs);
        }
        catch (JsonException)
        {
            // Not valid JSON after all: fall back rather than claim a structural merge.
            return null;
        }

        var merged = MergeNode(b, o, t);
        if (merged is null) return null;

        var indent = DetectIndent(ours);

        // The null literal is written directly: JsonValue.Create((object?)null) needs runtime code
        // generation, so the native binary would throw here.
        var json = merged.Value is null
            ? "null"
            : merged.Value.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                IndentSize = indent,
            });

        return new ContentResult.Merged(
            Encoding.UTF8.GetBytes(json + "\n"),
            $"merged as JSON by key; the file was re-formatted with {indent}-space indentation");
    }

    /// <summary>
    /// A wrapper because null is a legitimate JSON value: bare, "merged to null" would read as
    /// "could not merge".
    /// </summary>
    private sealed record JsonMerge(JsonNode? Value);

    /// <summary>Null means the two sides genuinely disagree.</summary>
    private static JsonMerge? MergeNode(JsonNode? b, JsonNode? o, JsonNode? t)
    {
        if (Equal(o, t)) return new JsonMerge(o?.DeepClone());
        if (Equal(b, o)) return new JsonMerge(t?.DeepClone());
        if (Equal(b, t)) return new JsonMerge(o?.DeepClone());

        // Both sides changed it. Objects can still be reconciled key by key.
        if (o is JsonObject ourObject && t is JsonObject theirObject)
        {
            var baseObject = b as JsonObject;
            var result = new JsonObject();

            var names = ourObject.Select(p => p.Key)
                .Concat(theirObject.Select(p => p.Key))
                .Distinct(StringComparer.Ordinal);

            foreach (var name in names)
            {
                var inBase = baseObject is not null && baseObject.ContainsKey(name);
                var inOurs = ourObject.ContainsKey(name);
                var inTheirs = theirObject.ContainsKey(name);

                // In the base and gone on one side: a removal to honour, not an absence to fill in.
                if (inBase && (!inOurs || !inTheirs)) continue;

                baseObject?.TryGetPropertyValue(name, out var baseValue);
                JsonNode? bv = null;
                baseObject?.TryGetPropertyValue(name, out bv);

                ourObject.TryGetPropertyValue(name, out var ourValue);
                theirObject.TryGetPropertyValue(name, out var theirValue);

                var child = MergeNode(bv, inOurs ? ourValue : null, inTheirs ? theirValue : null);
                if (child is null) return null;

                result[name] = child.Value?.DeepClone();
            }

            return new JsonMerge(result);
        }

        // Arrays and scalars changed on both sides: an element-wise merge reorders, duplicates and
        // drops positional meaning. Refusing is honest.
        return null;
    }

    private static bool Equal(JsonNode? a, JsonNode? b)
    {
        if (a is null && b is null) return true;
        if (a is null || b is null) return false;
        return JsonNode.DeepEquals(a, b);
    }

    private static JsonNode? Parse(byte[] bytes)
    {
        if (bytes.Length == 0) return null;
        return JsonNode.Parse(bytes, documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
    }

    private static int DetectIndent(byte[] bytes)
    {
        foreach (var line in Encoding.UTF8.GetString(bytes).Split('\n'))
        {
            var spaces = 0;
            while (spaces < line.Length && line[spaces] == ' ') spaces++;
            if (spaces > 0 && spaces < line.Length) return spaces;
            if (line.StartsWith('\t')) return 4;
        }
        return 2;
    }

    private static ContentResult? TryKeyValue(byte[] baseBytes, byte[] ours, byte[] theirs)
    {
        var shape = TextShape.Of(ours, theirs);
        var b = ReadPairs(shape.Split(baseBytes));
        var o = ReadPairs(shape.Split(ours));
        var t = ReadPairs(shape.Split(theirs));

        if (b is null || o is null || t is null) return null;

        var merged = new List<string>();

        // Our key order, then keys only they have: reordering a file people read makes every
        // later diff unreadable.
        foreach (var key in o.Keys.Concat(t.Keys).Distinct(StringComparer.Ordinal))
        {
            b.TryGetValue(key, out var bv);
            var hasOur = o.TryGetValue(key, out var ov);
            var hasTheir = t.TryGetValue(key, out var tv);

            if (hasOur && hasTheir)
            {
                if (ov == tv) { merged.Add($"{key}={ov}"); continue; }
                if (bv == ov) { merged.Add($"{key}={tv}"); continue; }
                if (bv == tv) { merged.Add($"{key}={ov}"); continue; }
                return null;   // both set the same key to different values
            }

            // Present on one side only: removed by the other if the base had it,
            // otherwise newly added.
            var present = hasOur ? ov : tv;
            var wasInBase = b.ContainsKey(key);
            if (!wasInBase) merged.Add($"{key}={present}");
        }

        return new ContentResult.Merged(
            shape.Join(merged),
            "merged by key; comments and blank lines were not preserved");
    }

    /// <summary>Null when the text is not a plain list of key=value lines.</summary>
    private static Dictionary<string, string>? ReadPairs(IReadOnlyList<string> lines)
    {
        var pairs = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;

            var eq = line.IndexOf('=');
            if (eq <= 0) return null;

            pairs[line[..eq].Trim()] = line[(eq + 1)..];
        }

        return pairs;
    }

    /// <summary>
    /// Line endings and final newline, kept so a merge does not rewrite every line of a CRLF
    /// file.
    /// </summary>
    private sealed record TextShape(string Newline, bool TrailingNewline)
    {
        public static TextShape Of(byte[] ours, byte[] theirs)
        {
            var text = Encoding.UTF8.GetString(ours.Length > 0 ? ours : theirs);
            var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            return new TextShape(newline, text.EndsWith('\n'));
        }

        public IReadOnlyList<string> Split(byte[] bytes)
        {
            if (bytes.Length == 0) return [];

            var text = Encoding.UTF8.GetString(bytes);
            if (text.EndsWith('\n')) text = text[..^1];
            if (text.EndsWith('\r')) text = text[..^1];

            return text.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        }

        public byte[] Join(IReadOnlyList<string> lines)
        {
            if (lines.Count == 0) return [];
            var text = string.Join(Newline, lines);
            if (TrailingNewline) text += Newline;
            return Encoding.UTF8.GetBytes(text);
        }
    }

    /// <remarks>
    /// A NUL byte in the first kilobytes, as every diff tool tests. Erring towards binary costs a
    /// conflict; the other way would line-merge an image and destroy it.
    /// </remarks>
    private static bool LooksBinary(byte[] bytes)
        => bytes.AsSpan(0, Math.Min(bytes.Length, 8000)).IndexOf((byte)0) >= 0;
}
