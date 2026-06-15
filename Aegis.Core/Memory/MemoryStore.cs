using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Aegis.Core.Memory;

/// <summary>
/// TASK-17: SQLite-backed explicit memory. Design rule — it remembers when Zach SAYS
/// to remember. No automatic inference of preferences from conversation (V3, with
/// evidence). Version bumps on every write so the brain can cache-bust its memory
/// block only when memory actually changed.
/// </summary>
public sealed class MemoryStore : IDisposable
{
    private readonly SqliteConnection _db;
    public int Version { get; private set; }
    public event Action? Changed;

    public MemoryStore(string? dbPath = null)
    {
        dbPath ??= Path.Combine(AegisPaths.DataDir, "memory.db");
        // Pooling=False so Dispose actually releases the file handle (one long-lived
        // connection per store — pooling would keep the file locked after close).
        _db = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        _db.Open();
        Execute("""
            CREATE TABLE IF NOT EXISTS aliases(term TEXT PRIMARY KEY, meaning TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS preferences(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS routines(name TEXT PRIMARY KEY, steps_json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS action_log(ts TEXT NOT NULL, tool TEXT NOT NULL, input TEXT, ok INTEGER);
            CREATE TABLE IF NOT EXISTS boot_clusters(day TEXT PRIMARY KEY, apps TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS learned_decisions(key TEXT PRIMARY KEY, status TEXT NOT NULL, ts TEXT NOT NULL);
            """);
    }

    // ---- aliases ----

    public void SetAlias(string term, string meaning)
    {
        Execute("INSERT INTO aliases(term, meaning) VALUES($1, $2) ON CONFLICT(term) DO UPDATE SET meaning = $2",
            Normalize(term), meaning.Trim());
        Bump();
    }

