using Spectre.Console;
using Weft.Core.Git;
using Weft.Core.Store;
using Weft.Core.Workspace;

namespace Weft.Cli.Commands;

internal static class SnapshotCommand
{
    public static async Task<int> RunAsync(string? rootOverride, bool verbose, bool noCarry, CancellationToken ct)
    {
        var root = WeftRoot.Discover(rootOverride ?? Directory.GetCurrentDirectory());

        if (!root.IsInitialised)
        {
            AnsiConsole.MarkupLine($"[red]No workspace at[/] [blue]{Markup.Escape(root.Path)}[/]");
            AnsiConsole.MarkupLine("[dim]Run [bold]weft init[/] first. weft will not create one as a side effect of a snapshot.[/]");
            return 1;
        }

        var git = new GitRunner();
        if (await git.ProbeAsync(ct).ConfigureAwait(false) is null)
        {
            AnsiConsole.MarkupLine("[red]git is not on PATH.[/]");
            return 1;
        }

        var machine = MachineStore.LoadOrMint();
        var store = new ObjectStore(root.StorePath);
        var engine = new SnapshotEngine(root, store, git);

        SnapshotResult result = default!;
        try
        {
            await AnsiConsole.Status()
                .Spinner(Spinner.Known.Dots)
                .StartAsync("Reading the workspace...", async _ =>
                {
                    result = await engine.CreateAsync(machine, carryWork: !noCarry, ct: ct).ConfigureAwait(false);
                }).ConfigureAwait(false);
        }
        catch (SecretsFoundException e)
        {
            return ReportSecrets(e);
        }

        Render(result, store, machine, verbose);
        return 0;
    }

    /// <summary>Blocks and says exactly where the credential is.</summary>
    private static int ReportSecrets(SecretsFoundException e)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[red]Refusing to record: this looks like a credential.[/]");
        AnsiConsole.WriteLine();

        var t = new Table().Border(TableBorder.Rounded).BorderColor(Color.Red);
        t.AddColumn("Where");
        t.AddColumn("In");
        t.AddColumn("What it looks like");
        t.AddColumn("Line");
        t.AddColumn("Context");

        foreach (var h in e.Findings.Take(20))
            t.AddRow(
                Markup.Escape(h.Where),
                h.Origin == SecretOrigin.LooseFile ? "[dim]file[/]" : "[dim]uncommitted[/]",
                Markup.Escape(h.Finding.Kind),
                h.Finding.Line.ToString(),
                $"[dim]{Markup.Escape(h.Finding.Excerpt)}[/]");

        AnsiConsole.Write(t);
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[dim]Everything recorded reaches the server, so this is the last place to catch it.[/]");

