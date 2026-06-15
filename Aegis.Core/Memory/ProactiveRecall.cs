namespace Aegis.Core.Memory;

/// <summary>
/// TASK-17b proactive recall. OFF by default — unsolicited recall is exactly what
/// makes assistants feel invasive. When ON: at most ONE suggestion per session,
/// derived ONLY from logged facts (launch frequency), never from inferred preference,
/// and always an offer — never an action.
/// </summary>
public sealed class ProactiveRecall(MemoryStore memory)
{
    private const int WindowDays = 30;
    private const int MinLaunches = 3; // below this it's noise, not a habit

    public bool Enabled { get; set; }
    private bool _firedThisSession;

    /// <summary>Returns a one-time suggestion string, or null. Marks the session fired
    /// only when it actually surfaces something.</summary>
    public string? TryGetSuggestion()
    {
        if (!Enabled || _firedThisSession) return null;

        // A frequently-launched app that no routine already opens — offer to capture it.
        var routineSteps = memory.ListRoutines()
            .SelectMany(name => memory.GetRoutine(name) ?? [])
            .ToList();
        var top = memory.LaunchCounts(WindowDays)
            .Where(x => x.Count >= MinLaunches)
            .FirstOrDefault(x => !routineSteps.Any(s => s.Contains(x.App, StringComparison.OrdinalIgnoreCase)));

        if (top.App is null) return null;

        _firedThisSession = true;
        return $"You've opened {top.App} {top.Count} times this month — want me to save a routine or alias for it? (Say no and I'll drop it.)";
    }

    /// <summary>New session — allow one suggestion again.</summary>
    public void ResetSession() => _firedThisSession = false;
}
