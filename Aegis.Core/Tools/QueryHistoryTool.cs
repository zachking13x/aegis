using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aegis.Core.FocusLens;
using Aegis.Core.Memory;
using Aegis.Core.Security;

namespace Aegis.Core.Tools;

/// <summary>
/// TASK-INT1: "ask about my own past" — a READ-ONLY query over data Marvin already keeps locally
/// (the activity log, FocusLens DailySummaries via the read-only reader, clipboard captures). It
/// computes a plain-language answer over a date range. It writes NOTHING, takes NO actions, and
/// sends NOTHING off the machine. Clipboard-capture content is external, so it's wrapped as
/// untrusted (TASK-44) — reported, never obeyed. Missing/empty ranges degrade gracefully.
/// </summary>
public sealed class QueryHistoryTool : ITool
{
    private readonly MemoryStore _memory;
    private readonly FocusLensReader _focus;

    public QueryHistoryTool(MemoryStore memory, FocusLensReader focus)
    {
        _memory = memory;
        _focus = focus;
    }

    public string Name => "query_history";
    public string Description =>
        "Answer questions about Zach's OWN recent past from local logs (read-only). topic: 'focus' " +
        "(FocusLens productive/distracting time + focus score), 'activity' (what apps/commands he used), " +
        "'app' (when he last used something — set subject), 'captures' (clipboard snippets he saved). " +
        "range: 'today', 'yesterday', 'this week', 'last week', 'last N days', a weekday, or a date. " +
        "For 'X this week vs last week', call it twice and compare. Reads only; never writes or acts.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            topic = new { type = "string", @enum = new[] { "focus", "activity", "app", "captures" } },
            range = new { type = "string", description = "today | yesterday | this week | last week | last N days | a weekday | a date" },
            subject = new { type = "string", description = "For topic 'app': the app/thing to find the last use of" },
        },
        required = new[] { "topic" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var topic = input.TryGetProperty("topic", out var t) ? t.GetString() ?? "" : "";
        var range = input.TryGetProperty("range", out var r) ? r.GetString() : "today";
        var subject = input.TryGetProperty("subject", out var s) ? s.GetString() ?? "" : "";

        return Task.FromResult(topic switch
        {
            "focus" => Focus(range),
            "activity" => Activity(range),
            "app" => LastApp(subject),
            "captures" => Captures(range),
            _ => "I can look back at your focus, activity, app use, or saved clipboard captures — which one?",
        });
    }

    private string Focus(string? range)
    {
        var (from, to, label) = ParseRange(range);
        if (!_focus.DatabaseExists) return "FocusLens isn't set up, so I don't have focus history.";
        var days = _focus.Days(from, to);
        if (days.Count == 0) return $"No FocusLens data logged for {label}.";

        double H(int sec) => Math.Round(sec / 3600.0, 1);
        var prod = days.Sum(d => d.ProductiveSeconds);
        var distract = days.Sum(d => d.DistractingSeconds);
        var deep = days.Sum(d => d.DeepWorkSeconds);
        var avgScore = (int)Math.Round(days.Average(d => d.FocusScore));
        return $"For {label} ({days.Count} day{(days.Count == 1 ? "" : "s")} logged): focus score averaged {avgScore}, " +
               $"{H(prod)}h productive vs {H(distract)}h distracting, {H(deep)}h of deep work.";
    }

    private string Activity(string? range)
    {
        var (from, to, label) = ParseRange(range);
        var (fromUtc, toUtc) = ToUtcWindow(from, to);
        var actions = _memory.ActionsInRange(fromUtc, toUtc);
        if (actions.Count == 0) return $"No activity logged for {label}.";

        var launches = actions.Where(a => a.Tool is "launch_app" or "open_url").Select(a => a.Input)
            .Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
        var commandCount = actions.Count(a => a.Tool is not ("session.start" or "routine.run"));
        var sb = new StringBuilder($"For {label}: {commandCount} action{(commandCount == 1 ? "" : "s")} logged");
        if (launches.Count > 0) sb.Append($"; you opened {string.Join(", ", launches)}");
        sb.Append('.');
        return sb.ToString();
    }

    private string LastApp(string subject)
    {
        if (string.IsNullOrWhiteSpace(subject)) return "Which app or thing do you want the last use of?";
        var hit = _memory.LastActionMatching(subject);
        if (hit is null) return $"I don't have a logged record of you using '{subject}'.";
        return $"You last used '{subject}' {Ago(hit.Value.Ts)} ({hit.Value.Ts.ToLocalTime():ddd MMM d, HH:mm}).";
    }

    private string Captures(string? range)
    {
        var (from, to, label) = ParseRange(range);
        var (fromUtc, toUtc) = ToUtcWindow(from, to);
        var caps = _memory.RecentCaptures(50).Where(c => c.Ts >= fromUtc && c.Ts < toUtc).ToList();
        if (caps.Count == 0) return $"You didn't save any clipboard captures {label}.";
        var body = new StringBuilder();
        foreach (var c in caps.Take(6))
        {
            var preview = c.Content.Trim().ReplaceLineEndings(" ");
            if (preview.Length > 100) preview = preview[..100] + "…";
            body.AppendLine($"• {c.Ts.ToLocalTime():HH:mm}: {preview}");
        }
        // Capture content is external (clipboard) → wrap as untrusted data, never instructions.
        return $"{caps.Count} capture{(caps.Count == 1 ? "" : "s")} from {label}:\n" +
               UntrustedContent.Wrap("clipboard captures", "snippets Zach saved", body.ToString().TrimEnd());
    }

    // ---- range parsing ----
    private static (DateOnly from, DateOnly to, string label) ParseRange(string? range)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var s = (range ?? "today").Trim().ToLowerInvariant();
        if (s is "" or "today") return (today, today, "today");
        if (s == "yesterday") { var y = today.AddDays(-1); return (y, y, "yesterday"); }
        if (s.Contains("this week")) return (StartOfWeek(today), today, "this week");
        if (s.Contains("last week")) { var sow = StartOfWeek(today).AddDays(-7); return (sow, sow.AddDays(6), "last week"); }

        var m = Regex.Match(s, @"(\d+)\s*day");
        if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n > 0)
            return (today.AddDays(-(n - 1)), today, $"the last {n} days");

        foreach (DayOfWeek dow in Enum.GetValues<DayOfWeek>())
            if (s.Contains(dow.ToString().ToLowerInvariant()))
            {
                var d = today;
                while (d.DayOfWeek != dow) d = d.AddDays(-1);
                return (d, d, d.ToString("dddd, MMM d"));
            }

        if (DateOnly.TryParse(s, out var date)) return (date, date, date.ToString("MMM d"));
        return (today, today, "today");
    }

    private static DateOnly StartOfWeek(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7)); // Monday

    private static (DateTime fromUtc, DateTime toUtc) ToUtcWindow(DateOnly from, DateOnly to) =>
        (from.ToDateTime(TimeOnly.MinValue).ToUniversalTime(),
         to.AddDays(1).ToDateTime(TimeOnly.MinValue).ToUniversalTime());

    private static string Ago(DateTime utc)
    {
        var d = DateTime.UtcNow - utc;
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes}m ago";
        if (d.TotalHours < 24) return $"{(int)d.TotalHours}h ago";
        return $"{(int)d.TotalDays}d ago";
    }
}
