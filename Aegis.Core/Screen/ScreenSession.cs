namespace Aegis.Core.Screen;

/// <summary>
/// The "task-approve, then autonomous" state for screen-acting. Zach approves a screen TASK once
/// (start_screen_task); that opens a session in which Marvin may perform REVERSIBLE actions (click/focus/
/// scroll/type) without re-asking, while every IRREVERSIBLE action (submit/send/buy/delete) still gates
/// individually — the guardrail that stops on-screen text from steering the run. A session is bounded three
/// ways so it can't run away: a step budget, a wall-clock expiry, and the fact that it only lives for the
/// turn it was approved in (the controller ends it when the next user turn begins). Thread-safe.
/// </summary>
public sealed class ScreenSession
{
    private readonly object _lock = new();
    private readonly List<string> _log = new();
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);

    public bool IsActive { get; private set; }
    public string Goal { get; private set; } = "";
    public int StepsRemaining { get; private set; }
    public DateTime StartedUtc { get; private set; }

    /// <summary>One live "watch it work" event — the current phase, a plain-language line, steps left, and
    /// whether it went through. Raised on the calling (tool) thread; a UI subscriber marshals to its thread.</summary>
    public sealed record ScreenActivity(string Kind, string Text, int StepsRemaining, bool Ok);

    /// <summary>Fires on every screen-task step so a live surface (the status overlay) can show what Marvin is
    /// doing AS it does it — the point of "watch it work". Kinds: start, look, act, gate, done, stop.</summary>
    public event Action<ScreenActivity>? Activity;

    /// <summary>Emit a live activity line. Safe to call any time; the UI only shows it during a watched task.</summary>
    public void Report(string kind, string text, bool ok = true)
    {
        int steps;
        lock (_lock) steps = StepsRemaining;
        Activity?.Invoke(new ScreenActivity(kind, text, steps, ok)); // handlers run outside the lock
    }

    /// <summary>Open a session for an approved task with a hard step budget.</summary>
    public void Begin(string goal, int maxSteps)
    {
        lock (_lock)
        {
            IsActive = true;
            Goal = goal;
            StepsRemaining = Math.Clamp(maxSteps, 1, 40);
            StartedUtc = DateTime.UtcNow;
            _log.Clear();
        }
        Report("start", $"Starting: {goal}");
    }

    /// <summary>Consume one step for a reversible action. Returns false (and ends the session) when the
    /// budget is spent or the session has expired — so the caller falls back to asking per-action.</summary>
    public bool TryConsumeStep(string actionDescription)
    {
        lock (_lock)
        {
            if (!IsActive) return false;
            if (DateTime.UtcNow - StartedUtc > MaxAge) { IsActive = false; return false; }
            if (StepsRemaining <= 0) { IsActive = false; return false; }
            StepsRemaining--;
            _log.Add(actionDescription);
            return true;
        }
    }

    public void End()
    {
        bool wasActive;
        lock (_lock) { wasActive = IsActive; IsActive = false; }
        if (wasActive) Report("done", "Screen task ended.");
    }

    /// <summary>Whether an active session still has budget and hasn't expired (without consuming a step).</summary>
    public bool IsLive
    {
        get { lock (_lock) { return IsActive && StepsRemaining > 0 && DateTime.UtcNow - StartedUtc <= MaxAge; } }
    }

    public IReadOnlyList<string> Log
    {
        get { lock (_lock) { return _log.ToList(); } }
    }
}
