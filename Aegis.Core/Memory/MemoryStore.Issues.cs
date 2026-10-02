namespace Aegis.Core.Memory;

/// <summary>
/// The self-fixing loop's ISSUE LOG — a record of turns where Marvin struggled (the local model spiralled, or
/// its tool calls all failed), plus whether the turn was ultimately resolved (e.g. a last-resort Claude retry
/// pulled it off). Unlike <see cref="Correction"/>s, issues are NOT injected into the prompt — they're
/// telemetry for Zach (the KNOWS tab) and the raw material the rescue path learns lessons from. Newest first,
/// bounded, and deliberately NOT undoable (auto-logged, not a user save).
/// </summary>
public sealed partial class MemoryStore
{
    public sealed record Issue(long Id, string Request, string Failure, string Backend, bool Resolved, DateTime Created);

    private const int MaxIssues = 80;

    /// <summary>Log a struggled turn. <paramref name="backend"/> notes which brain(s) were involved
    /// ("ollama", "ollama→claude"). Returns the new row id. Bounded; does not bump the prompt cache.</summary>
    public long RecordIssue(string request, string failure, string backend, bool resolved)
    {
        var req = request.Trim();
        var fail = failure.Trim();
        if (req.Length == 0 && fail.Length == 0) return 0;
        if (req.Length > 300) req = req[..300];

        Execute("INSERT INTO issues(request, failure, backend, resolved, created) VALUES($1, $2, $3, $4, $5)",
            req, fail, backend, resolved ? 1 : 0, DateTime.UtcNow.ToString("o"));
        var id = Query("SELECT last_insert_rowid()", r => r.GetInt64(0))[0];

        // Keep the log bounded so it never grows without limit.
        ExecuteCount("DELETE FROM issues WHERE id NOT IN (SELECT id FROM issues ORDER BY created DESC LIMIT $1)", MaxIssues);
        return id;
    }

    /// <summary>Recent issues, newest first.</summary>
    public IReadOnlyList<Issue> GetIssues(int limit = 20) =>
        Query($"SELECT id, request, failure, backend, resolved, created FROM issues ORDER BY created DESC LIMIT {Math.Clamp(limit, 1, MaxIssues)}",
            r => new Issue(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4) == 1,
                DateTime.Parse(r.GetString(5), null, System.Globalization.DateTimeStyles.RoundtripKind)));

    /// <summary>Mark a logged issue as resolved (e.g. a later success on the same request).</summary>
    public void MarkIssueResolved(long id) => ExecuteCount("UPDATE issues SET resolved = 1 WHERE id = $1", id);

    /// <summary>How many issues are logged; pass true for only the still-unresolved ones.</summary>
    public int IssueCount(bool unresolvedOnly = false) =>
        Query(unresolvedOnly ? "SELECT COUNT(*) FROM issues WHERE resolved = 0" : "SELECT COUNT(*) FROM issues",
            r => r.GetInt32(0))[0];
}
