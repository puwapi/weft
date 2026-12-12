using Spectre.Console;
using Weft.Core.Store;
using Weft.Core.Ui;
using Weft.Core.Workspace;

namespace Weft.Cli.Tui;

/// <remarks>
/// As thin as possible: everything testable lives in <see cref="UiUpdate"/> and
/// <see cref="TuiView"/>, and what is left here cannot be unit tested.
/// </remarks>
internal static class TuiApp
{
    public static async Task<int> RunAsync(string? rootOverride, CancellationToken ct)
    {
        var root = WeftRoot.Discover(rootOverride ?? Directory.GetCurrentDirectory());
        if (!root.IsInitialised)
        {
            AnsiConsole.MarkupLine("[red]No workspace here.[/] [dim]Run [bold]weft init[/] first.[/]");
            return 1;
        }

        // Refused with a reason rather than drawing escape codes into a pipe.
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            AnsiConsole.MarkupLine("[red]weft tui needs a terminal.[/] "
                + "[dim]Input or output is redirected. The other commands all work in a pipe.[/]");
            return 2;
        }

        var store = new ObjectStore(root.StorePath);
        var state = UiState.From(await TuiData.LoadAsync(root, ct).ConfigureAwait(false));

        AnsiConsole.Clear();
        AnsiConsole.Cursor.Hide();

        try
        {
            while (!state.Quit)
            {
                var (width, height) = TerminalSize();

                AnsiConsole.Clear();
                AnsiConsole.Write(TuiView.Render(state, width, height));

                var key = Read(ct);
                if (key is null) break;   // cancelled

                var step = UiUpdate.Handle(state, key.Value, Math.Max(3, height - 10));
                state = step.State;

                if (step.Command is null) continue;

                switch (step.Command)
                {
                    case UiCommand.Reload:
                        state = UiUpdate.Rebind(state, await TuiData.LoadAsync(root, ct).ConfigureAwait(false), "reloaded");
                        break;

                    default:
                        // Reloaded after the decision, so a row only disappears once the file really changed.
                        var note = TuiData.Resolve(root, store, step.Command);
                        state = UiUpdate.Rebind(state, await TuiData.LoadAsync(root, ct).ConfigureAwait(false), note);
                        break;
                }
            }
        }
        finally
        {
            AnsiConsole.Cursor.Show();
            AnsiConsole.Clear();
        }

        return 0;
    }

    /// <remarks>
    /// Console.WindowWidth THROWS without a reported size (sizeless pty, some ssh sessions, CI):
    /// COLUMNS and LINES come next, then a plain default.
    /// </remarks>
    private static (int Width, int Height) TerminalSize()
    {
        var width = 0;
        var height = 0;

        try { width = Console.WindowWidth; height = Console.WindowHeight; }
        catch (IOException) { }
        catch (PlatformNotSupportedException) { }

        if (width <= 0) int.TryParse(Environment.GetEnvironmentVariable("COLUMNS"), out width);
        if (height <= 0) int.TryParse(Environment.GetEnvironmentVariable("LINES"), out height);

        return (Math.Max(60, width == 0 ? 100 : width),
                Math.Max(12, height == 0 ? 30 : height));
    }

    /// <summary>Null when the run is cancelled.</summary>
    private static UiKey? Read(CancellationToken ct)
    {
        // Polled, so Ctrl+C is honoured instead of leaving the terminal without a cursor.
        while (!ct.IsCancellationRequested)
        {
            if (!Console.KeyAvailable) { Thread.Sleep(20); continue; }
            return Map(Console.ReadKey(intercept: true));
        }

        return null;
    }

    private static UiKey Map(ConsoleKeyInfo k) => k.Key switch
    {
        ConsoleKey.UpArrow or ConsoleKey.K => UiKey.Up,
        ConsoleKey.DownArrow or ConsoleKey.J => UiKey.Down,
        ConsoleKey.PageUp => UiKey.PageUp,
        ConsoleKey.PageDown or ConsoleKey.Spacebar => UiKey.PageDown,
        ConsoleKey.Home or ConsoleKey.G => UiKey.Home,
        ConsoleKey.End => UiKey.End,
        ConsoleKey.Enter or ConsoleKey.RightArrow => UiKey.Enter,
        ConsoleKey.Escape or ConsoleKey.Backspace or ConsoleKey.LeftArrow => UiKey.Back,
        ConsoleKey.Tab => UiKey.NextScreen,
        ConsoleKey.Q => UiKey.Quit,
        ConsoleKey.R => UiKey.Reload,
        ConsoleKey.O => UiKey.TakeOurs,
        ConsoleKey.T => UiKey.TakeTheirs,
        _ => k.KeyChar switch
        {
            '?' or 'h' => UiKey.Help,
            _ => UiKey.None,
        },
    };
}
