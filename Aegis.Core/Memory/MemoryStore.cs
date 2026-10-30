using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Aegis.Core.Memory;

/// <summary>
/// TASK-17: SQLite-backed explicit memory. Design rule — it remembers when Zach SAYS
/// to remember. No automatic inference of preferences from conversation (V3, with
/// evidence). Version bumps on every write so the brain can cache-bust its memory
/// block only when memory actually changed.
/// </summary>
public sealed partial class MemoryStore : IDisposable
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
            CREATE TABLE IF NOT EXISTS captures(ts TEXT NOT NULL, content TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS lists(list TEXT NOT NULL, item TEXT NOT NULL, ts TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS anna(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS anna_messages(id INTEGER PRIMARY KEY AUTOINCREMENT, ts TEXT NOT NULL, text TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS schedule(date TEXT NOT NULL, minutes INTEGER NOT NULL, time_display TEXT NOT NULL, description TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS undo_log(id INTEGER PRIMARY KEY AUTOINCREMENT, ts TEXT NOT NULL, label TEXT NOT NULL, inverse TEXT NOT NULL);

            -- Life-assistant suite (all local). Notes/decisions/ideas = typed, searchable memory.
            CREATE TABLE IF NOT EXISTS records(id INTEGER PRIMARY KEY AUTOINCREMENT, kind TEXT NOT NULL, title TEXT NOT NULL, body TEXT NOT NULL, tags TEXT NOT NULL, ts TEXT NOT NULL, updated TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS contacts(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, role TEXT NOT NULL, contact TEXT NOT NULL, dates TEXT NOT NULL, notes TEXT NOT NULL, ts TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS habit_logs(id INTEGER PRIMARY KEY AUTOINCREMENT, habit TEXT NOT NULL, amount REAL NOT NULL, unit TEXT NOT NULL, ts TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS bills(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, amount REAL NOT NULL, due_day INTEGER NOT NULL, cadence TEXT NOT NULL, ts TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS expenses(id INTEGER PRIMARY KEY AUTOINCREMENT, ts TEXT NOT NULL, amount REAL NOT NULL, category TEXT NOT NULL, note TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS trips(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, destination TEXT NOT NULL, start TEXT NOT NULL, end TEXT NOT NULL, notes TEXT NOT NULL, ts TEXT NOT NULL);
            -- learning: procedural skills Marvin records + reuses (how it solved/did something, adaptable)
            CREATE TABLE IF NOT EXISTS skills(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, keywords TEXT NOT NULL, steps TEXT NOT NULL, tags TEXT NOT NULL, uses INTEGER NOT NULL DEFAULT 0, created TEXT NOT NULL, last_used TEXT NOT NULL);
            -- correction loop: lessons from Zach's corrections, injected into every turn so a mistake isn't repeated
            CREATE TABLE IF NOT EXISTS corrections(id INTEGER PRIMARY KEY AUTOINCREMENT, lesson TEXT NOT NULL, created TEXT NOT NULL);
            -- self-fixing loop: log of turns Marvin struggled on (telemetry + raw material for lessons), NOT injected
            CREATE TABLE IF NOT EXISTS issues(id INTEGER PRIMARY KEY AUTOINCREMENT, request TEXT NOT NULL, failure TEXT NOT NULL, backend TEXT NOT NULL, resolved INTEGER NOT NULL DEFAULT 0, created TEXT NOT NULL);
            -- capability gaps: things Marvin had to say "I can't do that" to, + its drafted fix plan (open/proposed/built/dismissed)
            CREATE TABLE IF NOT EXISTS capability_gaps(id INTEGER PRIMARY KEY AUTOINCREMENT, capability TEXT NOT NULL, request TEXT NOT NULL, asks INTEGER NOT NULL DEFAULT 1, proposal TEXT NOT NULL DEFAULT '', status TEXT NOT NULL DEFAULT 'open', created TEXT NOT NULL, updated TEXT NOT NULL);
            -- the wall's task board (kanban): todo / doing / done, voice-driven
            CREATE TABLE IF NOT EXISTS board(id INTEGER PRIMARY KEY AUTOINCREMENT, text TEXT NOT NULL, col TEXT NOT NULL, updated TEXT NOT NULL);
            -- the wall's taste: liked/disliked scenery videos and ambient styles (+1 / -1)
            CREATE TABLE IF NOT EXISTS wall_taste(kind TEXT NOT NULL, id TEXT NOT NULL, verdict INTEGER NOT NULL, label TEXT, updated TEXT NOT NULL, PRIMARY KEY(kind, id));
            -- documents Marvin created for Zach (write_document), so he can pull them up + reopen later
            CREATE TABLE IF NOT EXISTS documents(id INTEGER PRIMARY KEY AUTOINCREMENT, path TEXT NOT NULL, title TEXT NOT NULL, kind TEXT NOT NULL, created TEXT NOT NULL);
            -- background jobs Marvin is working on ("keep working, ping me when done") — goal, status, result
            CREATE TABLE IF NOT EXISTS jobs(id INTEGER PRIMARY KEY AUTOINCREMENT, goal TEXT NOT NULL, status TEXT NOT NULL, result TEXT NOT NULL DEFAULT '', created TEXT NOT NULL, finished TEXT);
            """);

        // Migration: give schedule events an optional END time (start already lives in `minutes`). The
        // event's own identity is its stable SQLite rowid — used for exact edit/delete. Non-destructive:
        // ADD COLUMN leaves existing rows with NULL end.
        EnsureColumn("schedule", "end_minutes", "INTEGER");
    }

    private void EnsureColumn(string table, string column, string type)
    {
        var cols = Query($"PRAGMA table_info({table})", r => r.GetString(1)); // col 1 = name
        if (!cols.Any(c => string.Equals(c, column, StringComparison.OrdinalIgnoreCase)))
            Execute($"ALTER TABLE {table} ADD COLUMN {column} {type}");
    }

    // ---- undo journal ----------------------------------------------------------------------------------
    // Every reversible save (a preference, alias, routine, schedule event, or list item) records a
    // before-image + the inverse operation here, so "undo that" restores the EXACT prior state — including
    // the old value when a save overwrote one, not just a blanket delete. Bounded to the last few dozen.
    // Applying an undo is itself suppressed from the journal so it never becomes undoable-in-a-loop.

    private bool _suppressUndo;
    private const int UndoKeep = 40;

    private void PushUndo(string label, object inverse)
    {
        if (_suppressUndo) return;
        Execute("INSERT INTO undo_log(ts, label, inverse) VALUES($1, $2, $3)",
            DateTime.UtcNow.ToString("o"), label, JsonSerializer.Serialize(inverse));
        // keep the journal bounded
        Execute("DELETE FROM undo_log WHERE id NOT IN (SELECT id FROM undo_log ORDER BY id DESC LIMIT $1)", UndoKeep);
    }

    /// <summary>The most recent undoable change, or null if there's nothing to undo.</summary>
    public (string Label, DateTime Ts)? PeekUndo()
    {
        var rows = Query("SELECT label, ts FROM undo_log ORDER BY id DESC LIMIT 1",
            r => (r.GetString(0), DateTime.Parse(r.GetString(1), null, System.Globalization.DateTimeStyles.RoundtripKind)));
        return rows.Count == 0 ? null : rows[0];
    }

    /// <summary>Reverse the most recent reversible change and return a description of what was undone
    /// (null if there was nothing). Restores the prior value where a save had overwritten one.</summary>
    public string? UndoLast()
    {
        var rows = Query("SELECT id, label, inverse FROM undo_log ORDER BY id DESC LIMIT 1",
            r => (r.GetInt64(0), r.GetString(1), r.GetString(2)));
        if (rows.Count == 0) return null;
        var (id, label, inverseJson) = rows[0];

        _suppressUndo = true;
        try { ApplyInverse(inverseJson); }
        finally { _suppressUndo = false; }

        ExecuteCount("DELETE FROM undo_log WHERE id = $1", id);
        Bump(); // memory (preferences/aliases/routines) may have changed → let the brain re-read
        return label;
    }

    private void ApplyInverse(string inverseJson)
    {
        using var doc = JsonDocument.Parse(inverseJson);
        var root = doc.RootElement;
        var op = root.GetProperty("op").GetString();
        string S(string p) => root.TryGetProperty(p, out var v) ? v.GetString() ?? "" : "";
        bool Had() => root.TryGetProperty("had", out var v) && v.GetBoolean();

        switch (op)
        {
            case "pref":
                if (Had()) SetPreference(S("key"), S("old")); else DeletePreference(S("key"));
                break;
            case "alias":
                if (Had()) SetAlias(S("term"), S("old")); else DeleteAlias(S("term"));
                break;
            case "routine":
                if (Had()) Execute("INSERT INTO routines(name, steps_json) VALUES($1, $2) ON CONFLICT(name) DO UPDATE SET steps_json = $2", S("name"), S("old"));
                else Execute("DELETE FROM routines WHERE name = $1", S("name"));
                break;
            case "schedule.add":
                // delete the exact row that was inserted, by its id
                ExecuteCount("DELETE FROM schedule WHERE rowid = $1", root.GetProperty("id").GetInt64());
                break;
            case "schedule.update":
                // restore the row's prior fields by id ("" end means it had no end time)
                var endRaw = root.TryGetProperty("end", out var ev) ? ev.GetString() ?? "" : "";
                ExecuteCount("UPDATE schedule SET minutes = $2, end_minutes = $3, time_display = $4, description = $5 WHERE rowid = $1",
                    root.GetProperty("id").GetInt64(),
                    root.GetProperty("minutes").GetInt32(),
                    endRaw.Length == 0 ? DBNull.Value : int.Parse(endRaw),
                    S("time"), S("description"));
                break;
            case "list.add":
                RemoveExactListItem(S("list"), S("item"));
                break;

            // Generic reversals used by the life-assistant subsystems (records/contacts/habits/bills/
            // expenses/trips). row.delete undoes an insert; row.restore puts a row's prior fields back.
            case "row.delete":
                ExecuteCount($"DELETE FROM {SafeTable(S("table"))} WHERE rowid = $1", root.GetProperty("id").GetInt64());
                break;
            case "row.restore":
            {
                var table = SafeTable(S("table"));
                var cols = root.GetProperty("cols");
                var names = new List<string>();
                var vals = new List<object> { root.GetProperty("id").GetInt64() };
                foreach (var c in cols.EnumerateObject())
                {
                    names.Add($"{SafeCol(c.Name)} = ${vals.Count + 1}");
                    vals.Add(JsonValue(c.Value));
                }
                if (names.Count > 0)
                    ExecuteCount($"UPDATE {table} SET {string.Join(", ", names)} WHERE rowid = $1", vals.ToArray());
                break;
            }
        }
    }

    // Undo table/column names come only from Marvin's own PushUndo calls, never user input — but validate
    // anyway (allowlist tables; identifier-only columns) so a corrupted journal row can't inject SQL.
    private static readonly HashSet<string> UndoTables = new(StringComparer.Ordinal)
        { "records", "contacts", "habit_logs", "bills", "expenses", "trips", "skills", "corrections" };
    private static string SafeTable(string t) =>
        UndoTables.Contains(t) ? t : throw new InvalidOperationException($"undo: unknown table '{t}'");
    private static string SafeCol(string c) =>
        System.Text.RegularExpressions.Regex.IsMatch(c, "^[a-z_]+$") ? c : throw new InvalidOperationException($"undo: bad column '{c}'");
    private static object JsonValue(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null => DBNull.Value,
        JsonValueKind.Number => e.TryGetInt64(out var l) ? l : e.GetDouble(),
        JsonValueKind.True => 1L,
        JsonValueKind.False => 0L,
        _ => e.GetString() ?? "",
    };

    private void DeletePreference(string key) => Execute("DELETE FROM preferences WHERE key = $1", Normalize(key));
    private void DeleteAlias(string term) => Execute("DELETE FROM aliases WHERE term = $1", Normalize(term));
    private void RemoveExactListItem(string list, string item)
    {
        var id = Query("SELECT rowid FROM lists WHERE list = $1 AND item = $2 COLLATE NOCASE LIMIT 1",
            r => r.GetInt64(0), Normalize(list), item);
        if (id.Count > 0) ExecuteCount("DELETE FROM lists WHERE rowid = $1", id[0]);
    }

    // ---- weekly schedule (give Marvin the week ahead; the morning brief reads today's). Events are DATED
    // (yyyy-MM-dd) with a sortable minutes-since-midnight + a friendly time string. ----

    /// <summary>Add a dated event. Optional <paramref name="endMinutes"/> records a range for overlap
    /// checks and "end at X" edits (the friendly range string lives in <paramref name="timeDisplay"/>).
    /// Returns the event's stable id (its rowid), used for exact edit/delete later.</summary>
    public long AddScheduleEvent(string date, int minutes, string timeDisplay, string description, int? endMinutes = null)
    {
        var desc = description.Trim();
        Execute("INSERT INTO schedule(date, minutes, time_display, description, end_minutes) VALUES($1, $2, $3, $4, $5)",
            date, minutes, timeDisplay, desc, (object?)endMinutes ?? DBNull.Value);
        var id = Query("SELECT last_insert_rowid()", r => r.GetInt64(0))[0];
        var when = timeDisplay.Length > 0 ? $"{desc} at {timeDisplay}" : desc;
        PushUndo($"added \"{when}\" to {date}'s schedule", new { op = "schedule.add", id });
        return id;
    }

    /// <summary>One day's events, earliest first — holidays (computed, all-day) lead the day.</summary>
    public IReadOnlyList<(string Time, string Description)> GetSchedule(string date)
    {
        var stored = Query("SELECT time_display, description FROM schedule WHERE date = $1 ORDER BY minutes",
            r => (r.GetString(0), r.GetString(1)), date);
        if (!DateOnly.TryParse(date, out var d)) return stored;
        return HolidaysNotIn(Aegis.Core.Schedule.Holidays.On(d), stored.Select(e => e.Item2))
            .Select(h => ("", h)).Concat(stored).ToList();
    }

    // A holiday Zach already added by hand ("Halloween party") isn't shown twice.
    private static IEnumerable<string> HolidaysNotIn(IEnumerable<string> holidays, IEnumerable<string> descriptions) =>
        holidays.Where(h => !descriptions.Any(d => d.Contains(h, StringComparison.OrdinalIgnoreCase)));

    public sealed record ScheduleEvent(long Id, string Date, int Minutes, int? EndMinutes, string Time, string Description);

    private static ScheduleEvent MapEvent(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetInt32(2),
        r.IsDBNull(3) ? null : r.GetInt32(3), r.GetString(4), r.GetString(5));

    private const string EventCols = "rowid, date, minutes, end_minutes, time_display, description";

    /// <summary>One day's events WITH id + end, earliest first — for precise edits and conflict checks.</summary>
    public IReadOnlyList<ScheduleEvent> GetScheduleEvents(string date) =>
        Query($"SELECT {EventCols} FROM schedule WHERE date = $1 ORDER BY minutes", MapEvent, date);

    /// <summary>The event with this id, or null.</summary>
    public ScheduleEvent? GetScheduleEvent(long id) =>
        Query($"SELECT {EventCols} FROM schedule WHERE rowid = $1", MapEvent, id).FirstOrDefault();

    /// <summary>Events across a date range whose description matches (case-insensitive substring) — lets an
    /// edit find "the dentist" or "band practice" without the user naming a day.</summary>
    public IReadOnlyList<ScheduleEvent> FindScheduleEvents(string fromDate, string toDate, string descNeedle)
    {
        var needle = descNeedle.Trim();
        if (needle.Length == 0) return [];
        return Query($"SELECT {EventCols} FROM schedule WHERE date >= $1 AND date <= $2 " +
                     "AND description LIKE $3 COLLATE NOCASE ORDER BY date, minutes",
            MapEvent, fromDate, toDate, $"%{needle}%");
    }

    /// <summary>The id of an identical event already on that day (same start + same description), or null —
    /// so an add can report the existing one instead of duplicating it.</summary>
    public long? FindDuplicateSchedule(string date, int minutes, string description)
    {
        var rows = Query("SELECT rowid FROM schedule WHERE date = $1 AND minutes = $2 " +
                         "AND description = $3 COLLATE NOCASE LIMIT 1",
            r => r.GetInt64(0), date, minutes, description.Trim());
        return rows.Count == 0 ? null : rows[0];
    }

    /// <summary>Timed events on a day whose interval intersects [start,end) — for a conflict warning. A
    /// point event (no end) is treated as a zero-length instant, so only a true time clash flags.</summary>
    public IReadOnlyList<ScheduleEvent> FindScheduleOverlaps(string date, int startMinutes, int? endMinutes)
    {
        const int NoTime = 24 * 60;
        if (startMinutes >= NoTime) return []; // untimed — nothing to clash with
        var aEnd = endMinutes ?? startMinutes;
        return GetScheduleEvents(date)
            .Where(e => e.Minutes < NoTime)
            .Where(e => { var bEnd = e.EndMinutes ?? e.Minutes; return startMinutes < bEnd && e.Minutes < aEnd; })
            .ToList();
    }

    /// <summary>Change one event by id — only the non-null fields. Records a before-image so it's undoable.
    /// Returns false if the id no longer exists.</summary>
    public bool UpdateScheduleEvent(long id, int? newStart, int? newEnd, string? newTimeDisplay, string? newDescription)
    {
        var e = GetScheduleEvent(id);
        if (e is null) return false;

        PushUndo($"changed \"{e.Description}\" on {e.Date}",
            new { op = "schedule.update", id, minutes = e.Minutes, end = e.EndMinutes?.ToString() ?? "", time = e.Time, description = e.Description });

        Execute("UPDATE schedule SET minutes = $2, end_minutes = $3, time_display = $4, description = $5 WHERE rowid = $1",
            id,
            newStart ?? e.Minutes,
            (object?)(newEnd ?? e.EndMinutes) ?? DBNull.Value,
            newTimeDisplay ?? e.Time,
            (newDescription ?? e.Description).Trim());
        return true;
    }

    /// <summary>One day's events WITH their start-minute (for proactive "X minutes before" alerts). NoTime
    /// entries have minutes = 1440.</summary>
    public IReadOnlyList<(int Minutes, string Time, string Description)> GetScheduleTimed(string date) =>
        Query("SELECT minutes, time_display, description FROM schedule WHERE date = $1 ORDER BY minutes",
            r => (r.GetInt32(0), r.GetString(1), r.GetString(2)), date);

    /// <summary>Events across a date range (inclusive), grouped-friendly: ordered by date then time.</summary>
    public IReadOnlyList<(string Date, string Time, string Description)> GetScheduleRange(string fromDate, string toDate)
    {
        var stored = Query("SELECT date, time_display, description FROM schedule WHERE date >= $1 AND date <= $2 ORDER BY date, minutes",
            r => (r.GetString(0), r.GetString(1), r.GetString(2)), fromDate, toDate);
        if (!DateOnly.TryParse(fromDate, out var from) || !DateOnly.TryParse(toDate, out var to)) return stored;
        var byDate = stored.ToLookup(e => e.Item1);
        var holidays = Aegis.Core.Schedule.Holidays.Between(from, to)
            .GroupBy(h => h.Date.ToString("yyyy-MM-dd"))
            .SelectMany(g => HolidaysNotIn(g.Select(h => h.Name), byDate[g.Key].Select(e => e.Item3)).Select(n => (g.Key, "", n)));
        // Stable sort by date keeps each day's holidays ahead of its stored (time-ordered) events.
        return holidays.Concat(stored).OrderBy(e => e.Item1, StringComparer.Ordinal).ToList();
    }

    public int ClearSchedule(string date) => ExecuteCount("DELETE FROM schedule WHERE date = $1", date);

    /// <summary>Remove the specific event(s) on a day whose description matches (case-insensitive substring)
    /// — so a single wrong entry can be fixed without wiping the whole day. Returns what was removed.</summary>
    public IReadOnlyList<string> RemoveScheduleEvent(string date, string descNeedle)
    {
        var needle = descNeedle.Trim();
        if (needle.Length == 0) return [];
        var matches = Query(
            "SELECT rowid, description FROM schedule WHERE date = $1 AND description LIKE $2 COLLATE NOCASE",
            r => (r.GetInt64(0), r.GetString(1)), date, $"%{needle}%");
        foreach (var (rowid, _) in matches) ExecuteCount("DELETE FROM schedule WHERE rowid = $1", rowid);
        return matches.Select(m => m.Item2).ToList();
    }

    public int ClearScheduleRange(string fromDate, string toDate) =>
        ExecuteCount("DELETE FROM schedule WHERE date >= $1 AND date <= $2", fromDate, toDate);

    // ---- household: Anna (TASK-ANNA1-4). Kept OUT of the brain's memory block (not GetPreferences) so her
    // details aren't shipped to the API every turn — only read when an Anna tool/trigger actually runs. ----

    public void SetAnnaValue(string key, string value) =>
        Execute("INSERT INTO anna(key, value) VALUES($1, $2) ON CONFLICT(key) DO UPDATE SET value = $2", key, value.Trim());

    public string? GetAnnaValue(string key)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT value FROM anna WHERE key = $1";
        cmd.Parameters.AddWithValue("$1", key);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>Queue a "tell Anna when she's home" message.</summary>
    public void QueueAnnaMessage(string text)
    {
        var t = text.Trim();
        if (t.Length > 0) Execute("INSERT INTO anna_messages(ts, text) VALUES($1, $2)", DateTime.UtcNow.ToString("o"), t);
    }

    public IReadOnlyList<string> GetAnnaMessages() =>
        Query("SELECT text FROM anna_messages ORDER BY id", r => r.GetString(0));

    /// <summary>Deliver-then-clear: read the queued messages and remove them (so they don't repeat).</summary>
    public IReadOnlyList<string> TakeAnnaMessages()
    {
        var msgs = GetAnnaMessages();
        if (msgs.Count > 0) ExecuteCount("DELETE FROM anna_messages");
        return msgs;
    }

    // ---- named lists (TASK-LIFE2): grocery / to-do / any custom list, by voice ----

    /// <summary>Append an item to a named list. Duplicates (case-insensitive) are skipped so "add milk"
    /// twice doesn't stack. Returns true if added, false if it was already there.</summary>
    public bool AddListItem(string list, string item)
    {
        var l = Normalize(list);
        var text = item.Trim();
        if (text.Length == 0) return false;
        using (var check = _db.CreateCommand())
        {
            check.CommandText = "SELECT 1 FROM lists WHERE list = $1 AND item = $2 COLLATE NOCASE LIMIT 1";
            check.Parameters.AddWithValue("$1", l);
            check.Parameters.AddWithValue("$2", text);
            if (check.ExecuteScalar() is not null) return false;
        }
        PushUndo($"added \"{text}\" to your {l} list", new { op = "list.add", list = l, item = text });
        Execute("INSERT INTO lists(list, item, ts) VALUES($1, $2, $3)", l, text, DateTime.UtcNow.ToString("o"));
        Bump();
        return true;
    }

    /// <summary>Remove an item from a list (case-insensitive substring match). Returns what was removed.</summary>
    public IReadOnlyList<string> RemoveListItem(string list, string item)
    {
        var l = Normalize(list);
        var needle = item.Trim();
        if (needle.Length == 0) return [];
        var matches = Query(
            "SELECT rowid, item FROM lists WHERE list = $1 AND item LIKE $2 COLLATE NOCASE",
            r => (r.GetInt64(0), r.GetString(1)), l, $"%{needle}%");
        foreach (var (rowid, _) in matches) ExecuteCount("DELETE FROM lists WHERE rowid = $1", rowid);
        if (matches.Count > 0) Bump();
        return matches.Select(m => m.Item2).ToList();
    }

    /// <summary>Items on a named list, oldest first (the order they were added).</summary>
    public IReadOnlyList<string> GetList(string list) =>
        Query("SELECT item FROM lists WHERE list = $1 ORDER BY ts", r => r.GetString(0), Normalize(list));

    /// <summary>All list names that currently have at least one item.</summary>
    public IReadOnlyList<string> GetListNames() =>
        Query("SELECT DISTINCT list FROM lists ORDER BY list", r => r.GetString(0));

    /// <summary>Empty a named list. Returns how many items were removed.</summary>
    public int ClearList(string list)
    {
        var n = ExecuteCount("DELETE FROM lists WHERE list = $1", Normalize(list));
        if (n > 0) Bump();
        return n;
    }

    // ---- aliases ----

    public void SetAlias(string term, string meaning)
    {
        var t = Normalize(term);
        var old = ResolveAlias(t);
        PushUndo(old is null ? $"saved the shortcut \"{t}\"" : $"changed the shortcut \"{t}\"",
            new { op = "alias", term = t, had = old is not null, old = old ?? "" });
        Execute("INSERT INTO aliases(term, meaning) VALUES($1, $2) ON CONFLICT(term) DO UPDATE SET meaning = $2",
            t, meaning.Trim());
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
        var k = Normalize(key);
        var old = GetPreference(k);
        PushUndo(old is null ? $"saved the fact \"{k}\"" : $"changed the fact \"{k}\"",
            new { op = "pref", key = k, had = old is not null, old = old ?? "" });
        Execute("INSERT INTO preferences(key, value) VALUES($1, $2) ON CONFLICT(key) DO UPDATE SET value = $2",
            k, value.Trim());
        Bump();
    }

    /// <summary>Read one saved preference by key (normalized), or null. Public accessor for tools.</summary>
    public string? GetPreferenceValue(string key) => GetPreference(Normalize(key));

    private string? GetPreference(string normalizedKey)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT value FROM preferences WHERE key = $1";
        cmd.Parameters.AddWithValue("$1", normalizedKey);
        return cmd.ExecuteScalar() as string;
    }

    public IReadOnlyList<(string Key, string Value)> GetPreferences() =>
        Query("SELECT key, value FROM preferences ORDER BY key",
            r => (r.GetString(0), r.GetString(1)));

    // ---- routines (TASK-16) ----

    public void SaveRoutine(string name, IReadOnlyList<string> steps)
    {
        var n = Normalize(name);
        var oldJson = GetRoutineJson(n);
        PushUndo(oldJson is null ? $"saved the routine \"{n}\"" : $"changed the routine \"{n}\"",
            new { op = "routine", name = n, had = oldJson is not null, old = oldJson ?? "" });
        Execute("INSERT INTO routines(name, steps_json) VALUES($1, $2) ON CONFLICT(name) DO UPDATE SET steps_json = $2",
            n, JsonSerializer.Serialize(steps));
        Bump();
    }

    private string? GetRoutineJson(string normalizedName)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT steps_json FROM routines WHERE name = $1";
        cmd.Parameters.AddWithValue("$1", normalizedName);
        return cmd.ExecuteScalar() as string;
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

    /// <summary>Every app-launch event (app + when) over the window, for time-of-day pattern mining. Facts,
    /// not inference — timestamps are UTC (as stored); the caller converts to local for hour-of-day buckets.</summary>
    public IReadOnlyList<(string App, DateTime WhenUtc)> LaunchHistory(int days)
    {
        var cutoff = DateTime.UtcNow.AddDays(-days).ToString("o");
        return Query(
            "SELECT input, ts FROM action_log WHERE tool = 'launch_app' AND ok = 1 AND ts >= $1 ORDER BY ts DESC",
            r => (r.GetString(0), DateTime.Parse(r.GetString(1), null, System.Globalization.DateTimeStyles.RoundtripKind)),
            cutoff);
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
        var results = new List<(string App, int Count)>();
        while (reader.Read()) results.Add((LaunchTarget(reader.GetString(0)), reader.GetInt32(1)));
        // The same app logs two ways (router: "Epic Games Launcher"; brain tool: {"app":"Epic Games Launcher"}),
        // so merge after unwrapping or counts split and the raw JSON leaks into the suggestion text.
        return results.GroupBy(r => r.App, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.OrderByDescending(x => x.Count).ThenByDescending(x => x.App != x.App.ToLowerInvariant()).First().App,
                          g.Sum(x => x.Count)))
            .OrderByDescending(x => x.Item2).ToList();
    }

    /// <summary>The app name from a launch_app log input — plain text (router) or the brain tool's JSON args.</summary>
    internal static string LaunchTarget(string input)
    {
        if (!input.TrimStart().StartsWith('{')) return input;
        try
        {
            using var doc = JsonDocument.Parse(input);
            return doc.RootElement.TryGetProperty("app", out var app) && app.ValueKind == JsonValueKind.String
                && app.GetString() is { Length: > 0 } s ? s : input;
        }
        catch (JsonException) { return input; }
    }

    // ---- clipboard quick-capture (TASK-CLIP1) ----

    /// <summary>"Remember this" → save the current clipboard text, timestamped.</summary>
    public void SaveCapture(string content)
    {
        var text = content.Trim();
        if (text.Length == 0) return;
        if (text.Length > 4000) text = text[..4000]; // cap a runaway paste
        Execute("INSERT INTO captures(ts, content) VALUES($1, $2)", DateTime.UtcNow.ToString("o"), text);
    }

    /// <summary>"What did I copy earlier?" → most recent captures first.</summary>
    public IReadOnlyList<(DateTime Ts, string Content)> RecentCaptures(int count = 10) =>
        Query($"SELECT ts, content FROM captures ORDER BY ts DESC LIMIT {count}",
            r => (DateTime.Parse(r.GetString(0), null, System.Globalization.DateTimeStyles.AdjustToUniversal),
                  r.GetString(1)));

    /// <summary>Captures auto-prune past N days so the store can't grow unbounded.</summary>
    public int PruneCaptures(int retentionDays)
    {
        var cutoff = DateTime.UtcNow.AddDays(-retentionDays).ToString("o");
        return ExecuteCount("DELETE FROM captures WHERE ts < $1", cutoff);
    }

    // ---- queryable history (TASK-INT1, read-only over the action log) ----

    public IReadOnlyList<(DateTime Ts, string Tool, string Input, bool Ok)> ActionsInRange(DateTime fromUtc, DateTime toUtc)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT ts, tool, input, ok FROM action_log WHERE ts >= $1 AND ts < $2 ORDER BY ts DESC";
        cmd.Parameters.AddWithValue("$1", fromUtc.ToString("o"));
        cmd.Parameters.AddWithValue("$2", toUtc.ToString("o"));
        using var r = cmd.ExecuteReader();
        var res = new List<(DateTime, string, string, bool)>();
        while (r.Read())
            res.Add((DateTime.Parse(r.GetString(0), null, System.Globalization.DateTimeStyles.AdjustToUniversal),
                r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2), r.GetInt32(3) == 1));
        return res;
    }

    /// <summary>Most recent logged action whose tool or input matches the term (e.g. "when did I last touch X").</summary>
    public (DateTime Ts, string Tool, string Input)? LastActionMatching(string term)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT ts, tool, input FROM action_log WHERE tool LIKE $1 OR input LIKE $1 ORDER BY ts DESC LIMIT 1";
        cmd.Parameters.AddWithValue("$1", $"%{term.Trim()}%");
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return (DateTime.Parse(r.GetString(0), null, System.Globalization.DateTimeStyles.AdjustToUniversal),
            r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2));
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
                "DELETE FROM action_log; DELETE FROM boot_clusters; DELETE FROM learned_decisions; " +
                "DELETE FROM captures; DELETE FROM lists; DELETE FROM anna; DELETE FROM anna_messages; " +
                "DELETE FROM schedule; DELETE FROM undo_log; DELETE FROM skills; DELETE FROM corrections; " +
                "DELETE FROM issues; DELETE FROM documents; DELETE FROM jobs;");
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

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params object[] args)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        for (var i = 0; i < args.Length; i++)
            cmd.Parameters.AddWithValue($"${i + 1}", args[i]);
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
