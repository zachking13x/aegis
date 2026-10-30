namespace Aegis.Core.Memory;

/// <summary>
/// CAPABILITY GAPS — every time Marvin has to answer "I can't do that" for lack of a tool/feature, it's logged here
/// instead of evaporating. The issue log catches turns that FAILED; this catches requests that were understood
/// fine but simply aren't built (the "auto-add holidays" case — a clean "no tool", which never looked like a
/// struggle). Repeat asks bump a counter so Zach sees what he keeps wanting. A gap can carry Marvin's drafted
/// fix plan; building it still goes through the gated edit/build/test tools — never self-applied.
/// </summary>
public sealed partial class MemoryStore
{
    public sealed record CapabilityGap(long Id, string Capability, string Request, int Asks, string Proposal, string Status, DateTime Updated);

    public static readonly string[] GapStatuses = ["open", "proposed", "built", "dismissed"];

    /// <summary>Log a gap; a still-open gap with the same capability (case-insensitive) is bumped instead of
    /// duplicated. Returns (id, isNew).</summary>
    public (long Id, bool IsNew) RecordGap(string capability, string request)
    {
        var cap = capability.Trim();
        var req = request.Trim();
        if (req.Length > 300) req = req[..300];
        var now = DateTime.UtcNow.ToString("o");

        var existing = Query("SELECT id FROM capability_gaps WHERE capability = $1 COLLATE NOCASE AND status IN ('open','proposed') LIMIT 1",
            r => r.GetInt64(0), cap);
        if (existing.Count > 0)
        {
            Execute("UPDATE capability_gaps SET asks = asks + 1, request = $2, updated = $3 WHERE id = $1", existing[0], req, now);
            return (existing[0], false);
        }
        Execute("INSERT INTO capability_gaps(capability, request, created, updated) VALUES($1, $2, $3, $3)", cap, req, now);
        return (Query("SELECT last_insert_rowid()", r => r.GetInt64(0))[0], true);
    }

    /// <summary>Gaps, most-asked + most-recent first. Built/dismissed ones only when <paramref name="includeClosed"/>.</summary>
    public IReadOnlyList<CapabilityGap> GetGaps(bool includeClosed = false, int limit = 20) =>
        Query("SELECT id, capability, request, asks, proposal, status, updated FROM capability_gaps " +
              (includeClosed ? "" : "WHERE status IN ('open','proposed') ") +
              $"ORDER BY asks DESC, updated DESC LIMIT {Math.Clamp(limit, 1, 100)}",
            r => new CapabilityGap(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetString(4), r.GetString(5),
                DateTime.Parse(r.GetString(6), null, System.Globalization.DateTimeStyles.RoundtripKind)));

    public CapabilityGap? GetGap(long id) => GetGaps(includeClosed: true, limit: 100).FirstOrDefault(g => g.Id == id);

    /// <summary>Attach Marvin's drafted fix plan (moves the gap to 'proposed'). False if the id doesn't exist.</summary>
    public bool ProposeGapFix(long id, string plan) =>
        ExecuteCount("UPDATE capability_gaps SET proposal = $2, status = 'proposed', updated = $3 WHERE id = $1",
            id, plan.Trim(), DateTime.UtcNow.ToString("o")) > 0;

    /// <summary>Close a gap as built or dismissed. False if the id or status is invalid.</summary>
    public bool SetGapStatus(long id, string status) =>
        GapStatuses.Contains(status) &&
        ExecuteCount("UPDATE capability_gaps SET status = $2, updated = $3 WHERE id = $1", id, status, DateTime.UtcNow.ToString("o")) > 0;
}
