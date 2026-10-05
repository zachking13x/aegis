using System.IO;
using Aegis.Core.Api;
using Aegis.Core.Diag;
using Aegis.Core.FocusLens;
using Aegis.Core.Memory;
using Aegis.Core.Tools;

namespace Aegis.Core.Briefing;

public sealed record BriefingSection(string Title, IReadOnlyList<string> Lines);

/// <summary>A composed briefing: structured sections for the cockpit card + one plain-language
/// line for speech.</summary>
public sealed record Briefing(string Slot, DateTime LocalTime, IReadOnlyList<BriefingSection> Sections, string Spoken);

/// <summary>
/// TASK-R3: composes the 3x-daily briefing from three live, local sources — PC stats, Marvin
/// self-diagnostics, FocusLens. Plain language, not a raw dump. Each source degrades on its own:
/// if one has no data, that section says so and the rest still reports. Deterministic (no API
/// call) so a scheduled report is instant, free, and can't fail on a network hiccup.
/// </summary>
public sealed class BriefingComposer(
    HardwareMonitor hw, DiagnosticsStore diag, MemoryStore memory, UsageLogger usage, FocusLensReader focus)
{
    public Briefing Compose(string slot)
    {
        var (pc, pcSay) = PcSection();
        var (ai, aiSay) = DiagnosticsSection();
        var (fl, flSay) = FocusSection();

        var greeting = slot switch
        {
            "morning" => "Morning.",
            "afternoon" => "Afternoon check-in.",
            "evening" => "Evening wrap-up.",
            _ => "Briefing.",
        };
        var spoken = string.Join(" ", new[] { greeting, pcSay, aiSay, flSay }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return new Briefing(slot, DateTime.Now, new[] { pc, ai, fl }, spoken);
    }

    // ---- 1. PC stats ----
    private (BriefingSection, string Say) PcSection()
    {
        var r = hw.Read();
        var lines = new List<string>();
        var notes = new List<string>();

        if (r.GpuLoad is { } gl)
        {
            var t = r.GpuTempC is { } gt ? $" / {gt:0}°C" : "";
            lines.Add($"GPU: {gl:0}% load{t}");
            if (r.GpuTempC is { } gtemp && gtemp >= 80) notes.Add($"GPU running hot at {gtemp:0}°C");
        }
        if (r.CpuLoad is { } cl)
            lines.Add($"CPU: {cl:0}% load{(r.CpuTempC is { } ct ? $" / {ct:0}°C" : " (temp n/a)")}");
        if (r.RamUsedGb is { } ram)
            lines.Add($"RAM: {ram:0.0} GB used{(r.RamLoad is { } rl ? $" ({rl:0}%)" : "")}");

        double freePct = 100; string diskLabel = "C:";
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var d = new DriveInfo(root);
            freePct = 100.0 * d.AvailableFreeSpace / d.TotalSize;
            diskLabel = root.TrimEnd('\\');
            lines.Add($"Disk {diskLabel}: {freePct:0}% free ({d.AvailableFreeSpace / 1_000_000_000.0:0} GB)");
            if (freePct < 12) notes.Add($"disk getting tight at {freePct:0}% free");

            // Every other fixed drive (e.g. D:) too — the briefing used to only ever look at the system drive.
            foreach (var other in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed && x.IsReady
                         && !string.Equals(x.Name, root, StringComparison.OrdinalIgnoreCase)).OrderBy(x => x.Name))
            {
                var pct = 100.0 * other.AvailableFreeSpace / other.TotalSize;
                var name = other.Name.TrimEnd('\\');
                lines.Add($"Disk {name}: {pct:0}% free ({other.AvailableFreeSpace / 1_000_000_000.0:0} GB)");
                if (pct < 12) notes.Add($"{name} getting tight at {pct:0}% free");
            }
        }
        catch { }

        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        lines.Add($"Up {up.Days}d {up.Hours}h");

        // Plain-language headline: lead with anything notable, else a calm all-good line.
        string say = notes.Count > 0
            ? "Heads up — " + string.Join(", ", notes) + "."
            : $"System's healthy{(r.GpuTempC is { } g ? $", GPU cool at {g:0}°C" : "")}, disk {freePct:0}% free.";
        return (new BriefingSection("PC", lines), say);
    }

    // ---- 2. Marvin self-diagnostics ----
    private (BriefingSection, string Say) DiagnosticsSection()
    {
        var today = diag.Summarize(DateTime.UtcNow.Date);
        var yest = diag.Summarize(DateTime.UtcNow.Date.AddDays(-1));
        var spendToday = usage.CostToday();

        if (today.Turns == 0)
            return (new BriefingSection("MARVIN", ["No commands yet today.", $"Spend ${spendToday:0.####}."]),
                "I've been quiet so far — no commands yet.");

        var lines = new List<string>();
        var failNote = "";
        if (today.Failures > 0)
        {
            var fails = memory.ToolFailures(1);
            failNote = fails.Count > 0 ? $" (mostly {fails[0].Tool})" : "";
        }
        lines.Add($"{today.Turns} commands, {today.Failures} failed{failNote}");
        lines.Add($"Avg response {today.AvgTotalMs / 1000:0.0}s{LatencyTrend(today.AvgTotalMs, yest.AvgTotalMs)}");
        lines.Add($"Spend ${spendToday:0.####} today");
        if (today.WakeFires > 0) lines.Add($"Wake word fired {today.WakeFires}× ({today.WakeFalsePositives} false)");

        var say = $"{today.Turns} commands today" +
                  (today.Failures > 0 ? $", {today.Failures} failed{failNote}" : ", all clean") +
                  $"; about {today.AvgTotalMs / 1000:0.0}s each, ${spendToday:0.##} spent.";
        return (new BriefingSection("MARVIN", lines), say);
    }

    private static string LatencyTrend(double today, double yesterday)
    {
        if (yesterday <= 0 || today <= 0) return "";
        var pct = (today - yesterday) / yesterday;
        if (pct >= 0.25) return $" (up from {yesterday / 1000:0.0}s)";
        if (pct <= -0.25) return $" (down from {yesterday / 1000:0.0}s)";
        return "";
    }

    // ---- 3. FocusLens ----
    private (BriefingSection, string Say) FocusSection()
    {
        if (!focus.DatabaseExists)
            return (new BriefingSection("FOCUS", ["FocusLens not set up on this PC."]), "");

        var today = focus.Day(DateOnly.FromDateTime(DateTime.Now));
        if (today is null)
            return (new BriefingSection("FOCUS", ["No FocusLens summary logged yet today."]),
                "FocusLens hasn't logged today yet.");

        var y = focus.Day(DateOnly.FromDateTime(DateTime.Now).AddDays(-1));
        string H(int s) => s >= 3600 ? $"{s / 3600.0:0.0}h" : $"{s / 60}m";
        var trend = y is null ? "" :
            today.FocusScore > y.FocusScore ? $" (up from {y.FocusScore})" :
            today.FocusScore < y.FocusScore ? $" (down from {y.FocusScore})" : "";

        var lines = new List<string>
        {
            $"Focus score {today.FocusScore}{trend}",
            $"Productive {H(today.ProductiveSeconds)} · distracting {H(today.DistractingSeconds)}",
            $"{today.SwitchCount} app switches · {today.DeepWorkBlocks} deep-work blocks",
        };
        var say = $"Focus score {today.FocusScore}{trend}, {H(today.ProductiveSeconds)} productive.";
        return (new BriefingSection("FOCUS", lines), say);
    }
}
