using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.Core.FocusLens;

/// <summary>
/// TASK-FL1: answers "how productive/focused was I today?" from FocusLens's own data — today's
/// rollup with a vs-yesterday comparison (the comparison is what makes it feel insightful).
/// Read-only — it reports ON FocusLens, never touches it.
/// </summary>
public sealed class FocusLensReportTool(FocusLensReader reader) : ITool
{
    public string Name => "focuslens_report";
    public string Description =>
        "Report Zach's focus/productivity for TODAY from FocusLens (his PC-activity tracker): focus score, " +
        "productive/distracting/neutral time, app switches, deep-work blocks — with a comparison to yesterday. " +
        "Use for 'how productive was I today?', 'how focused was I?', 'what's my focus score?'. Read-only.";
    public object InputSchema => new { type = "object", properties = new { } };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        if (!reader.DatabaseExists)
            return Task.FromResult("FocusLens isn't set up on this PC yet — there's no activity database to read.");

        var today = reader.Day(DateOnly.FromDateTime(DateTime.Now));
        if (today is null)
            return Task.FromResult("No FocusLens data for today yet — it hasn't written a summary.");

        var yesterday = reader.Day(DateOnly.FromDateTime(DateTime.Now).AddDays(-1));
        return Task.FromResult(Narrate(today, yesterday));
    }

    /// <summary>Spoken-friendly line; the structured FocusDay is available for the cockpit card.</summary>
    internal static string Narrate(FocusDay t, FocusDay? y)
    {
        static string H(int seconds) => seconds >= 3600 ? $"{seconds / 3600.0:0.0}h" : $"{seconds / 60}m";

        var trend = y is null ? "" :
            t.FocusScore > y.FocusScore ? $", up from {y.FocusScore} yesterday" :
            t.FocusScore < y.FocusScore ? $", down from {y.FocusScore} yesterday" :
            ", same as yesterday";

        var deep = t.DeepWorkBlocks > 0 ? $", {t.DeepWorkBlocks} deep-work block{(t.DeepWorkBlocks == 1 ? "" : "s")}" : "";
        return $"Focus score {t.FocusScore}{trend}. " +
               $"Productive {H(t.ProductiveSeconds)}, distracting {H(t.DistractingSeconds)} " +
               $"of {H(t.TotalSeconds)} tracked — {t.SwitchCount} app switches{deep}.";
    }
}
