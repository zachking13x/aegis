namespace Aegis.Core.Memory;

/// <summary>
/// TASK-38 + drift: observe-and-confirm startup learning. It records which apps appear in the boot window
/// (observed ACTIONS, not inferred preference). With NO routine yet, after the same cluster shows on ~3
/// days it offers ONCE to save it. With a routine ALREADY saved, it keeps watching and — when you've
/// started consistently opening something NEW that isn't in the routine — offers ONCE to ADD it (it never
/// rewrites or drops on its own). Every change still needs a yes; that consent step is the whole design.
/// </summary>
public sealed class StartupLearner(MemoryStore memory)
{
    public const int MinDays = 3;
    public const int LookbackDays = 14;
    public const int DeclineCooldownDays = 30;
    public const string RoutineName = "startup";
    private const string DecisionKey = "startup-cluster";
    private const string DriftKeyPrefix = "startup-drift";

    private bool _suggestedThisSession;
    private List<string>? _pendingDrift;   // apps a pending drift offer would ADD
    private string? _pendingDriftKey;       // decision key for that specific set (so a "no" only mutes THAT set)

    // Background/system noise that shows up post-boot but isn't a "routine app".
    private static readonly string[] Noise =
        { "webview", "crashpad", "helper", "host", "service", "update", "installer", "background", "runtime", "broker" };

    /// <summary>Record the apps observed in this boot's window (one row per day).</summary>
    public void RecordBootApps(IEnumerable<string> apps) =>
        memory.RecordBootCluster(DateTime.UtcNow.ToString("yyyy-MM-dd"), apps);

    /// <summary>One offer per session: save a new routine if there isn't one, OR add a newly-habitual app to
    /// the existing one. Returns null when nothing's worth asking. Gated on proactive being on.</summary>
    public string? TryGetSuggestion(bool proactiveEnabled)
    {
        if (!proactiveEnabled || _suggestedThisSession) return null;

        var routine = memory.GetRoutine(RoutineName);

        // CASE A — no routine yet: offer to save the stable cluster (original behaviour).
        if (routine is null)
        {
            if (memory.GetDecision(DecisionKey) is { Status: "declined" } d
                && (DateTime.UtcNow - d.Ts).TotalDays < DeclineCooldownDays) return null;

            var cluster = ComputeStableCluster();
            if (cluster.Count < 2) return null;

            _suggestedThisSession = true;
            return $"You usually open {string.Join(", ", cluster)} after startup. " +
                   $"Want me to save that as a '{RoutineName}' routine you can run? (Yes saves it; no and I'll drop it.)";
        }

        // CASE B — routine exists: has it DRIFTED? Offer to ADD new habitual apps (never remove on my own).
        var additions = DriftAdditions(routine);
        if (additions.Count == 0) return null;

        var key = $"{DriftKeyPrefix}:{SetKey(additions)}";
        if (memory.GetDecision(key) is { Status: "declined" } dd
            && (DateTime.UtcNow - dd.Ts).TotalDays < DeclineCooldownDays) return null;

        _suggestedThisSession = true;
        _pendingDrift = additions;
        _pendingDriftKey = key;
        var these = additions.Count == 1 ? "it" : "them";
        return $"Lately you've also been opening {string.Join(", ", additions)} after startup — that's not in your " +
               $"'{RoutineName}' routine. Want me to add {these}? (Yes adds; no and I'll stop asking about {(additions.Count == 1 ? "it" : "those")}.)";
    }

    /// <summary>User said yes. Adds the pending drift apps to the existing routine, or (no routine) saves the cluster.</summary>
    public string Accept()
    {
        // Drift path: MERGE into the existing routine — never overwrite the friendly steps already there.
        if (_pendingDrift is { Count: > 0 } drift)
        {
            var steps = memory.GetRoutine(RoutineName)?.ToList() ?? [];
            var added = new List<string>();
            foreach (var app in drift)
            {
                var step = $"open {app}";
                if (!steps.Any(s => s.Equals(step, StringComparison.OrdinalIgnoreCase))) { steps.Add(step); added.Add(app); }
            }
            memory.SaveRoutine(RoutineName, steps);
            if (_pendingDriftKey is not null) memory.SetDecision(_pendingDriftKey, "accepted");
            _pendingDrift = null; _pendingDriftKey = null;
            return added.Count > 0
                ? $"Added {string.Join(", ", added)} to your '{RoutineName}' routine."
                : $"Those were already in your '{RoutineName}' routine.";
        }

        var cluster = ComputeStableCluster();
        if (cluster.Count == 0) return "There's no consistent startup cluster to save yet.";
        memory.SaveRoutine(RoutineName, cluster.Select(a => $"open {a}").ToList());
        memory.SetDecision(DecisionKey, "accepted");
        return $"Saved your '{RoutineName}' routine: {string.Join(", ", cluster)}. Say '{RoutineName}' to run it — " +
               "I'll never run it on my own.";
    }

    /// <summary>User said no — go quiet (for this specific drift set, or for the save offer) for the cooldown.</summary>
    public string Decline()
    {
        if (_pendingDriftKey is not null)
        {
            memory.SetDecision(_pendingDriftKey, "declined");
            _pendingDrift = null; _pendingDriftKey = null;
            return "Okay — I won't suggest adding those again for a while.";
        }
        memory.SetDecision(DecisionKey, "declined");
        return "Dropped — I won't bring up a startup routine again for a while.";
    }

    /// <summary>Stable apps (seen on MinDays+ days) the saved routine doesn't already cover and aren't noise.</summary>
    private List<string> DriftAdditions(IReadOnlyList<string> routineSteps) =>
        ComputeStableCluster()
            .Where(a => !IsNoise(a) && !RoutineCovers(routineSteps, a))
            .ToList();

    private static bool IsNoise(string app)
    {
        var a = app.ToLowerInvariant();
        return Noise.Any(a.Contains);
    }

    // Fuzzy "is this app already represented in the routine?" — conservative (a near-miss just means one
    // extra offer the user can decline, never a silent wrong edit).
    private static bool RoutineCovers(IReadOnlyList<string> steps, string app)
    {
        var a = app.Trim().ToLowerInvariant();
        if (a.Length < 3) return true;
        foreach (var s in steps)
        {
            var name = s.ToLowerInvariant().Trim();
            if (name.StartsWith("open ")) name = name[5..].Trim();
            if (name.Length == 0) continue;
            if (name.Contains(a) || a.Contains(name)) return true;
        }
        return false;
    }

    private static string SetKey(IEnumerable<string> apps) =>
        string.Join(",", apps.Select(a => a.ToLowerInvariant()).OrderBy(a => a));

    private List<string> ComputeStableCluster()
    {
        var clusters = memory.RecentBootClusters(LookbackDays);
        if (clusters.Count < MinDays) return [];

        var dayCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, apps) in clusters)
            foreach (var app in apps.Distinct(StringComparer.OrdinalIgnoreCase))
                dayCounts[app] = dayCounts.GetValueOrDefault(app) + 1;

        return dayCounts
            .Where(kv => kv.Value >= MinDays)
            .Select(kv => kv.Key)
            .OrderBy(a => a, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
