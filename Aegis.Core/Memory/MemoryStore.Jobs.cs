namespace Aegis.Core.Memory;

/// <summary>
/// Background jobs Marvin is working on for Zach ("keep working and ping me when it's done"). Each row is a
/// goal + its status (running / done / failed / interrupted) + the final result, so a job survives across
/// conversation turns, its status is queryable ("what are you working on?"), and its result is readable later
/// (KNOWS tab). Newest first, bounded. Execution is in-process — if the app restarts mid-run the job can't
/// resume, so leftover 'running' rows are marked 'interrupted' on the next start.
/// </summary>
public sealed partial class MemoryStore
{
    public sealed record BackgroundJob(long Id, string Goal, string Status, string Result, DateTime Created, DateTime? Finished);

    private const int MaxJobs = 60;

    /// <summary>Record a newly-started job (status 'running'). Returns the new row id. Bounded.</summary>
    public long RecordJob(string goal)
    {
        var g = goal.Trim();
        if (g.Length == 0) return 0;
        if (g.Length > 400) g = g[..400];

        Execute("INSERT INTO jobs(goal, status, result, created) VALUES($1, 'running', '', $2)", g, DateTime.UtcNow.ToString("o"));
        var id = Query("SELECT last_insert_rowid()", r => r.GetInt64(0))[0];
        ExecuteCount("DELETE FROM jobs WHERE id NOT IN (SELECT id FROM jobs ORDER BY created DESC LIMIT $1)", MaxJobs);
        Bump();
        return id;
    }

    /// <summary>Finish a job: status 'done' / 'failed' / 'interrupted' plus its result text.</summary>
    public void CompleteJob(long id, string status, string result)
    {
        var r = result.Length > 4000 ? result[..4000] : result;
        Execute("UPDATE jobs SET status = $2, result = $3, finished = $4 WHERE id = $1",
            id, status, r, DateTime.UtcNow.ToString("o"));
        Bump();
    }

    /// <summary>On startup: any job still marked 'running' from a previous session was cut off by a restart.</summary>
    public void MarkRunningJobsInterrupted() =>
        ExecuteCount("UPDATE jobs SET status = 'interrupted', finished = $1 WHERE status = 'running'", DateTime.UtcNow.ToString("o"));

    public IReadOnlyList<BackgroundJob> RecentJobs(int limit = 10) =>
        Query($"SELECT id, goal, status, result, created, finished FROM jobs ORDER BY created DESC LIMIT {Math.Clamp(limit, 1, MaxJobs)}", ReadJob);

    public IReadOnlyList<BackgroundJob> RunningJobs() =>
        Query("SELECT id, goal, status, result, created, finished FROM jobs WHERE status = 'running' ORDER BY created DESC", ReadJob);

    public int JobCount() => Query("SELECT COUNT(*) FROM jobs", r => r.GetInt32(0))[0];

    private static BackgroundJob ReadJob(Microsoft.Data.Sqlite.SqliteDataReader r) =>
        new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3),
            DateTime.Parse(r.GetString(4), null, System.Globalization.DateTimeStyles.RoundtripKind),
            r.IsDBNull(5) ? null : DateTime.Parse(r.GetString(5), null, System.Globalization.DateTimeStyles.RoundtripKind));
}
