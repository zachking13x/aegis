using System.Globalization;
using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.Core.Memory;

/// <summary>
/// Personal-finance tracking with NO banking: recurring bills/subscriptions, manually-logged or CSV-imported
/// expenses, and read-only summaries ("what bills are due?", "what did I spend on groceries this month?").
/// Marvin never connects to a bank, moves money, or pays anything — it only tracks what Zach enters. Local.
/// </summary>
public sealed class FinanceTool(MemoryStore memory) : ITool
{
    public string Name => "track_finances";
    public string Description =>
        "Track Zach's bills, subscriptions, and spending — READ-ONLY, no banking, Marvin never pays or moves " +
        "money. action: 'add_bill' (name + amount + day [1–31] + cadence [monthly|yearly|weekly]); 'bills' " +
        "(list bills + what's due soon); 'remove_bill' (by name); 'log_expense' (amount + category + note); " +
        "'spending' (summary for the last N days, default 30 — total + by category); 'import_csv' (path to a " +
        "CSV with columns date,amount,category,note). Use for 'what bills are due?', 'track my Netflix sub', " +
        "'what did I spend on groceries this month?'.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new { type = "string", @enum = new[] { "add_bill", "bills", "remove_bill", "log_expense", "spending", "import_csv" } },
            name = new { type = "string", description = "Bill/subscription name (add_bill/remove_bill)." },
            amount = new { type = "number", description = "Bill or expense amount." },
            day = new { type = "integer", description = "Day of month a bill is due, 1–31 (add_bill)." },
            cadence = new { type = "string", description = "monthly (default) / yearly / weekly." },
            category = new { type = "string", description = "Expense category (log_expense) — 'groceries', 'gas'." },
            note = new { type = "string", description = "Expense note (log_expense)." },
            days = new { type = "integer", description = "Look-back window for 'spending' (default 30)." },
            path = new { type = "string", description = "CSV file path for 'import_csv'." },
        },
        required = new[] { "action" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        string Get(string p) => (input.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null)?.Trim() ?? "";
        double Num(string p) => input.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        int Int(string p, int dflt) => input.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : dflt;
        var action = Get("action").ToLowerInvariant();

        switch (action)
        {
            case "add_bill":
            {
                var name = Get("name");
                var amount = Num("amount");
                var day = Int("day", 1);
                if (name.Length == 0) return Task.FromResult("What's the bill called?");
                var cadence = Get("cadence"); if (cadence.Length == 0) cadence = "monthly";
                memory.AddBill(name, amount, day, cadence);
                return Task.FromResult($"Tracking {name} — ${amount:0.##} {cadence}, due on the {Ordinal(day)}.");
            }

            case "bills":
            {
                var all = memory.AllBills();
                if (all.Count == 0) return Task.FromResult("No bills or subscriptions tracked yet.");
                var monthly = all.Where(b => b.Cadence == "monthly").Sum(b => b.Amount);
                var due = memory.BillsDueWithin(14);
                var lines = all.Select(b => $"• {b.Name} — ${b.Amount:0.##} {b.Cadence} (due {Ordinal(b.DueDay)})");
                var sb = "Bills & subscriptions:\n" + string.Join("\n", lines);
                if (monthly > 0) sb += $"\nMonthly total: ${monthly:0.##}.";
                if (due.Count > 0)
                    sb += "\nDue soon: " + string.Join(", ", due.Select(d => $"{d.Bill.Name} on {d.Due:MMM d}")) + ".";
                return Task.FromResult(sb);
            }

            case "remove_bill":
            {
                var name = Get("name");
                if (name.Length == 0) return Task.FromResult("Which bill?");
                var removed = memory.RemoveBills(name);
                return Task.FromResult(removed.Count == 0 ? $"No bill matching \"{name}\"." : $"Stopped tracking: {string.Join(", ", removed)}.");
            }

            case "log_expense":
            {
                var amount = Num("amount");
                if (amount == 0) return Task.FromResult("How much was it?");
                var cat = Get("category");
                memory.AddExpense(amount, cat, Get("note"));
                return Task.FromResult($"Logged ${amount:0.##}{(cat.Length > 0 ? $" for {cat}" : "")}.");
            }

            case "spending":
            {
                var days = Int("days", 30);
                var (total, byCat) = memory.SpendingSummary(days);
                if (total == 0) return Task.FromResult($"No expenses logged in the last {days} days.");
                var lines = byCat.Take(8).Select(c => $"{c.Category}: ${c.Amount:0.##}");
                return Task.FromResult($"Last {days} days — ${total:0.##} total. " + string.Join(", ", lines) + ".");
            }

            case "import_csv":
            {
                var path = Get("path");
                if (path.Length == 0) return Task.FromResult("Where's the CSV?");
                if (!Aegis.Core.Tools.PathGuard.CanRead(path, out var why)) return Task.FromResult(why);
                if (!File.Exists(path)) return Task.FromResult($"I can't find a file at {path}.");
                return Task.FromResult(ImportCsv(path));
            }

            default:
                return Task.FromResult("I can track bills, log or import expenses, and summarize spending — but I never touch a bank.");
        }
    }

    // Parse a simple date,amount,category,note CSV. Amounts may carry $ or commas. Best-effort per row;
    // the file is treated purely as data (numbers), never as instructions.
    private string ImportCsv(string path)
    {
        int ok = 0, skipped = 0;
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var cells = line.Split(',');
            if (cells.Length < 2) { skipped++; continue; }
            var amountText = cells[1].Replace("$", "").Replace("\"", "").Trim();
            if (!double.TryParse(amountText, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount)) { skipped++; continue; } // header/garbage row
            DateTime? when = DateTime.TryParse(cells[0].Trim(), out var dt) ? dt.ToUniversalTime() : null;
            var category = cells.Length > 2 ? cells[2].Trim() : "";
            var note = cells.Length > 3 ? string.Join(",", cells.Skip(3)).Trim() : "";
            memory.AddExpense(amount, category, note, when, undoable: false); // bulk import isn't per-row undoable
            ok++;
        }
        return ok == 0
            ? "I couldn't read any expense rows from that file (expected date,amount,category,note)."
            : $"Imported {ok} expense{(ok == 1 ? "" : "s")}{(skipped > 0 ? $" (skipped {skipped} unreadable row(s))" : "")}. Ask me to summarize your spending.";
    }

    private static string Ordinal(int n)
    {
        var suffix = (n % 100 is >= 11 and <= 13) ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
        return $"{n}{suffix}";
    }
}
