using System.Text;
using System.Text.Json;
using Aegis.Core.Memory;
using Aegis.Core.Reminders;
using Aegis.Core.Tools;

namespace Aegis.Core.Briefing;

/// <summary>
/// TASK-R3 / TASK-LIFE6: ad-hoc briefing on request ("give me my briefing", "what's my day look like?",
/// "how's everything?"). Composes the same 3-source report the scheduler delivers — PC health, Marvin's
/// own usage/diagnostics, FocusLens — and adds the day's reminders + a lists summary so it's a real
/// "what's my day" rundown. Read-only.
/// </summary>
public sealed class DailyBriefingTool(BriefingComposer composer, ReminderStore reminders, MemoryStore memory) : ITool
{
    public string Name => "daily_briefing";
    public string Description =>
        "Give a full briefing / 'what's my day look like': PC health, Marvin's own usage/diagnostics today, " +
        "FocusLens focus (vs yesterday), plus today's reminders and your lists. Use for 'brief me', 'what's my " +
        "day', 'daily report', 'how's everything / how's it going', 'give me the rundown'. Read-only.";
    public object InputSchema => new { type = "object", properties = new { } };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var sb = new StringBuilder(composer.Compose("now").Spoken);

        // Today's reminders (due before tomorrow), soonest first.
        var endOfToday = DateTime.Now.Date.AddDays(1);
        var todays = reminders.Pending()
            .Where(r => r.DueUtc.ToLocalTime() < endOfToday)
            .OrderBy(r => r.DueUtc)
            .ToList();
        if (todays.Count > 0)
        {
            sb.Append(" Today's reminders: ");
            sb.Append(string.Join("; ", todays.Select(r => $"{r.Text} at {r.DueUtc.ToLocalTime():h:mm tt}")));
            sb.Append('.');
        }

        // Lists summary (counts only — terse).
        var lists = memory.GetListNames();
        if (lists.Count > 0)
        {
            var parts = lists.Select(l => $"{memory.GetList(l).Count} on {l}");
            sb.Append(" Lists: ");
            sb.Append(string.Join(", ", parts));
            sb.Append('.');
        }

        return Task.FromResult(sb.ToString());
    }
}
