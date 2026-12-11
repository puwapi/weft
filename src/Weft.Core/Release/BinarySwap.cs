namespace Weft.Core.Release;

/// <summary>Why an update cannot be written.</summary>
public sealed record SwapObstacle(string Reason, string? Remedy = null);

/// <summary>
/// On Unix a rename replaces the path while the running process keeps its inode. On Windows
/// the running file cannot be written or deleted but can be RENAMED: it is moved aside, and
/// removed at the next start.
/// </summary>
public static class BinarySwap
{
    /// <summary>Name of a superseded binary still running.</summary>
    public const string OldSuffix = ".weft-old";

    /// <summary>Whether this process is a published binary that can replace itself.</summary>
    /// <remarks>
    /// Under 'dotnet run' the executable is the dotnet host: replacing it would replace the
    /// user's SDK.
    /// </remarks>
    public static SwapObstacle? CanReplace(string target)
    {
        if (!File.Exists(target))
            return new SwapObstacle($"'{target}' is not there", "reinstall weft");

        var name = Path.GetFileNameWithoutExtension(target);
        if (name.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return new SwapObstacle(
                "this is running through the .NET host rather than as an installed binary",
                "build and install it, or use the installer");

        // Probed by writing: an immutable flag, a read-only mount or a denying directory all look
        // writable from the permission bits.
        var probe = target + ".weft-write-probe";
        try
        {
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return null;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return new SwapObstacle(
                $"cannot write next to '{target}' ({e.GetType().Name})",
                OperatingSystem.IsWindows()
                    ? "run the terminal as administrator, or reinstall somewhere you own"
                    : $"try: sudo weft up   (or reinstall with WEFT_BIN_DIR set to somewhere you own)");
        }
        finally
        {
            try { if (File.Exists(probe)) File.Delete(probe); } catch (IOException) { }
        }
    }

    public static void Replace(string target, string staged)
    {
        if (!OperatingSystem.IsWindows())
        {
            // Set here: a file fetched over HTTP arrives 0644 whatever it was at build time.
            File.SetUnixFileMode(staged,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

            File.Move(staged, target, overwrite: true);
            return;
        }

        var aside = target + OldSuffix;

        // A leftover would make the rename fail and look like a new problem.
        try { if (File.Exists(aside)) File.Delete(aside); } catch (IOException) { }

        File.Move(target, aside, overwrite: true);

        try
        {
            File.Move(staged, target, overwrite: false);
        }
        catch
        {
            // Put the running binary back: an empty path after a half update would uninstall weft.
            try { File.Move(aside, target, overwrite: false); } catch (IOException) { }
            throw;
        }
    }

    /// <returns>True when something was cleaned up.</returns>
    /// <remarks>
    /// At start-up, since a running file cannot be deleted. A failure means it is still in use:
    /// silent, retried next time.
    /// </remarks>
    public static bool CleanupLeftovers(string target)
    {
        var aside = target + OldSuffix;
        if (!File.Exists(aside)) return false;

        try { File.Delete(aside); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