    public string? ResolveAlias(string term)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT meaning FROM aliases WHERE term = $1";
        cmd.Parameters.AddWithValue("$1", Normalize(term));
        return cmd.ExecuteScalar() as string;
    }

    public IReadOnlyList<(string Term, string Meaning)> GetAliases() =>
        Query("SELECT term, meaning FROM aliases ORDER BY term",
            r => (r.GetString(0), r.GetString(1)));

    // ---- preferences ----

    public void SetPreference(string key, string value)
    {
        Execute("INSERT INTO preferences(key, value) VALUES($1, $2) ON CONFLICT(key) DO UPDATE SET value = $2",
            Normalize(key), value.Trim());
        Bump();
    }

    public IReadOnlyList<(string Key, string Value)> GetPreferences() =>
        Query("SELECT key, value FROM preferences ORDER BY key",
            r => (r.GetString(0), r.GetString(1)));

    // ---- routines (TASK-16) ----

    public void SaveRoutine(string name, IReadOnlyList<string> steps)
    {
        Execute("INSERT INTO routines(name, steps_json) VALUES($1, $2) ON CONFLICT(name) DO UPDATE SET steps_json = $2",
            Normalize(name), JsonSerializer.Serialize(steps));
        Bump();
    }

    public IReadOnlyList<string>? GetRoutine(string name)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT steps_json FROM routines WHERE name = $1";
        cmd.Parameters.AddWithValue("$1", Normalize(name));
        return cmd.ExecuteScalar() is string json
            ? JsonSerializer.Deserialize<List<string>>(json)
            : null;
    }

    public IReadOnlyList<string> ListRoutines() =>
        Query("SELECT name FROM routines ORDER BY name", r => r.GetString(0));

    // ---- action log (written automatically by the tool executor) ----

    public void LogAction(string tool, string input, bool ok)
    {
        Execute("INSERT INTO action_log(ts, tool, input, ok) VALUES($1, $2, $3, $4)",
            DateTime.UtcNow.ToString("o"), tool,
            input.Length > 300 ? input[..300] : input, ok ? 1 : 0);
        // no Bump — the log isn't injected into the prompt; recall reads it on demand
    }

    public IReadOnlyList<(string Ts, string Tool, string Input, bool Ok)> RecentActions(int count = 20) =>
        Query($"SELECT ts, tool, input, ok FROM action_log ORDER BY ts DESC LIMIT {count}",
            r => (r.GetString(0), r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2), r.GetInt32(3) == 1));

    /// <summary>TASK-T1 diagnostics: which tools failed over the window, most-failing first.</summary>
    public IReadOnlyList<(string Tool, int Count)> ToolFailures(int days)
    {
        var cutoff = DateTime.UtcNow.AddDays(-days).ToString("o");
        using var cmd = _db.CreateCommand();
        cmd.CommandText =
            "SELECT tool, COUNT(*) c FROM action_log WHERE ok = 0 AND ts >= $1 GROUP BY tool ORDER BY c DESC";
        cmd.Parameters.AddWithValue("$1", cutoff);
        using var reader = cmd.ExecuteReader();
        var results = new List<(string, int)>();
        while (reader.Read()) results.Add((reader.GetString(0), reader.GetInt32(1)));
        return results;
    }

    /// <summary>TASK-17b proactive input: launch frequency over the window — facts, not inference.</summary>
    public IReadOnlyList<(string App, int Count)> LaunchCounts(int days)
    {
        var cutoff = DateTime.UtcNow.AddDays(-days).ToString("o");
        using var cmd = _db.CreateCommand();
        cmd.CommandText =
            "SELECT input, COUNT(*) c FROM action_log WHERE tool = 'launch_app' AND ok = 1 AND ts >= $1 " +
            "GROUP BY input ORDER BY c DESC";
        cmd.Parameters.AddWithValue("$1", cutoff);
        using var reader = cmd.ExecuteReader();
        var results = new List<(string, int)>();
        while (reader.Read()) results.Add((reader.GetString(0), reader.GetInt32(1)));
        return results;
    }

    // ---- boot clusters + consented decisions (TASK-38) ----

    public void RecordBootCluster(string day, IEnumerable<string> apps)
    {
        var joined = string.Join(',', apps
            .Select(a => a.Trim())
            .Where(a => a.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(a => a, StringComparer.OrdinalIgnoreCase));
        if (joined.Length == 0) return;
        Execute("INSERT INTO boot_clusters(day, apps) VALUES($1, $2) ON CONFLICT(day) DO UPDATE SET apps = $2",
            day, joined);
    }

    public IReadOnlyList<(string Day, string[] Apps)> RecentBootClusters(int days)
    {
        var cutoff = DateTime.UtcNow.AddDays(-days).ToString("yyyy-MM-dd");
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT day, apps FROM boot_clusters WHERE day >= $1 ORDER BY day DESC";
        cmd.Parameters.AddWithValue("$1", cutoff);
        using var reader = cmd.ExecuteReader();
        var results = new List<(string, string[])>();
        while (reader.Read())
            results.Add((reader.GetString(0), reader.GetString(1).Split(',', StringSplitOptions.RemoveEmptyEntries)));
        return results;
    }

    public void SetDecision(string key, string status) =>
        Execute("INSERT INTO learned_decisions(key, status, ts) VALUES($1, $2, $3) " +
                "ON CONFLICT(key) DO UPDATE SET status = $2, ts = $3",
            Normalize(key), status, DateTime.UtcNow.ToString("o"));

    public (string Status, DateTime Ts)? GetDecision(string key)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT status, ts FROM learned_decisions WHERE key = $1";
        cmd.Parameters.AddWithValue("$1", Normalize(key));
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return (reader.GetString(0),
            DateTime.Parse(reader.GetString(1), null, System.Globalization.DateTimeStyles.AdjustToUniversal));
    }

    // ---- forgetting (TASK-17b): inspectable + deletable memory ----

    /// <summary>Remove a term from aliases/preferences/routines. Returns what was removed.</summary>
    public IReadOnlyList<string> Forget(string term)
    {
        var key = Normalize(term);
        var removed = new List<string>();
        if (ExecuteCount("DELETE FROM aliases WHERE term = $1", key) > 0) removed.Add($"alias '{term}'");
        if (ExecuteCount("DELETE FROM preferences WHERE key = $1", key) > 0) removed.Add($"preference '{term}'");
        if (ExecuteCount("DELETE FROM routines WHERE name = $1", key) > 0) removed.Add($"routine '{term}'");
        if (removed.Count > 0) Bump();
        return removed;
    }

    /// <summary>Tray "clear memory" — wipes everything, including the action log.</summary>
    public void ClearAll()
    {
        Execute("DELETE FROM aliases; DELETE FROM preferences; DELETE FROM routines; " +
                "DELETE FROM action_log; DELETE FROM boot_clusters; DELETE FROM learned_decisions;");
        Bump();
    }

    /// <summary>TASK-17b: action_log auto-prunes past N days so it can't grow unbounded.</summary>
    public int PruneActionLog(int retentionDays)
    {
        var cutoff = DateTime.UtcNow.AddDays(-retentionDays).ToString("o");
        return ExecuteCount("DELETE FROM action_log WHERE ts < $1", cutoff);
    }

    // ---- recall: the overflow path when memory outgrows the prompt block ----

    public string Recall(string query)
    {
        var like = $"%{query.Trim()}%";
        var results = new List<string>();
        results.AddRange(QueryLike("SELECT term, meaning FROM aliases WHERE term LIKE $1 OR meaning LIKE $1",
            like, r => $"alias: {r.GetString(0)} = {r.GetString(1)}"));
        results.AddRange(QueryLike("SELECT key, value FROM preferences WHERE key LIKE $1 OR value LIKE $1",
            like, r => $"preference: {r.GetString(0)} = {r.GetString(1)}"));
        results.AddRange(QueryLike("SELECT name, steps_json FROM routines WHERE name LIKE $1 OR steps_json LIKE $1",
            like, r => $"routine: {r.GetString(0)} -> {r.GetString(1)}"));
        results.AddRange(QueryLike(
            "SELECT ts, tool, input, ok FROM action_log WHERE tool LIKE $1 OR input LIKE $1 ORDER BY ts DESC LIMIT 15",
            like, r => $"action: {r.GetString(0)} {r.GetString(1)}({(r.IsDBNull(2) ? "" : r.GetString(2))}) {(r.GetInt32(3) == 1 ? "ok" : "FAILED")}"));
        return results.Count > 0 ? string.Join("\n", results.Take(30)) : "Nothing in memory matches that.";
    }

    private void Bump()
    {
        Version++;
        Changed?.Invoke();
    }

    private static string Normalize(string s) => s.Trim().ToLowerInvariant();

    private void Execute(string sql, params object[] args)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        for (var i = 0; i < args.Length; i++)
            cmd.Parameters.AddWithValue($"${i + 1}", args[i]);
        cmd.ExecuteNonQuery();
    }

    private int ExecuteCount(string sql, params object[] args)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        for (var i = 0; i < args.Length; i++)
            cmd.Parameters.AddWithValue($"${i + 1}", args[i]);
        return cmd.ExecuteNonQuery();
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> map)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        var results = new List<T>();
        while (reader.Read()) results.Add(map(reader));
        return results;
    }

    private List<T> QueryLike<T>(string sql, string like, Func<SqliteDataReader, T> map)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$1", like);
        using var reader = cmd.ExecuteReader();
        var results = new List<T>();
        while (reader.Read()) results.Add(map(reader));
        return results;
    }

    public void Dispose() => _db.Dispose();
}
