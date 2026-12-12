using Weft.Core.Merge;

namespace Weft.Core.Ui;

/// <remarks>
/// Pure: no file, no drawing, no terminal. That is what makes testable the rules that go
/// wrong in a terminal UI (selection past the end, endless scroll, a destructive key live
/// on a screen where it means nothing).
/// </remarks>
public static class UiUpdate
{
    public static UiStep Handle(UiState state, UiKey key, int viewportRows)
    {
        // Help is modal: a key only closes it, so no conflict gets resolved while reading the list.
        if (state.ShowHelp)
            return new UiStep(state with { ShowHelp = false, Status = null });

        return key switch
        {
            UiKey.Quit => new UiStep(state with { Quit = true }),
            UiKey.Help => new UiStep(state with { ShowHelp = true }),
            UiKey.Reload => new UiStep(state, new UiCommand.Reload()),

            _ => state.Screen switch
            {
                UiScreen.Overview => Overview(state, key),
                UiScreen.Conflicts => Conflicts(state, key, viewportRows),
                UiScreen.Diff => Diff(state, key, viewportRows),
                _ => new UiStep(state),
            },
        };
    }

    private static UiStep Overview(UiState s, UiKey key) => key switch
    {
        // Reachable only when there is something to see.
        UiKey.NextScreen or UiKey.Enter when s.Data.Conflicts.Count > 0
            => new UiStep(s with { Screen = UiScreen.Conflicts, Selected = 0, Status = null }),

        _ => new UiStep(s),
    };

    private static UiStep Conflicts(UiState s, UiKey key, int viewportRows)
    {
        var count = s.Data.Conflicts.Count;
        if (count == 0) return new UiStep(s with { Screen = UiScreen.Overview });

        return key switch
        {
            UiKey.Up => new UiStep(s with { Selected = Math.Max(0, s.Selected - 1), Status = null }),
            UiKey.Down => new UiStep(s with { Selected = Math.Min(count - 1, s.Selected + 1), Status = null }),
            UiKey.PageUp => new UiStep(s with { Selected = Math.Max(0, s.Selected - viewportRows) }),
            UiKey.PageDown => new UiStep(s with { Selected = Math.Min(count - 1, s.Selected + viewportRows) }),
            UiKey.Home => new UiStep(s with { Selected = 0 }),
            UiKey.End => new UiStep(s with { Selected = count - 1 }),

            UiKey.Enter => new UiStep(s with { Screen = UiScreen.Diff, Scroll = 0, Status = null }),
            UiKey.NextScreen or UiKey.Back => new UiStep(s with { Screen = UiScreen.Overview, Status = null }),

            UiKey.TakeOurs => Resolve(s, ours: true),
            UiKey.TakeTheirs => Resolve(s, ours: false),

            _ => new UiStep(s),
        };
    }

    private static UiStep Diff(UiState s, UiKey key, int viewportRows)
    {
        var conflict = s.CurrentConflict;
        if (conflict is null) return new UiStep(s with { Screen = UiScreen.Conflicts });

        var rows = SideBySide.Align(conflict.Ours, conflict.Theirs).Count;

        // The last line reaches the top of the viewport and no further, or the file seems to vanish.
        var maxScroll = Math.Max(0, rows - 1);

        return key switch
        {
            UiKey.Up => new UiStep(s with { Scroll = Math.Max(0, s.Scroll - 1) }),
            UiKey.Down => new UiStep(s with { Scroll = Math.Min(maxScroll, s.Scroll + 1) }),
            UiKey.PageUp => new UiStep(s with { Scroll = Math.Max(0, s.Scroll - viewportRows) }),
            UiKey.PageDown => new UiStep(s with { Scroll = Math.Min(maxScroll, s.Scroll + viewportRows) }),
            UiKey.Home => new UiStep(s with { Scroll = 0 }),
            UiKey.End => new UiStep(s with { Scroll = maxScroll }),

            UiKey.Back or UiKey.Enter => new UiStep(s with { Screen = UiScreen.Conflicts, Scroll = 0 }),
            UiKey.NextScreen => new UiStep(s with { Screen = UiScreen.Overview, Scroll = 0 }),

            UiKey.TakeOurs => Resolve(s, ours: true),
            UiKey.TakeTheirs => Resolve(s, ours: false),

            _ => new UiStep(s),
        };
    }

    /// <remarks>
    /// The row stays until the loop reloads after the write: removing it before the write
    /// succeeded would tell the user something untrue.
    /// </remarks>
    private static UiStep Resolve(UiState s, bool ours)
    {
        var conflict = s.CurrentConflict;
        if (conflict is null) return new UiStep(s);

        UiCommand command = ours
            ? new UiCommand.TakeOurs(conflict.Path)
            : new UiCommand.TakeTheirs(conflict.Path);

        return new UiStep(
            s with { Screen = UiScreen.Conflicts, Scroll = 0 },
            command);
    }

    /// <summary>Resolving the last conflict shrinks the list under a selection that was valid.</summary>
    public static UiState Rebind(UiState previous, UiData fresh, string? status = null)
    {
        var screen = previous.Screen;
        if (fresh.Conflicts.Count == 0 && screen is UiScreen.Conflicts or UiScreen.Diff)
            screen = UiScreen.Overview;

        return previous with
        {
            Data = fresh,
            Screen = screen,
            Selected = Math.Clamp(previous.Selected, 0, Math.Max(0, fresh.Conflicts.Count - 1)),
            Scroll = 0,
            Status = status,
        };
    }
}
