using System.Runtime.InteropServices;

namespace Weft.Core.Release;

/// <summary>
/// Must match the release workflow's uploads exactly: derived here so a rename breaks a test,
/// not 'weft up' on one platform.
/// </summary>
public static class ReleaseTarget
{
    public static string? AssetName(string os, string architecture)
    {
        var suffix = os switch
        {
            "macos" => "macos",
            "linux" => "linux",
            "windows" => "windows",
            _ => null,
        };
        if (suffix is null) return null;

        var arch = architecture switch
        {
            "x64" or "x86_64" or "amd64" => "x64",
            "arm64" or "aarch64" => "arm64",
            _ => null,
        };
        if (arch is null) return null;

        return $"weft-{suffix}-{arch}" + (suffix == "windows" ? ".exe" : "");
    }

    public static string? Current()
    {
        var os = OperatingSystem.IsMacOS() ? "macos"
               : OperatingSystem.IsLinux() ? "linux"
               : OperatingSystem.IsWindows() ? "windows"
               : null;

        return os is null
            ? null
            : AssetName(os, RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant());
    }
}
