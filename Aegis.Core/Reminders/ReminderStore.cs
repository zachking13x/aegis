using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Aegis.Core.Reminders;

public sealed record Reminder(long Id, string Text, DateTime DueUtc);

/// <summary>
/// Persistent reminders (own SQLite db, so "clear memory" never wipes pending reminders).
/// Lock-guarded — the polling service (UI thread) and set_reminder (turn thread) both touch it.
/// </summary>
public sealed class ReminderStore : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly object _lock = new();

    public ReminderStore(string? dbPath = null)
    {
        dbPath ??= Path.Combine(AegisPaths.DataDir, "reminders.db");
        _db = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        _db.Open();
        Exec("CREATE TABLE IF NOT EXISTS reminders(id INTEGER PRIMARY KEY AUTOINCREMENT, " +
             "text TEXT NOT NULL, due_utc TEXT NOT NULL, fired INTEGER NOT NULL DEFAULT 0);");
    }

    public long Add(string text, DateTime dueUtc)
    {
        lock (_lock)
        {
            Exec("INSERT INTO reminders(text, due_utc, fired) VALUES($1, $2, 0)", text, dueUtc.ToString("o"));
            return Convert.ToInt64(Scalar("SELECT last_insert_rowid()") ?? 0L);
        }
    }

    /// <summary>Unfired reminders whose time has arrived (does not mark them).</summary>
    public IReadOnlyList<Reminder> Due(DateTime nowUtc) =>
        Query("SELECT id, text, due_utc FROM reminders WHERE fired = 0 AND due_utc <= $1 ORDER BY due_utc", nowUtc.ToString("o"));

    public IReadOnlyList<Reminder> Pending() =>
        Query("SELECT id, text, due_utc FROM reminders WHERE fired = 0 ORDER BY due_utc", null);

    /// <summary>Reminders that already fired (or were cleared) whose time is recent — so Marvin can answer
    /// "what were you supposed to remind me about?" even after it fired, instead of forgetting.</summary>
    public IReadOnlyList<Reminder> RecentlyDue(DateTime sinceUtc) =>
        Query("SELECT id, text, due_utc FROM reminders WHERE fired = 1 AND due_utc >= $1 ORDER BY due_utc DESC", sinceUtc.ToString("o"));

    public void MarkFired(long id) { lock (_lock) Exec("UPDATE reminders SET fired = 1 WHERE id = $1", id); }

    public bool Cancel(long id) { lock (_lock) return ExecCount("UPDATE reminders SET fired = 1 WHERE id = $1 AND fired = 0", id) > 0; }

    /// <summary>Cancel pending reminders whose text matches (case-insensitive substring), or ALL if term is
    /// empty. Returns the texts cancelled.</summary>
    public IReadOnlyList<string> CancelMatching(string term)
    {
        lock (_lock)
        {
            using var sel = _db.CreateCommand();
            sel.CommandText = term.Trim().Length == 0
                ? "SELECT id, text FROM reminders WHERE fired = 0"
                : "SELECT id, text FROM reminders WHERE fired = 0 AND text LIKE $1 COLLATE NOCASE";
            if (term.Trim().Length > 0) sel.Parameters.AddWithValue("$1", $"%{term.Trim()}%");
            var hits = new List<(long Id, string Text)>();
            using (var r = sel.ExecuteReader()) while (r.Read()) hits.Add((r.GetInt64(0), r.GetString(1)));
            foreach (var (id, _) in hits) Exec("UPDATE reminders SET fired = 1 WHERE id = $1", id);
            return hits.Select(h => h.Text).ToList();
        }
    }

    private IReadOnlyList<Reminder> Query(string sql, string? arg)
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = sql;
            if (arg is not null) cmd.Parameters.AddWithValue("$1", arg);
            using var r = cmd.ExecuteReader();
            var list = new List<Reminder>();
            while (r.Read())
                list.Add(new Reminder(r.GetInt64(0), r.GetString(1),
                    DateTime.Parse(r.GetString(2), CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal)));
            return list;
        }
    }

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

    private object? Scalar(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    public void Dispose() => _db.Dispose();
}
