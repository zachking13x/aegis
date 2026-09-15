namespace Aegis.Core;

/// <summary>
/// TASK-19R safety: ambient flag marking the current turn as coming from the phone.
/// Destructive tools consult it and refuse to fire without an explicit web-UI confirm
/// round-trip — spoken confirmation doesn't exist when you're not in the room.
/// AsyncLocal so it flows through the brain's async tool-execution chain.
/// </summary>
public static class RemoteGuard
{
    public sealed class Scope
    {
        // Settable so a task-level approval (start_screen_task) can be CONSUMED after it approves the task —
        // otherwise the single per-turn confirm tap would also blanket-approve every irreversible sub-action
        // in the same turn, defeating the "irreversible steps still ask" guarantee.
        public bool Confirmed { get; set; }
        public string? PendingAction { get; set; }
        // TASK-43: the full payload awaiting a web-UI confirm tap (recipients/subject/body).
        public Confirm.ActionPayload? PendingPayload { get; set; }
    }

    private static readonly AsyncLocal<Scope?> _current = new();

    public static Scope? Current => _current.Value;
    public static bool IsRemote => _current.Value is not null;

    /// <summary>Mark the calling async flow as a remote turn until disposed.</summary>
    public static IDisposable Begin(bool confirmed)
    {
        _current.Value = new Scope { Confirmed = confirmed };
        return new Resetter();
    }

    private sealed class Resetter : IDisposable
    {
        public void Dispose() => _current.Value = null;
    }
}
