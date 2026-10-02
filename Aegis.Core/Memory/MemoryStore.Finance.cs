using Microsoft.Data.Sqlite;

namespace Aegis.Core.Memory;

/// <summary>
/// Read-only-ish personal finance: recurring bills + subscriptions, and manually-logged / CSV-imported
/// expenses for spending summaries. NO bank or payment connectivity — Marvin never moves money; it only
/// tracks what Zach enters. Bills/expenses adds are undoable.
/// </summary>
public sealed partial class MemoryStore
{
    public sealed record Bill(long Id, string Name, double Amount, int DueDay, string Cadence, DateTime Ts);
    public sealed record Expense(long Id, DateTime When, double Amount, string Category, string Note);

    private static Bill MapBill(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetDouble(2), r.GetInt32(3), r.GetString(4),
        DateTime.Parse(r.GetString(5), null, System.Globalization.DateTimeStyles.RoundtripKind));

    /// <summary>Add a recurring bill/subscription (dueDay = day of month 1–31). Undoable.</summary>
    public long AddBill(string name, double amount, int dueDay, string cadence = "monthly")
    {
        Execute("INSERT INTO bills(name, amount, due_day, cadence, ts) VALUES($1, $2, $3, $4, $5)",
            name.Trim(), amount, Math.Clamp(dueDay, 1, 31), cadence.Trim().ToLowerInvariant(), DateTime.UtcNow.ToString("o"));
        var id = Query("SELECT last_insert_rowid()", r => r.GetInt64(0))[0];
        PushUndo($"added the bill \"{name.Trim()}\"", new { op = "row.delete", table = "bills", id });
        Bump();
        return id;
    }

    public IReadOnlyList<Bill> AllBills() =>
        Query("SELECT rowid, name, amount, due_day, cadence, ts FROM bills ORDER BY due_day", MapBill);

    public IReadOnlyList<string> RemoveBills(string nameNeedle)
    {
        var n = nameNeedle.Trim();
        if (n.Length == 0) return [];
        var matches = Query("SELECT rowid, name FROM bills WHERE name LIKE $1 COLLATE NOCASE",
            r => (r.GetInt64(0), r.GetString(1)), $"%{n}%");
        foreach (var (rowid, _) in matches) ExecuteCount("DELETE FROM bills WHERE rowid = $1", rowid);
        if (matches.Count > 0) Bump();
        return matches.Select(m => m.Item2).ToList();
    }

    /// <summary>The next calendar date a monthly bill falls due, on or after <paramref name="from"/>.</summary>
    public static DateTime NextDue(int dueDay, DateTime from)
    {
        int Clamp(int y, int m) => Math.Min(dueDay, DateTime.DaysInMonth(y, m));
        var candidate = new DateTime(from.Year, from.Month, Clamp(from.Year, from.Month));
        if (candidate >= from.Date) return candidate;
        var next = from.AddMonths(1);
        return new DateTime(next.Year, next.Month, Clamp(next.Year, next.Month));
    }

    /// <summary>Bills coming due within <paramref name="days"/> days, soonest first.</summary>
    public IReadOnlyList<(Bill Bill, DateTime Due)> BillsDueWithin(int days, DateTime? from = null)
    {
        var start = (from ?? DateTime.Today).Date;
        return AllBills()
            .Select(b => (Bill: b, Due: NextDue(b.DueDay, start)))
            .Where(x => (x.Due - start).TotalDays <= days)
            .OrderBy(x => x.Due)
            .ToList();
    }

    /// <summary>Log a single expense (manual or from CSV import). Undoable when <paramref name="undoable"/>.</summary>
    public long AddExpense(double amount, string category, string note, DateTime? when = null, bool undoable = true)
    {
        Execute("INSERT INTO expenses(ts, amount, category, note) VALUES($1, $2, $3, $4)",
            (when ?? DateTime.UtcNow).ToString("o"), amount, category.Trim().ToLowerInvariant(), note.Trim());
        var id = Query("SELECT last_insert_rowid()", r => r.GetInt64(0))[0];
        if (undoable) PushUndo($"logged a {amount:0.##} expense", new { op = "row.delete", table = "expenses", id });
        Bump();
        return id;
    }

    private static Expense MapExpense(SqliteDataReader r) => new(
        r.GetInt64(0), DateTime.Parse(r.GetString(1), null, System.Globalization.DateTimeStyles.RoundtripKind),
        r.GetDouble(2), r.GetString(3), r.GetString(4));

    public IReadOnlyList<Expense> ExpensesSince(DateTime sinceUtc) =>
        Query("SELECT id, ts, amount, category, note FROM expenses WHERE ts >= $1 ORDER BY ts DESC",
            MapExpense, sinceUtc.ToString("o"));

    /// <summary>Total + per-category spend over the last <paramref name="days"/> days.</summary>
    public (double Total, IReadOnlyList<(string Category, double Amount)> ByCategory) SpendingSummary(int days)
    {
        var since = DateTime.UtcNow.AddDays(-days);
        var rows = ExpensesSince(since);
        var byCat = rows.GroupBy(e => e.Category)
            .Select(g => (Category: g.Key.Length == 0 ? "uncategorized" : g.Key, Amount: g.Sum(e => e.Amount)))
            .OrderByDescending(x => x.Amount)
            .ToList();
        return (rows.Sum(e => e.Amount), byCat);
    }

    public int BillCount() => Query("SELECT COUNT(*) FROM bills", r => r.GetInt32(0))[0];
}
