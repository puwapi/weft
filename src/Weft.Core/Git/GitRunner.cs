using System.Diagnostics;
using System.Text;

namespace Weft.Core.Git;

public readonly record struct GitResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Ok => ExitCode == 0;

    public string[] Lines => StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                                   .Select(l => l.TrimEnd('\r'))
                                   .ToArray();
}

/// <remarks>
/// Shells out to git instead of linking libgit2, which diverges on gitignore, worktrees and
/// sparse checkout and ignores hooks, credential helpers and the SSH agent. Asking git costs
/// ~100 ms for 49 repositories in parallel.
/// </remarks>
public sealed class GitRunner
{
    private readonly string _git;
    private readonly TimeSpan _timeout;

    public GitRunner(string gitPath = "git", TimeSpan? timeout = null)
    {
        _git = gitPath;
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
    }

    public Task<GitResult> RunAsync(string workingDirectory, CancellationToken ct, params string[] args)
        => RunAsync(workingDirectory, null, ct, args);

    /// <param name="environment">
    /// This invocation only: points git at a throwaway index so a capture never disturbs what
    /// the user staged.
    /// </param>
    public async Task<GitResult> RunAsync(
        string workingDirectory, IReadOnlyDictionary<string, string>? environment,
        CancellationToken ct, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _git,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var a in args) psi.ArgumentList.Add(a);

        // Non-interactive and independent of the environment: a credential prompt would hang a
        // background scan, and a user alias or pager would corrupt the parsed output.
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";   // never take index.lock just to read
        psi.Environment["GIT_PAGER"] = "cat";
        psi.Environment["LC_ALL"] = "C";               // stable, parseable messages

        foreach (var (k, v) in environment ?? new Dictionary<string, string>())
            psi.Environment[k] = v;

        using var proc = new Process { StartInfo = psi };
        if (!proc.Start())
            return new GitResult(-1, "", "could not start git");

        // Drained concurrently: reading one to the end deadlocks once git fills the other pipe,
        // which only happens on large repositories.
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_timeout);

        try
        {
            await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(proc);
            return new GitResult(-1, "", $"git timed out after {_timeout.TotalSeconds:0}s: git {string.Join(' ', args)}");
        }

        return new GitResult(proc.ExitCode,
            await outTask.ConfigureAwait(false),
            await errTask.ConfigureAwait(false));
    }

    private static void TryKill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { /* already gone */ }
        catch (NotSupportedException) { /* platform refuses tree kill */ }
    }

    /// <summary>Which version, or null when no usable git is on PATH.</summary>
    public async Task<string?> ProbeAsync(CancellationToken ct = default)
    {
        try
        {
            var r = await RunAsync(Environment.CurrentDirectory, ct, "--version").ConfigureAwait(false);
            return r.Ok ? r.StdOut.Trim() : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }   // not on PATH
    }
}
