namespace Aegis.Core.Memory;

/// <summary>
/// TASK-38: observe-and-confirm startup learning. It records which apps appear in the
/// boot window (observed ACTIONS, not inferred preference), and after the same cluster
/// shows on ~3 separate days it raises ONE question. It stores nothing until the user
/// says yes — then it writes a normal, editable named routine. That consent step is
/// the whole difference between helpful and creepy (the TASK-17b line).
/// </summary>
public sealed class StartupLearner(MemoryStore memory)
{
    public const int MinDays = 3;
    public const int LookbackDays = 14;
    public const int DeclineCooldownDays = 30;
    public const string RoutineName = "startup";
    private const string DecisionKey = "startup-cluster";

    private bool _suggestedThisSession;

    /// <summary>Record the apps observed in this boot's window (one row per day).</summary>
    public void RecordBootApps(IEnumerable<string> apps) =>
        memory.RecordBootCluster(DateTime.UtcNow.ToString("yyyy-MM-dd"), apps);

    /// <summary>One-time suggestion when a stable cluster is ready, proactive is on,
    /// there's no 'startup' routine yet, and it wasn't recently declined.</summary>
    public string? TryGetSuggestion(bool proactiveEnabled)
    {
        if (!proactiveEnabled || _suggestedThisSession) return null;
        if (memory.GetRoutine(RoutineName) is not null) return null;
        if (memory.GetDecision(DecisionKey) is { Status: "declined" } d
            && (DateTime.UtcNow - d.Ts).TotalDays < DeclineCooldownDays) return null;

        var cluster = ComputeStableCluster();
        if (cluster.Count < 2) return null;

        _suggestedThisSession = true;
        return $"You usually open {string.Join(", ", cluster)} after startup. " +
               $"Want me to save that as a '{RoutineName}' routine you can run? (Yes saves it; no and I'll drop it.)";
    }

    /// <summary>User said yes — write the consented routine.</summary>
    public string Accept()
    {
        var cluster = ComputeStableCluster();
        if (cluster.Count == 0) return "There's no consistent startup cluster to save yet.";
        memory.SaveRoutine(RoutineName, cluster.Select(a => $"open {a}").ToList());
        memory.SetDecision(DecisionKey, "accepted");
        return $"Saved your '{RoutineName}' routine: {string.Join(", ", cluster)}. Say '{RoutineName}' to run it — " +
               "I'll never run it on my own.";
    }

    /// <summary>User said no — go quiet for the cooldown.</summary>
    public string Decline()
    {
        memory.SetDecision(DecisionKey, "declined");
        return "Dropped — I won't bring up a startup routine again for a while.";
    }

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
