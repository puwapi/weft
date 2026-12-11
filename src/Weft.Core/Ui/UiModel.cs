namespace Weft.Core.Ui;

public enum UiScreen
{
    /// <summary>Machines, and anything that wants attention.</summary>
    Overview,

    /// <summary>Files a pending merge could not settle.</summary>
    Conflicts,

    /// <summary>One conflicted file, both versions side by side.</summary>
    Diff,
}

/// <summary>Worst first.</summary>
public enum AttentionKind
{
    /// <summary>Uncommitted work that exists on this disk and nowhere else.</summary>
    WorkOnlyHere = 0,

    /// <summary>A merge is waiting on a decision.</summary>
    Conflict = 1,

    /// <summary>A checkout under a directory the OS may reclaim.</summary>
    VolatileWorktree = 2,

    /// <summary>Recorded here, not yet on the server.</summary>
    NotPushed = 3,

    /// <summary>A checkout outside the workspace, which weft cannot sync.</summary>
    ExternalWorktree = 4,
}

public sealed record MachineRow(string Name, string? Snapshot, DateTimeOffset? SeenUtc, bool IsThisOne);

public sealed record AttentionRow(AttentionKind Kind, string Subject, string Detail);

public sealed record ConflictRow(
    string Path, string Reason, IReadOnlyList<string> Ours, IReadOnlyList<string> Theirs);

/// <summary>Loaded once, replaced on reload.</summary>
public sealed record UiData
{
    public required string WorkspacePath { get; init; }
    public required string MachineName { get; init; }
    public required string? Head { get; init; }
    public required bool Pushed { get; init; }
    public required IReadOnlyList<MachineRow> Machines { get; init; }
    public required IReadOnlyList<AttentionRow> Attention { get; init; }
    public required IReadOnlyList<ConflictRow> Conflicts { get; init; }

    public static UiData Empty(string path, string machine) => new()
    {
        WorkspacePath = path,
        MachineName = machine,
        Head = null,
        Pushed = false,
        Machines = [],
        Attention = [],
        Conflicts = [],
    };
}

/// <remarks>
/// Kept apart from drawing and the key loop, so every navigation rule is a unit test rather
/// than something checked by watching the terminal.
/// </remarks>
public sealed record UiState
{
    public required UiData Data { get; init; }

    public UiScreen Screen { get; init; } = UiScreen.Overview;

    /// <summary>On the current list screen.</summary>
    public int Selected { get; init; }

    /// <summary>First visible row on the diff screen.</summary>
    public int Scroll { get; init; }

    /// <summary>A one-line note about what just happened.</summary>
    public string? Status { get; init; }

    public bool ShowHelp { get; init; }
    public bool Quit { get; init; }

    public ConflictRow? CurrentConflict =>
        Selected >= 0 && Selected < Data.Conflicts.Count ? Data.Conflicts[Selected] : null;

    public static UiState From(UiData data) => new()
    {
        Data = data,

        // Opens on the conflicts when there are any: the only thing here that blocks work.
        Screen = data.Conflicts.Count > 0 ? UiScreen.Conflicts : UiScreen.Overview,
    };
}

/// <summary>Named by intent rather than by keycap.</summary>
public enum UiKey
{
    None, Up, Down, PageUp, PageDown, Home, End,
    Enter, Back, Quit, Reload, Help,
    TakeOurs, TakeTheirs, NextScreen,
}

/// <summary>Returned, never performed here.</summary>
public abstract record UiCommand
{
    /// <summary>Keep this machine's version of a conflicted file.</summary>
    public sealed record TakeOurs(string Path) : UiCommand;

    /// <summary>Replace it with the other machine's version.</summary>
    public sealed record TakeTheirs(string Path) : UiCommand;

    public sealed record Reload : UiCommand;
}

public sealed record UiStep(UiState State, UiCommand? Command = null);