        // '--no-carry' only when it would help: for a loose file it changes nothing.
        AnsiConsole.MarkupLine(e.Findings.All(h => h.Origin == SecretOrigin.CarriedWork)
            ? "[dim]Take it out of the file, or run [bold]weft snapshot --no-carry[/] to record everything "
              + "except uncommitted work.[/]"
            : "[dim]Take it out of the file, or add its path to [bold].weftnever[/] if the file itself is "
              + "the secret.[/]");
        return 4;
    }

    private static void Render(SnapshotResult r, ObjectStore store, MachineIdentity machine, bool verbose)
    {
        AnsiConsole.WriteLine();

        if (r.NoChange)
        {
            AnsiConsole.MarkupLine($"[dim]Nothing changed since[/] [blue]{r.Id.ToString()[..12]}[/][dim]. No snapshot recorded.[/]");
            AnsiConsole.MarkupLine($"[dim]{r.FilesRead} files read in {r.ElapsedMs} ms.[/]");
            return;
        }

        AnsiConsole.MarkupLine($"[green]Snapshot[/] [blue]{r.Id.ToString()[..12]}[/] "
            + $"[dim]on {Markup.Escape(machine.Name)}[/]");
        AnsiConsole.WriteLine();

        var t = new Table().Border(TableBorder.None).HideHeaders();
        t.AddColumn(new TableColumn("k").PadRight(3));
        t.AddColumn("v");

        t.AddRow("Loose files", $"[bold]{r.Snapshot.FileCount}[/] [dim]{Bytes(r.Snapshot.TotalBytes)}[/]");

        var d = r.Diff;
        t.AddRow("Changed", d.IsEmpty
            ? "[dim]nothing[/]"
            : $"[green]+{d.Added.Count}[/] [yellow]~{d.Changed.Count}[/] [red]-{d.Removed.Count}[/]");

        // What a push would send against what the workspace holds: content only, the manifest
        // beside it, so the share cannot exceed 100%.
        var share = r.Snapshot.TotalBytes == 0 ? 0 : (double)r.NewBytes / r.Snapshot.TotalBytes;
        t.AddRow("To send", r.NewChunks == 0 && r.ManifestBytes == 0 && r.CarriedBytes == 0
            ? "[dim]nothing new[/]"
            : $"[bold]{Bytes(r.NewBytes)}[/] [dim]in {r.NewChunks} chunks, {share:P2} of the workspace"
              + $"  (+{Bytes(r.ManifestBytes)} manifest"
              + (r.CarriedBytes > 0 ? $", +{Bytes(r.CarriedBytes)} carried" : "") + ")[/]");

        var (objects, storedBytes) = store.Measure();
        t.AddRow("Store", $"[dim]{objects} objects, {Bytes(storedBytes)}[/]");
        t.AddRow("Repositories", $"[dim]{r.Snapshot.Repos.Count(x => x.IsPrimary)} "
            + $"({r.Snapshot.Repos.Count} working trees)[/]");
        t.AddRow("Took", $"[dim]{r.ElapsedMs} ms[/]");

        AnsiConsole.Write(t);

        // Reported every time: a branch on one disk is invisible because nobody thought to look.
        var carried = r.Carried;
        if (carried.Count > 0)
        {
            t.AddRow("Carried", $"[green]{carried.Count}[/] [dim]checkout(s), "
                + $"{carried.Sum(c => c.ChangedFiles)} uncommitted file(s)[/]");
        }

        var dirty = r.Snapshot.Repos.Where(x => x.DirtyFiles > 0).ToList();
        if (dirty.Count > 0)
        {
            AnsiConsole.WriteLine();
            var w = new Table().Border(TableBorder.Rounded).BorderColor(Color.Yellow);
            w.AddColumn("[yellow]Uncommitted[/]");
            w.AddColumn("Branch");
            w.AddColumn(new TableColumn("Files").RightAligned());
            w.AddColumn("Recorded");

            var carriedPaths = r.Carried.Select(c => c.RepoPath).ToHashSet(StringComparer.Ordinal);

            foreach (var x in dirty.OrderByDescending(x => x.DirtyFiles))
                w.AddRow(Markup.Escape(x.Path),
                    x.Branch.Length == 0 ? "[dim](detached)[/]" : Markup.Escape(x.Branch),
                    x.DirtyFiles.ToString(),
                    carriedPaths.Contains(x.Path) ? "[green]yes[/]" : "[red]no[/]");

            AnsiConsole.Write(w);
        }

        if (!verbose) return;

        foreach (var (label, colour, paths) in new (string, string, IEnumerable<string>)[]
        {
            ("Added", "green", d.Added.Select(e => e.Path)),
            ("Changed", "yellow", d.Changed.Select(e => e.To.Path)),
            ("Removed", "red", d.Removed.Select(e => e.Path)),
        })
        {
            var list = paths.ToList();
            if (list.Count == 0) continue;

            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine($"[{colour}]{label}[/]");
            foreach (var p in list.Take(50)) AnsiConsole.MarkupLine($"  [dim]{Markup.Escape(p)}[/]");
            if (list.Count > 50) AnsiConsole.MarkupLine($"  [dim]and {list.Count - 50} more[/]");
        }
    }

    private static string Bytes(long n) => n switch
    {
        < 1024 => $"{n} B",
        < 1024 * 1024 => $"{n / 1024.0:F1} KB",
        < 1024L * 1024 * 1024 => $"{n / 1024.0 / 1024:F1} MB",
        _ => $"{n / 1024.0 / 1024 / 1024:F2} GB",
    };
}
