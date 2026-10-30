using System.Text;
using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.Core.Memory;

/// <summary>
/// The "teach itself" loop for things Marvin CAN'T do yet: log the gap → (on Zach's yes) draft a fix plan from the
/// real code → Zach approves → build it with the gated edit_file + code build/test tools → mark built. This tool
/// only records; it changes no code itself, so the security boundary stays where it was (every edit is gated).
/// </summary>
public sealed class CapabilityGapTool(MemoryStore memory) : ITool
{
    public string Name => "capability_gap";
    public string Description =>
        "Track features you're missing. action 'log': call it EVERY time you have to tell Zach you can't do " +
        "something because you lack a tool/feature (NOT for policy refusals, missing info, or a device being " +
        "offline) — give 'capability' (short name of the missing feature, e.g. 'auto-add holidays to calendar') " +
        "and 'request' (what he asked). 'propose': after he says yes to drafting a fix, use the code tool " +
        "(overview + search on project 'aegis') to read the real code, then save 'plan' for gap 'id' — which " +
        "files, what change, what tests; short. 'list': open gaps. 'show': one gap + its plan. 'resolve': set " +
        "'status' built|dismissed. Building happens ONLY after Zach approves the plan, via edit_file + code " +
        "build/test (each gated); new code takes effect after Marvin restarts.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new { type = "string", @enum = new[] { "log", "propose", "list", "show", "resolve" } },
            capability = new { type = "string", description = "For 'log': short name of the missing feature" },
            request = new { type = "string", description = "For 'log': what Zach asked for, in his words" },
            id = new { type = "integer", description = "For 'propose'/'show'/'resolve': the gap id" },
            plan = new { type = "string", description = "For 'propose': files to change, the change, tests to add" },
            status = new { type = "string", @enum = new[] { "built", "dismissed" } },
        },
        required = new[] { "action" },
    };

    public Task<string> ExecuteAsync(JsonElement input) => Task.FromResult(Run(input));

    private string Run(JsonElement input)
    {
        string Str(string k) => input.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
        long? Id() => input.TryGetProperty("id", out var v) && v.TryGetInt64(out var n) ? n : null;

        switch (Str("action"))
        {
            case "log":
            {
                var cap = Str("capability");
                if (cap.Length == 0) return "Name the missing capability.";
                var (id, isNew) = memory.RecordGap(cap, Str("request"));
                var asks = memory.GetGap(id)?.Asks ?? 1;
                // Tell the model what to SAY next, so the offer actually reaches Zach.
                return (isNew ? $"Logged gap #{id}: {cap}." : $"Gap #{id} ({cap}) — he's now asked {asks} times.") +
                       " Tell him you can't do it yet, that you've noted it, and offer to draft how you'd add it.";
            }
            case "propose":
            {
                if (Id() is not { } id) return "Which gap id?";
                var plan = Str("plan");
                if (plan.Length == 0) return "Give the plan: files, change, tests.";
                return memory.ProposeGapFix(id, plan)
                    ? $"Plan saved for gap #{id}. Read him the plan in a few sentences and ask whether to build it."
                    : $"No gap #{id}.";
            }
            case "list":
            {
                var gaps = memory.GetGaps();
                if (gaps.Count == 0) return "No open capability gaps.";
                var sb = new StringBuilder("Open gaps:");
                foreach (var g in gaps)
                    sb.Append($"\n#{g.Id} {g.Capability} — asked {g.Asks}x, {g.Status}");
                return sb.ToString();
            }
            case "show":
            {
                if (Id() is not { } id || memory.GetGap(id) is not { } g) return "No such gap.";
                return $"#{g.Id} {g.Capability} ({g.Status}, asked {g.Asks}x). Last ask: \"{g.Request}\"." +
                       (g.Proposal.Length > 0 ? $"\nPlan: {g.Proposal}" : "\nNo plan drafted yet.");
            }
            case "resolve":
            {
                if (Id() is not { } id) return "Which gap id?";
                var status = Str("status");
                return status is "built" or "dismissed" && memory.SetGapStatus(id, status)
                    ? $"Gap #{id} marked {status}." + (status == "built" ? " Remind him it goes live after a restart." : "")
                    : "Status must be built or dismissed, for an existing gap.";
            }
            default:
                return "Unknown action — log, propose, list, show, or resolve.";
        }
    }
}
