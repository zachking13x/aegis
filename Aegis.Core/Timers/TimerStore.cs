using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Aegis.Core.Timers;

/// <summary>A countdown timer ("10-minute timer") or a clock alarm ("alarm for 3pm").</summary>
public sealed record CountdownTimer(long Id, string Label, DateTime DueUtc, string Kind);

/// <summary>
/// TASK-LIFE4: persistent timers + alarms (own SQLite db so "clear memory" never wipes a running timer,
/// and a quick app restart inside the window still fires it). Lock-guarded — the 1s polling service and
/// the set/cancel tools both touch it. Mirrors ReminderStore deliberately.
/// </summary>
public sealed class TimerStore : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly object _lock = new();

    public TimerStore(string? dbPath = null)
    {
        dbPath ??= Path.Combine(AegisPaths.DataDir, "timers.db");
        _db = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        _db.Open();
        Exec("CREATE TABLE IF NOT EXISTS timers(id INTEGER PRIMARY KEY AUTOINCREMENT, " +
             "label TEXT NOT NULL, due_utc TEXT NOT NULL, kind TEXT NOT NULL, fired INTEGER NOT NULL DEFAULT 0);");
    }

    /// <param name="kind">"timer" (countdown) or "alarm" (clock time).</param>
    public long Add(string label, DateTime dueUtc, string kind)
    {
        lock (_lock)
        {
            Exec("INSERT INTO timers(label, due_utc, kind, fired) VALUES($1, $2, $3, 0)",
                label, dueUtc.ToString("o"), kind);
            return Convert.ToInt64(Scalar("SELECT last_insert_rowid()") ?? 0L);
        }
    }

    /// <summary>Unfired timers whose time has arrived (does not mark them).</summary>
    public IReadOnlyList<CountdownTimer> Due(DateTime nowUtc) =>
        Query("SELECT id, label, due_utc, kind FROM timers WHERE fired = 0 AND due_utc <= $1 ORDER BY due_utc", nowUtc.ToString("o"));

    /// <summary>Active (unfired, still in the future) timers, soonest first.</summary>
    public IReadOnlyList<CountdownTimer> Active() =>
        Query("SELECT id, label, due_utc, kind FROM timers WHERE fired = 0 ORDER BY due_utc", null);

    public void MarkFired(long id) { lock (_lock) Exec("UPDATE timers SET fired = 1 WHERE id = $1", id); }

    /// <summary>Cancel active timers whose label matches (case-insensitive substring), or ALL if term is empty.
    /// Returns the labels cancelled.</summary>
    public IReadOnlyList<string> Cancel(string term)
    {
        lock (_lock)
        {
            var matches = term.Trim().Length == 0
                ? QueryRaw("SELECT id, label FROM timers WHERE fired = 0")
                : QueryRaw("SELECT id, label FROM timers WHERE fired = 0 AND label LIKE $1 COLLATE NOCASE", $"%{term.Trim()}%");
            foreach (var (id, _) in matches) Exec("UPDATE timers SET fired = 1 WHERE id = $1", id);
            return matches.Select(m => m.Item2).ToList();
        }
    }

    private IReadOnlyList<CountdownTimer> Query(string sql, string? arg)
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = sql;
            if (arg is not null) cmd.Parameters.AddWithValue("$1", arg);
            using var r = cmd.ExecuteReader();
            var list = new List<CountdownTimer>();
            while (r.Read())
                list.Add(new CountdownTimer(r.GetInt64(0), r.GetString(1),
                    DateTime.Parse(r.GetString(2), CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal),
                    r.GetString(3)));
            return list;
        }
    }

    private List<(long, string)> QueryRaw(string sql, string? arg = null)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        if (arg is not null) cmd.Parameters.AddWithValue("$1", arg);
        using var r = cmd.ExecuteReader();
        var list = new List<(long, string)>();
        while (r.Read()) list.Add((r.GetInt64(0), r.GetString(1)));
        return list;
    }

    private void Exec(string sql, params object[] args)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        for (var i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue($"${i + 1}", args[i]);
        cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    public void Dispose() => _db.Dispose();
}
