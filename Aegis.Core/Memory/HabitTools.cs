using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.Core.Memory;

/// <summary>
/// Habit + wellness check-ins — "log a glass of water", "took my meds", "slept 7 hours", "did 30 min of
/// cardio", then "how much water today?", "did I take my meds?", "what's my water streak?". A tracker ONLY:
/// it counts and reports what Zach logs. It must NOT give medical advice, dosing guidance, or interpret
/// symptoms — if asked, it defers to a professional. All local; each check-in is undoable.
/// </summary>
public sealed class HabitTool(MemoryStore memory) : ITool
{
    public string Name => "track_habit";
    public string Description =>
        "Log and report Zach's habit/wellness check-ins (water, medication, exercise, sleep, meals, custom). " +
        "action: 'log' (habit + optional amount + unit — 'log a glass of water' → habit 'water' amount 1 unit " +
        "'glass'; 'took my meds' → habit 'medication'); 'status' (a habit's total today, or 'today' for all " +
        "check-ins); 'streak' (consecutive days for a habit). TRACKER ONLY — never give medical advice, " +
        "dosing, or symptom interpretation; for anything clinical, tell Zach to check with a professional. Local.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new { type = "string", @enum = new[] { "log", "status", "streak" } },
            habit = new { type = "string", description = "The habit — 'water', 'medication', 'exercise', 'sleep', or custom. Use 'today' with status for everything." },
            amount = new { type = "number", description = "How much (default 1) — e.g. 2 glasses, 7 hours." },
            unit = new { type = "string", description = "Unit — 'glass', 'hours', 'minutes', 'mg' (optional)." },
        },
        required = new[] { "action" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        string Get(string p) => (input.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null)?.Trim() ?? "";
        var action = Get("action").ToLowerInvariant();
        var habit = Get("habit");
        var unit = Get("unit");
        var amount = input.TryGetProperty("amount", out var am) && am.ValueKind == JsonValueKind.Number ? am.GetDouble() : 1;

        switch (action)
        {
            case "log":
            {
                if (habit.Length == 0) return Task.FromResult("What should I log?");
                memory.LogHabit(habit, amount, unit);
                var total = memory.HabitTotalOn(habit);
                var u = unit.Length > 0 ? $" {unit}" : "";
                return Task.FromResult($"Logged. That's {Trim(total)}{u} of {habit.ToLowerInvariant()} today.");
            }

            case "status":
            {
                if (habit.Length == 0 || habit.Equals("today", StringComparison.OrdinalIgnoreCase))
                {
                    var habits = memory.DistinctHabits(1);
                    if (memory.HabitCheckinsToday() == 0) return Task.FromResult("No check-ins logged today yet.");
                    var lines = habits.Select(h => $"{h}: {Trim(memory.HabitTotalOn(h))}").Where(_ => true);
                    return Task.FromResult("Today's check-ins — " + string.Join(", ", lines) + ".");
                }
                var t = memory.HabitTotalOn(habit);
                return Task.FromResult(t == 0
                    ? $"Nothing logged for {habit.ToLowerInvariant()} today."
                    : $"{Trim(t)} of {habit.ToLowerInvariant()} logged today.");
            }

            case "streak":
            {
                if (habit.Length == 0) return Task.FromResult("Which habit's streak?");
                var s = memory.HabitStreak(habit);
                return Task.FromResult(s == 0
                    ? $"No current streak for {habit.ToLowerInvariant()}."
                    : $"{habit.ToLowerInvariant()}: {s}-day streak. Keep it going.");
            }

            default:
                return Task.FromResult("I can log a check-in, report today's status, or a streak.");
        }
    }

    private static string Trim(double d) => d == Math.Floor(d) ? ((long)d).ToString() : d.ToString("0.#");
}
