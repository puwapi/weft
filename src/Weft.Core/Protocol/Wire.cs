using System.Text.Json.Serialization;

namespace Weft.Core.Protocol;

public static class WeftVersion
{
    /// <summary>
    /// Bumped only when a request or response shape changes, never with the binary: tying it to
    /// the build would make every release a forced upgrade on every machine.
    /// </summary>
    public const int Protocol = 1;

    /// <summary>
    /// Must match VersionPrefix in Directory.Build.props, which 'weft --version' prints (a test
    /// enforces it): they once drifted, and the number shown was not the number judged.
    /// </summary>
    public const string Build = "0.5.0";

    /// <summary>The oldest build the server accepts writes from.</summary>
    public const string MinClientHeader = "Weft-Min-Client";

    public const string ProtocolHeader = "Weft-Protocol";
}

/// <summary>Reachable without a token.</summary>
public sealed record ServerInfo(
    [property: JsonPropertyName("protocol")] int Protocol,
    [property: JsonPropertyName("minClient")] string MinClient,
    [property: JsonPropertyName("server")] string Server,
    [property: JsonPropertyName("workspace")] string WorkspaceFingerprint);

/// <param name="JoinSecret">Proves the operator meant to add this machine.</param>
/// <param name="WorkspaceFingerprint">
/// Non-secret: lets the server refuse a machine holding another key at enrolment, not months
/// later.
/// </param>
public sealed record EnrolRequest(
    [property: JsonPropertyName("joinSecret")] string JoinSecret,
    [property: JsonPropertyName("machineId")] string MachineId,
    [property: JsonPropertyName("machineName")] string MachineName,
    [property: JsonPropertyName("platform")] string Platform,
    [property: JsonPropertyName("workspace")] string WorkspaceFingerprint);

/// <summary>Shown once.</summary>
public sealed record EnrolResponse(
    [property: JsonPropertyName("token")] string Token,
    [property: JsonPropertyName("machineId")] string MachineId);

/// <summary>Asking first costs one round trip; uploading everything would send the whole workspace.</summary>
public sealed record MissingRequest(
    [property: JsonPropertyName("ids")] IReadOnlyList<string> Ids);

public sealed record MissingResponse(
    [property: JsonPropertyName("missing")] IReadOnlyList<string> Missing);

/// <param name="RevokedUtc">
/// Null while allowed in. A revoked machine keeps its row and pointer: its objects are what
/// someone would be recovering.
/// </param>
/// <param name="Pinned">
/// Whether the server knows what this head needs; null without a head or on an older
/// server. False blocks collection until the machine pushes with sessions.
/// </param>
public sealed record HeadEntry(
    [property: JsonPropertyName("machineId")] string MachineId,
    [property: JsonPropertyName("machineName")] string MachineName,
    [property: JsonPropertyName("platform")] string Platform,
    [property: JsonPropertyName("snapshot")] string? Snapshot,
    [property: JsonPropertyName("updatedUtc")] DateTimeOffset? UpdatedUtc,
    [property: JsonPropertyName("lastSeenUtc")] DateTimeOffset LastSeenUtc,
    [property: JsonPropertyName("revokedUtc")] DateTimeOffset? RevokedUtc = null,
    [property: JsonPropertyName("pinned")] bool? Pinned = null);

/// <remarks>
/// The join secret, never a bearer token: the revoked machine is usually the lost one, and it
/// holds a token but never the join secret.
/// </remarks>
public sealed record RevokeRequest(
    [property: JsonPropertyName("joinSecret")] string JoinSecret);

public sealed record HeadsResponse(
    [property: JsonPropertyName("heads")] IReadOnlyList<HeadEntry> Heads);

/// <summary>A machine can only ever move its own pointer.</summary>
/// <param name="Session">
/// Its ids become the head's pins. Null from an older client, and then nothing is collected.
/// </param>
public sealed record SetHeadRequest(
    [property: JsonPropertyName("snapshot")] string Snapshot,
    [property: JsonPropertyName("session")] string? Session = null);

/// <summary>Everything it asks about is kept until it lands or expires.</summary>
public sealed record PushSessionResponse(
    [property: JsonPropertyName("session")] string Session);

/// <summary>Authenticated by the join secret.</summary>
/// <param name="Apply">False, the default, reports and moves nothing.</param>
/// <param name="RetainDays">This run only.</param>
public sealed record GcRequest(
    [property: JsonPropertyName("joinSecret")] string JoinSecret,
    [property: JsonPropertyName("apply")] bool Apply = false,
    [property: JsonPropertyName("retainDays")] int? RetainDays = null);

public sealed record GcMachine(
    [property: JsonPropertyName("machineId")] string MachineId,
    [property: JsonPropertyName("machineName")] string MachineName);

/// <param name="Unpinned">Non-empty means nothing was done.</param>
/// <param name="UnretainableHeads">Superseded heads in the window without pins: the window cannot hold them.</param>
/// <param name="KeptYoung">Spared because written or confirmed recently.</param>
/// <param name="Stamp">The trash directory used, when anything moved.</param>
public sealed record GcResponse(
    [property: JsonPropertyName("refused")] bool Refused,
    [property: JsonPropertyName("unpinned")] IReadOnlyList<GcMachine> Unpinned,
    [property: JsonPropertyName("retainDays")] double RetainDays,
    [property: JsonPropertyName("liveHeads")] int LiveHeads,
    [property: JsonPropertyName("unretainableHeads")] int UnretainableHeads,
    [property: JsonPropertyName("liveObjects")] int LiveObjects,
    [property: JsonPropertyName("keptYoung")] int KeptYoung,
    [property: JsonPropertyName("candidates")] int Candidates,
    [property: JsonPropertyName("candidateBytes")] long CandidateBytes,
    [property: JsonPropertyName("applied")] bool Applied,
    [property: JsonPropertyName("stamp")] string? Stamp,
    [property: JsonPropertyName("purgedStamps")] int PurgedStamps,
    [property: JsonPropertyName("trashDays")] double TrashDays);

/// <summary>In a shape the client can act on.</summary>
public sealed record ApiError(
    [property: JsonPropertyName("error")] string Error,
    [property: JsonPropertyName("code")] string Code);

[JsonSerializable(typeof(ServerInfo))]
[JsonSerializable(typeof(EnrolRequest))]
[JsonSerializable(typeof(EnrolResponse))]
[JsonSerializable(typeof(MissingRequest))]
[JsonSerializable(typeof(MissingResponse))]
[JsonSerializable(typeof(HeadsResponse))]
[JsonSerializable(typeof(HeadEntry))]
[JsonSerializable(typeof(SetHeadRequest))]
[JsonSerializable(typeof(RevokeRequest))]
[JsonSerializable(typeof(PushSessionResponse))]
[JsonSerializable(typeof(GcRequest))]
[JsonSerializable(typeof(GcResponse))]
[JsonSerializable(typeof(ApiError))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
public sealed partial class WireJson : JsonSerializerContext;
