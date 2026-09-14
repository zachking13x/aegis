using Microsoft.Data.Sqlite;

namespace Aegis.Core.Memory;

/// <summary>
/// Habit check-ins — water, medication, exercise, sleep, meals, or any custom habit. A time-series of
/// (habit, amount, unit, timestamp). Local only, and STRICTLY a tracker: it counts and reports what Zach
/// logs, never gives medical advice or interprets health data. Each check-in is undoable.
/// </summary>
public sealed partial class MemoryStore
{
    public sealed record HabitLog(long Id, string Habit, double Amount, string Unit, DateTime Ts);

    /// <summary>Record one check-in. Returns the log id. Undoable (undo removes the check-in).</summary>
    public long LogHabit(string habit, double amount = 1, string unit = "")
    {
        var h = Normalize(habit);
        Execute("INSERT INTO habit_logs(habit, amount, unit, ts) VALUES($1, $2, $3, $4)",
            h, amount, unit.Trim(), DateTime.UtcNow.ToString("o"));
        var id = Query("SELECT last_insert_rowid()", r => r.GetInt64(0))[0];
        PushUndo($"logged {(amount == 1 ? "" : amount + " ")}{unit} {h}".Replace("  ", " ").Trim(),
            new { op = "row.delete", table = "habit_logs", id });
        Bump();
        return id;
    }

    private static HabitLog MapHabit(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetDouble(2), r.GetString(3),
        DateTime.Parse(r.GetString(4), null, System.Globalization.DateTimeStyles.RoundtripKind));

    /// <summary>Check-ins for a habit on a given LOCAL day (default today), newest first.</summary>
    public IReadOnlyList<HabitLog> HabitLogsOn(string habit, DateTime? localDay = null)
    {
        var day = (localDay ?? DateTime.Today).Date;
        return Query("SELECT id, habit, amount, unit, ts FROM habit_logs WHERE habit = $1 ORDER BY ts DESC",
                MapHabit, Normalize(habit))
            .Where(l => l.Ts.ToLocalTime().Date == day)
            .ToList();
    }

    /// <summary>Total amount logged for a habit on a local day (e.g. glasses of water today).</summary>
    public double HabitTotalOn(string habit, DateTime? localDay = null) =>
        HabitLogsOn(habit, localDay).Sum(l => l.Amount);

    /// <summary>Distinct habits logged in the last <paramref name="days"/> days.</summary>
    public IReadOnlyList<string> DistinctHabits(int days = 30)
    {
        var cutoff = DateTime.UtcNow.AddDays(-days).ToString("o");
        return Query("SELECT DISTINCT habit FROM habit_logs WHERE ts >= $1 ORDER BY habit", r => r.GetString(0), cutoff);
    }

    /// <summary>Consecutive days (ending today or yesterday) with at least one check-in for the habit.</summary>
    public int HabitStreak(string habit)
    {
        var days = Query("SELECT ts FROM habit_logs WHERE habit = $1", r => r.GetString(0), Normalize(habit))
            .Select(s => DateTime.Parse(s, null, System.Globalization.DateTimeStyles.RoundtripKind).ToLocalTime().Date)
            .ToHashSet();
        if (days.Count == 0) return 0;

        var cursor = DateTime.Today;
        if (!days.Contains(cursor)) cursor = cursor.AddDays(-1); // a streak can still be "alive" if today isn't logged yet
        if (!days.Contains(cursor)) return 0;

        var streak = 0;
        while (days.Contains(cursor)) { streak++; cursor = cursor.AddDays(-1); }
        return streak;
    }

    public int HabitCheckinsToday() =>
        Query("SELECT ts FROM habit_logs", r => r.GetString(0))
            .Count(s => DateTime.Parse(s, null, System.Globalization.DateTimeStyles.RoundtripKind).ToLocalTime().Date == DateTime.Today);
}
