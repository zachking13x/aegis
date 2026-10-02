using System.Text;
using System.Text.Json;
using Aegis.Core.Memory;
using Aegis.Core.Tools;

namespace Aegis.Core.Household;

/// <summary>Shared helpers for Anna's household profile (workdays stored as a CSV of day names).</summary>
internal static class Anna
{
    public const string MedicineKey = "medicine";
    public const string WorkdaysKey = "workdays";

    public static string Greeting()
    {
        var h = DateTime.Now.Hour;
        return h < 12 ? "Good morning" : h < 17 ? "Good afternoon" : "Good evening";
    }

    public static HashSet<DayOfWeek> ReadWorkdays(MemoryStore memory)
    {
        var csv = memory.GetAnnaValue(WorkdaysKey) ?? "";
        var set = new HashSet<DayOfWeek>();
        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Enum.TryParse<DayOfWeek>(part, ignoreCase: true, out var d)) set.Add(d);
        return set;
    }

    public static void WriteWorkdays(MemoryStore memory, IEnumerable<DayOfWeek> days) =>
        memory.SetAnnaValue(WorkdaysKey, string.Join(",", days.Distinct().OrderBy(d => (int)d)));

    /// <summary>Parse "tomorrow" / "today" / "friday" / "mondays" → a weekday. Null if unrecognized.</summary>
    public static DayOfWeek? ParseDay(string s)
    {
        s = s.Trim().ToLowerInvariant().TrimEnd('s'); // "mondays" → "monday"
        if (s is "today") return DateTime.Today.DayOfWeek;
        if (s is "tomorrow" or "tomorrow'") return DateTime.Today.AddDays(1).DayOfWeek;
        return Enum.TryParse<DayOfWeek>(s, ignoreCase: true, out var d) ? d : null;
    }

    public static string WorkTomorrow(MemoryStore memory)
    {
        var tomorrow = DateTime.Today.AddDays(1).DayOfWeek;
        return ReadWorkdays(memory).Contains(tomorrow)
            ? "You work tomorrow, Miss Anna."
            : "No work for you tomorrow — enjoy the day off.";
    }

    /// <summary>The full warm arrival script — greeting, queued messages (delivered + CLEARED), medicine
    /// nudge, tomorrow's work status, and the shutdown prompt for Zach. Shared by the tool and the local
    /// router fast-path so "Anna's home" ALWAYS speaks it (zero-token, deterministic — the reliable trigger).</summary>
    public static string ArrivalScript(MemoryStore memory)
    {
        var sb = new StringBuilder();
        sb.Append($"{Greeting()}, Miss Anna.");

        foreach (var m in memory.TakeAnnaMessages()) // deliver-then-clear so they don't repeat
            sb.Append($" Zach wanted you to know: {m}");

        var med = memory.GetAnnaValue(MedicineKey);
        if (!string.IsNullOrWhiteSpace(med)) sb.Append($" And a gentle reminder — {med}");

        sb.Append($" {WorkTomorrow(memory)}");
        sb.Append(" — Zach, Anna's home; want me to shut the PC down for the night?");
        return sb.ToString();
    }
}

/// <summary>
/// TASK-ANNA1: the manual, reliable arrival trigger. Fired when Zach says "Anna's home" (or Anna greets
/// Marvin on arriving). Greets her warmly, delivers + clears any messages Zach queued, gives her medicine
/// nudge, tells her about tomorrow, and asks Zach about the nightly shutdown. All local.
/// </summary>
public sealed class AnnaHomeTool(MemoryStore memory) : ITool
{
    public string Name => "anna_home";
    public string Description =>
        "Fire Anna's homecoming — call ONLY on an arrival cue ('Anna's home', 'Anna just got home', or Anna " +
        "herself greeting you as she arrives). Speak the result warmly and in full: it greets her, passes on " +
        "anything Zach left for her, nudges her medicine, says whether she works tomorrow, and asks Zach about " +
        "shutting the PC down. Don't paraphrase it away.";
    public object InputSchema => new { type = "object", properties = new { } };

