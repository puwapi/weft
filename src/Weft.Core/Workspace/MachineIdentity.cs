using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Weft.Core.Workspace;

/// <param name="Id">Stable for the installation; a UUIDv7, so it sorts by creation time.</param>
/// <param name="Name">Freely renameable; the id never moves.</param>
/// <param name="Platform">For display only.</param>
public sealed record MachineIdentity(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("platform")] string Platform,
    [property: JsonPropertyName("createdUtc")] DateTimeOffset CreatedUtc)
{
    /// <remarks>
    /// Random, never derived from hostname or MAC: both change or are shared (cloned VMs), and
    /// two machines the remote believes are one is the hardest sync bug to diagnose. The
    /// hostname is only the default name.
    /// </remarks>
    public static MachineIdentity Mint(string? name = null) => new(
        Guid.CreateVersion7().ToString("n"),
        string.IsNullOrWhiteSpace(name) ? SafeHostName() : name.Trim(),
        Describe(),
        DateTimeOffset.UtcNow);

    /// <summary>OSVersion.Platform says "Unix" for both macOS and Linux, which is useless here.</summary>
    private static string Describe()
    {
        var os = OperatingSystem.IsMacOS() ? "macos"
               : OperatingSystem.IsWindows() ? "windows"
               : OperatingSystem.IsLinux() ? "linux"
               : "unknown";

        return $"{os}-{RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}";
    }

    private static string SafeHostName()
    {
        try
        {
            var h = Environment.MachineName;
            return string.IsNullOrWhiteSpace(h) ? "unnamed" : h;
        }
        catch (InvalidOperationException) { return "unnamed"; }
    }
}

[JsonSerializable(typeof(MachineIdentity))]
[JsonSourceGenerationOptions(WriteIndented = true)]
public sealed partial class MachineJson : JsonSerializerContext;

/// <remarks>
/// Under the home directory, not the workspace: a workspace-local identity would be copied
/// with it, giving two machines one id.
/// </remarks>
public static class MachineStore
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".weft", "machine.json");

    public static MachineIdentity? TryLoad(string? path = null)
    {
        var p = path ?? DefaultPath;
        if (!File.Exists(p)) return null;

        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(p), MachineJson.Default.MachineIdentity);
        }
        catch (JsonException)
        {
            // Never silently replaced: a new id would orphan everything this machine pushed.
            throw new InvalidOperationException(
                $"The machine identity at '{p}' is unreadable. Repair or remove it deliberately: " +
                "replacing it silently would give this machine a new identity and orphan its history.");
        }
    }

    public static MachineIdentity LoadOrMint(string? name = null, string? path = null)
    {
        var p = path ?? DefaultPath;
        var existing = TryLoad(p);
        if (existing is not null) return existing;

        var minted = MachineIdentity.Mint(name);
        Save(minted, p);
        return minted;
    }

    public static void Save(MachineIdentity id, string? path = null)
    {
        var p = path ?? DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, JsonSerializer.Serialize(id, MachineJson.Default.MachineIdentity));
    }
}
