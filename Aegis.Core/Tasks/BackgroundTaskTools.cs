using System.Text;
using System.Text.Json;
using Aegis.Core.Memory;
using Aegis.Core.Tools;

namespace Aegis.Core.Tasks;

/// <summary>
/// Hand a slow job to the background worker instead of making the user wait, then get notified when it's done.
/// </summary>
public sealed class RunInBackgroundTool(BackgroundTaskService tasks) : ITool
{
    public string Name => "run_in_background";

    public string Description =>
        "Hand a slow or long-running job to a background worker and get the user notified when it's done, " +
        "instead of making them wait through it now. Use for 'research X and tell me when you're done', 'keep " +
        "working on Y in the background', 'draft Z and let me know', or anything that will clearly take a while. " +
        "Pass a clear, COMPLETE 'goal' describing the whole task — the background worker carries it out " +
        "end-to-end on its own. Do NOT also do the work yourself; just start it and briefly tell the user " +
        "you'll let them know when it's ready. Note: unattended work can't get a confirmation tap, so use this " +
        "for research / drafting / monitoring, not for actions that need approval (send, delete, buy, etc.).";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            goal = new { type = "string", description = "The full task for the background worker to carry out end-to-end, phrased as a self-contained instruction." },
        },
        required = new[] { "goal" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var goal = input.TryGetProperty("goal", out var g) ? g.GetString()?.Trim() ?? "" : "";
        if (goal.Length == 0) return Task.FromResult("Tell me what to work on and I'll take it in the background.");
        var id = tasks.Start(goal);
        return Task.FromResult(id == 0
            ? "I couldn't start that one."
            : "On it — I'll keep working in the background and let you know the moment it's done.");
    }
}

/// <summary>Read-only: check what background jobs are running and what recently finished (with results).</summary>
public sealed class CheckTasksTool(MemoryStore memory) : ITool
{
    public string Name => "check_tasks";

    public string Description =>
        "Check on background jobs Marvin is running — what's still working and what recently finished, WITH " +
        "their results. Use when the user asks 'what are you working on', 'any updates', 'is it done yet', or " +
        "'what did that research find'.";

    public object InputSchema => new { type = "object", properties = new { } };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var running = memory.RunningJobs();
        var recent = memory.RecentJobs(6);
        if (running.Count == 0 && recent.Count == 0)
            return Task.FromResult("No background jobs — nothing running or recently finished.");

        var sb = new StringBuilder();
        if (running.Count > 0)
        {
            sb.AppendLine("Still working on:");
            foreach (var j in running) sb.AppendLine($"- {j.Goal}");
        }
        var done = recent.Where(j => j.Status != "running").ToList();
        if (done.Count > 0)
        {
            if (sb.Length > 0) sb.AppendLine();
            sb.AppendLine("Recently finished:");
            foreach (var j in done) sb.AppendLine($"- [{j.Status}] {j.Goal}: {j.Result}");
        }
        return Task.FromResult(sb.ToString().TrimEnd());
    }
}