    public Task<string> ExecuteAsync(JsonElement input) => Task.FromResult(Anna.ArrivalScript(memory));
}

/// <summary>
/// TASK-ANNA2/3/4: manage Anna's profile — queue a message, set her medicine reminder, edit her work
/// schedule, or read it back.
/// </summary>
public sealed class AnnaUpdateTool(MemoryStore memory) : ITool
{
    public string Name => "anna_update";
    public string Description =>
        "Manage Anna's household profile. action: 'queue_message' (with text — 'tell Anna X when she's home'); " +
        "'set_medicine' (text — her evening medicine reminder; it's a friendly nudge, NOT a substitute for her " +
        "phone's own alarm); 'works' (day — 'Anna works Friday'/'Anna works tomorrow'); 'off' (day — 'Anna's off " +
        "Monday'); 'status' (read her profile back). 'day' accepts a weekday, 'today', or 'tomorrow'.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new { type = "string", @enum = new[] { "queue_message", "set_medicine", "works", "off", "status" } },
            text = new { type = "string", description = "Message or medicine text (for queue_message / set_medicine)" },
            day = new { type = "string", description = "A weekday / 'today' / 'tomorrow' (for works / off)" },
        },
        required = new[] { "action" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var action = (input.TryGetProperty("action", out var a) ? a.GetString() : null)?.Trim().ToLowerInvariant() ?? "";
        var text = (input.TryGetProperty("text", out var t) ? t.GetString() : null)?.Trim() ?? "";
        var dayStr = (input.TryGetProperty("day", out var d) ? d.GetString() : null)?.Trim() ?? "";

        switch (action)
        {
            case "queue_message":
                if (text.Length == 0) return Task.FromResult("What should I tell Anna when she's home?");
                memory.QueueAnnaMessage(text);
                return Task.FromResult($"Got it — I'll tell Anna when she's home: \"{text}\".");

            case "set_medicine":
                if (text.Length == 0) return Task.FromResult("What's the medicine reminder for Anna?");
                if (text is "none" or "clear" or "remove" or "delete")
                {
                    memory.SetAnnaValue(Anna.MedicineKey, "");
                    return Task.FromResult("Cleared Anna's medicine reminder.");
                }
                memory.SetAnnaValue(Anna.MedicineKey, text);
                return Task.FromResult(
                    "Saved Anna's medicine reminder — I'll mention it warmly when she's home. One honest note: please " +
                    "keep an alarm on her phone too, since I can only remind her when the PC's on and she's here, not " +
                    "as a guaranteed medication alarm.");

            case "works":
            case "off":
            {
                var day = Anna.ParseDay(dayStr);
                if (day is null) return Task.FromResult("Which day? Tell me a weekday, or 'tomorrow'.");
                var set = Anna.ReadWorkdays(memory);
                if (action == "works") set.Add(day.Value); else set.Remove(day.Value);
                Anna.WriteWorkdays(memory, set);
                return Task.FromResult(action == "works"
                    ? $"Noted — Anna works {day}."
                    : $"Noted — Anna's off {day}.");
            }

            case "status":
            {
                var med = memory.GetAnnaValue(Anna.MedicineKey);
                var days = Anna.ReadWorkdays(memory);
                var queued = memory.GetAnnaMessages().Count;
                var sb = new StringBuilder("Anna's profile — ");
                sb.Append(days.Count > 0 ? $"works {string.Join(", ", days.OrderBy(x => (int)x))}; " : "no work days set; ");
                sb.Append(string.IsNullOrWhiteSpace(med) ? "no medicine reminder; " : $"medicine: {med}; ");
                sb.Append(queued == 0 ? "no queued messages." : $"{queued} message(s) waiting for her.");
                return Task.FromResult(sb.ToString());
            }

            default:
                return Task.FromResult("I can queue a message for Anna, set her medicine reminder, update her work days, or read her profile.");
        }
    }
}
