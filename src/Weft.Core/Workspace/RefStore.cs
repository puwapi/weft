using System.Text.Json;
using System.Text.Json.Serialization;
using Weft.Core.Store;

namespace Weft.Core.Workspace;

/// <remarks>
/// The one mutable thing on disk, so the only place a crash can leave inconsistency: written
/// by temp-and-rename, it is either the old snapshot or the new one.
/// </remarks>
public sealed class RefStore(string metaDir)
{
    private string HeadPath => Path.Combine(metaDir, "HEAD");

    public ChunkId? ReadHead()
    {
        if (!File.Exists(HeadPath)) return null;

        var text = File.ReadAllText(HeadPath).Trim();
        return ChunkId.TryParse(text, out var id) ? id : null;
    }

    public void WriteHead(ChunkId id)
    {
        Directory.CreateDirectory(metaDir);

        var temp = HeadPath + ".tmp";
        File.WriteAllText(temp, id.ToString() + "\n");
        File.Move(temp, HeadPath, overwrite: true);
    }

    /// <summary>
    /// Answers the question the tool exists for: does this work exist anywhere but on this disk?
    /// </summary>
    private string PushedPath => Path.Combine(metaDir, "PUSHED");

    public ChunkId? ReadPushed()
    {
        if (!File.Exists(PushedPath)) return null;
        return ChunkId.TryParse(File.ReadAllText(PushedPath).Trim(), out var id) ? id : null;
    }

    public void WritePushed(ChunkId id)
    {
        Directory.CreateDirectory(metaDir);
        var temp = PushedPath + ".tmp";
        File.WriteAllText(temp, id.ToString() + "\n");
        File.Move(temp, PushedPath, overwrite: true);
    }

    private string RemoteHeadsPath => Path.Combine(metaDir, "REMOTE_HEADS");

    /// <summary>By LOCAL snapshot id.</summary>
    /// <remarks>
    /// Written by a pull, the only moment both names are known, so a merge needs no network.
    /// </remarks>
    public void WriteRemoteHeads(IReadOnlyList<RemoteHead> heads)
    {
        Directory.CreateDirectory(metaDir);

        var temp = RemoteHeadsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(heads, RefJson.Default.IReadOnlyListRemoteHead));
        File.Move(temp, RemoteHeadsPath, overwrite: true);
    }

    public IReadOnlyList<RemoteHead> ReadRemoteHeads()
    {
        if (!File.Exists(RemoteHeadsPath)) return [];

        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(RemoteHeadsPath),
                RefJson.Default.IReadOnlyListRemoteHead) ?? [];
        }
        catch (JsonException) { return []; }
    }
}

/// <summary>At the last pull.</summary>
public sealed record RemoteHead(
    [property: JsonPropertyName("machineId")] string MachineId,
    [property: JsonPropertyName("machineName")] string MachineName,
    [property: JsonPropertyName("snapshot")] string Snapshot,
    [property: JsonPropertyName("seenUtc")] DateTimeOffset SeenUtc);

[JsonSerializable(typeof(IReadOnlyList<RemoteHead>))]
[JsonSourceGenerationOptions(WriteIndented = true)]
public sealed partial class RefJson : JsonSerializerContext;
