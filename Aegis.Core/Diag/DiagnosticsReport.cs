using Aegis.Core.Api;
using Aegis.Core.Memory;

namespace Aegis.Core.Diag;

/// <summary>
/// TASK-T1: assembles the human-readable health report from the three real sources —
/// diagnostics (turns/wake), memory's action log (tool failures), and the usage CSV
/// (spend). Shared by the self_report tool (spoken) and the tray Diagnostics window.
/// Reporting only — it computes nothing that changes behaviour.
/// </summary>
public static class DiagnosticsReport
{
    public static string Build(DiagnosticsStore diag, MemoryStore memory, UsageLogger usage)
    {
        var today = diag.Summarize(DateTime.UtcNow.Date);
        var yest = diag.Summarize(DateTime.UtcNow.Date.AddDays(-1));

        var spendToday = usage.CostToday();
        var spendYest = usage.CostSince(DateTime.UtcNow.Date.AddDays(-1)) - spendToday;

        var lines = new List<string>();

        if (today.Turns == 0)
            lines.Add("No commands yet today.");
        else
        {
            var ok = today.Turns - today.Failures;
            lines.Add($"Today: {today.Turns} commands, {ok} ok / {today.Failures} failed.");

            if (today.Failures > 0)
            {
                var fails = memory.ToolFailures(1);
                if (fails.Count > 0)
                    lines.Add("  Failures: " + string.Join(", ", fails.Select(f => $"{f.Tool} ×{f.Count}")) + ".");
            }

            var trend = Trend(today.AvgTotalMs, yest.AvgTotalMs);
            lines.Add($"  Avg response {today.AvgTotalMs / 1000:0.0}s{trend}.");
            var parts = new List<string>();
            if (today.AvgSttMs is { } s) parts.Add($"STT {s:0}ms");
            if (today.AvgBrainMs is { } b) parts.Add($"brain {b:0}ms");
            if (today.AvgTtsMs is { } t) parts.Add($"first-audio {t:0}ms");
            if (parts.Count > 0) lines.Add("  Breakdown: " + string.Join(", ", parts) + ".");

            lines.Add($"  Routing: {today.RouterHits} local / {today.BrainTurns} brain · {today.Desktop} desktop / {today.Remote} remote.");
        }

        lines.Add($"Spend: ${spendToday:0.####} today (${spendYest:0.####} yesterday).");

        if (today.WakeFires > 0)
            lines.Add($"Wake word: fired {today.WakeFires}× today, {today.WakeFalsePositives} false positive(s).");

        var crashes = diag.Crashes(7);
        var uptime = diag.Uptime;
        lines.Add($"Uptime {uptime:d'd 'h'h 'm'm'}" + (crashes > 0 ? $"; {crashes} unclean exit(s) in the last 7 days." : "; no crashes in the last 7 days."));

        return string.Join("\n", lines);
    }

    private static string Trend(double today, double yesterday)
    {
        if (yesterday <= 0 || today <= 0) return "";
        var pct = (today - yesterday) / yesterday * 100;
        if (Math.Abs(pct) < 12) return " (about the same as yesterday)";
        return pct > 0 ? $" (up from {yesterday / 1000:0.0}s yesterday)" : $" (down from {yesterday / 1000:0.0}s yesterday)";
    }
}
