using Microsoft.Data.Sqlite;

namespace Aegis.Core.Diag;

/// <summary>Aggregated, read-only view of one day's telemetry.</summary>
public sealed record DiagSummary(
    int Turns, int Failures, int RouterHits, int BrainTurns, int Remote, int Desktop,
    double AvgTotalMs, double? AvgSttMs, double? AvgBrainMs, double? AvgTtsMs,
    int WakeFires, int WakeFalsePositives);

/// <summary>
/// TASK-T1: Marvin's own health log. Append-only SQLite (separate from memory.db so a
/// "clear memory" never erases health history). It TRACKS and REPORTS only — it never
/// changes behaviour, never infers preferences. A health monitor, not a self-editor.
/// </summary>
public sealed class DiagnosticsStore : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly DateTime _sessionStartUtc = DateTime.UtcNow;
    private readonly long _sessionRowId;

    public DiagnosticsStore(string? dbPath = null)
    {
        dbPath ??= Path.Combine(AegisPaths.DataDir, "diagnostics.db");
        _db = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        _db.Open();
        Exec("""
            CREATE TABLE IF NOT EXISTS turns(ts TEXT, source TEXT, routed INT, stt_ms INT, brain_ms INT, tts_ms INT, total_ms INT, ok INT);
            CREATE TABLE IF NOT EXISTS wake(ts TEXT, false_positive INT);
            CREATE TABLE IF NOT EXISTS sessions(ts TEXT, clean INT);
            CREATE TABLE IF NOT EXISTS screen_reads(ts TEXT);
            """);
        Exec("INSERT INTO sessions(ts, clean) VALUES($1, 0)", DateTime.UtcNow.ToString("o"));
        _sessionRowId = Convert.ToInt64(Scalar("SELECT last_insert_rowid()") ?? 0L);
    }

    public TimeSpan Uptime => DateTime.UtcNow - _sessionStartUtc;

    public void RecordTurn(string source, bool routed, long? sttMs, long? brainMs, long? ttsMs, long totalMs, bool ok) =>
        Exec("INSERT INTO turns(ts,source,routed,stt_ms,brain_ms,tts_ms,total_ms,ok) VALUES($1,$2,$3,$4,$5,$6,$7,$8)",
            DateTime.UtcNow.ToString("o"), source, routed ? 1 : 0,
            Box(sttMs), Box(brainMs), Box(ttsMs), totalMs, ok ? 1 : 0);

    public void RecordWake(bool falsePositive) =>
        Exec("INSERT INTO wake(ts, false_positive) VALUES($1, $2)", DateTime.UtcNow.ToString("o"), falsePositive ? 1 : 0);

    /// <summary>VIS1 cost guard: record a screen-read (each ships an image = ~10-50× a text turn).</summary>
    public void RecordScreenRead() =>
        Exec("INSERT INTO screen_reads(ts) VALUES($1)", DateTime.UtcNow.ToString("o"));

    /// <summary>How many screen-reads since local midnight (the daily cap is checked against this).</summary>
    public int ScreenReadsToday()
    {
        var since = DateTime.Now.Date.ToUniversalTime().ToString("o");
        return Convert.ToInt32(Scalar("SELECT COUNT(*) FROM screen_reads WHERE ts >= $1", since) ?? 0);
    }

    /// <summary>Mark this session as a clean shutdown (called on graceful dispose).</summary>
    public void MarkCleanExit() => Exec("UPDATE sessions SET clean = 1 WHERE rowid = $1", _sessionRowId);

    /// <summary>Prior sessions in the window that never marked a clean exit ⇒ crashes/kills.</summary>
    public int Crashes(int days)
    {
        var cutoff = DateTime.UtcNow.AddDays(-days).ToString("o");
        return Convert.ToInt32(Scalar(
            "SELECT COUNT(*) FROM sessions WHERE clean = 0 AND ts >= $1 AND rowid <> $2", cutoff, _sessionRowId) ?? 0);
    }

    public int Prune(int days)
    {
        var cutoff = DateTime.UtcNow.AddDays(-days).ToString("o");
        var n = 0;
        foreach (var t in new[] { "turns", "wake", "sessions", "screen_reads" })
            n += ExecCount($"DELETE FROM {t} WHERE ts < $1", cutoff);
        return n;
    }

    public DiagSummary Summarize(DateTime dayUtcStart)
    {
        var (lo, hi) = (dayUtcStart.ToString("o"), dayUtcStart.AddDays(1).ToString("o"));

        var rows = new List<(int routed, int? stt, int? brain, int? tts, int total, int ok, string source)>();
        using (var cmd = _db.CreateCommand())
        {
            cmd.CommandText = "SELECT routed, stt_ms, brain_ms, tts_ms, total_ms, ok, source FROM turns WHERE ts >= $1 AND ts < $2";
            cmd.Parameters.AddWithValue("$1", lo);
            cmd.Parameters.AddWithValue("$2", hi);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                rows.Add((r.GetInt32(0), Int(r, 1), Int(r, 2), Int(r, 3), r.GetInt32(4), r.GetInt32(5), r.GetString(6)));
        }

        double? Avg(IEnumerable<int?> xs) { var v = xs.Where(x => x is not null).Select(x => (double)x!).ToList(); return v.Count > 0 ? v.Average() : null; }

        var wakeFires = Convert.ToInt32(Scalar("SELECT COUNT(*) FROM wake WHERE ts >= $1 AND ts < $2", lo, hi) ?? 0);
        var wakeFp = Convert.ToInt32(Scalar("SELECT COUNT(*) FROM wake WHERE false_positive = 1 AND ts >= $1 AND ts < $2", lo, hi) ?? 0);

        return new DiagSummary(
            Turns: rows.Count,
            Failures: rows.Count(r => r.ok == 0),
            RouterHits: rows.Count(r => r.routed == 1),
            BrainTurns: rows.Count(r => r.routed == 0),
            Remote: rows.Count(r => r.source == "remote"),
            Desktop: rows.Count(r => r.source == "desktop"),
            AvgTotalMs: rows.Count > 0 ? rows.Average(r => r.total) : 0,
            AvgSttMs: Avg(rows.Select(r => r.stt)),
            AvgBrainMs: Avg(rows.Select(r => r.brain)),
            AvgTtsMs: Avg(rows.Select(r => r.tts)),
            WakeFires: wakeFires,
            WakeFalsePositives: wakeFp);
    }

    /// <summary>
    /// TASK-T1 proactive health: one-line warning if a metric degraded vs yesterday — or null.
    /// Conservative thresholds so it doesn't cry wolf; offer/inform only, never self-fixes.
    /// </summary>
    public string? HealthWarning()
    {
        var today = Summarize(DateTime.UtcNow.Date);
        var yesterday = Summarize(DateTime.UtcNow.Date.AddDays(-1));

        if (today.Turns >= 6 && today.Failures * 100.0 / today.Turns >= 30)
            return $"heads up — {today.Failures} of my last {today.Turns} commands failed today, higher than usual. Worth a look.";

        if (today.Turns >= 5 && yesterday.AvgTotalMs > 0 && today.AvgTotalMs >= 2 * yesterday.AvgTotalMs)
            return $"heads up — my responses are running about {today.AvgTotalMs / 1000:0.0}s today vs {yesterday.AvgTotalMs / 1000:0.0}s yesterday. Something's slower than normal.";

        if (today.WakeFires >= 8 && today.WakeFalsePositives * 100.0 / today.WakeFires >= 40)
            return $"heads up — my wake word has misfired {today.WakeFalsePositives} of {today.WakeFires} times today, more than usual.";

        return null;
    }

    // ---- sqlite helpers ----
    private static object Box(long? v) => v.HasValue ? v.Value : DBNull.Value;
    private static int? Int(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt32(i);

    private void Exec(string sql, params object[] args)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        for (var i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue($"${i + 1}", args[i]);
        cmd.ExecuteNonQuery();
    }

    private int ExecCount(string sql, params object[] args)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        for (var i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue($"${i + 1}", args[i]);
        return cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql, params object[] args)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        for (var i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue($"${i + 1}", args[i]);
        return cmd.ExecuteScalar();
    }

    public void Dispose() => _db.Dispose();
}
