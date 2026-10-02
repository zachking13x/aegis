using System.Text;
using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.Core.Memory;

/// <summary>
/// LEARNING BACKBONE — procedural memory. After Marvin works out HOW to do something reusable (a multi-step
/// procedure, a solution it had to figure out), it saves that as a "skill" so next time it recalls the
/// approach instead of re-deriving it cold. remember_skill records/refines a skill; recall_skill looks one
/// up before tackling a task. Skills are the model's own know-how — distinct from routines (router command
/// sequences) and from remembered facts/preferences.
/// </summary>
public sealed class RememberSkillTool(MemoryStore memory) : ITool
{
    public string Name => "remember_skill";
    public string Description =>
        "Record HOW you accomplished something reusable, so you can recall and adapt it next time instead of " +
        "figuring it out from scratch. Use this after you work out a real procedure or solution worth keeping " +
        "(e.g. 'how to open and build the Aegis solution', 'the steps to add a new tool', 'how Zach likes his " +
        "schedule read back'). Saving the same 'name' REFINES that skill. Keep 'steps' concrete and ordered — " +
        "written so future-you can follow it. Don't save one-off trivia (that's a note) or a fact/preference " +
        "(that's remember_preference). name: short skill name. keywords: words that should trigger recall. " +
        "steps: the actual procedure/approach. tags: optional comma-separated.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            name = new { type = "string", description = "Short skill name, e.g. 'build the Aegis solution'." },
            keywords = new { type = "string", description = "Words/phrases that should bring this skill to mind later." },
            steps = new { type = "string", description = "The procedure or approach, concrete and ordered." },
            tags = new { type = "string", description = "Optional comma-separated tags." },
        },
        required = new[] { "name", "steps" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        string Get(string p) => (input.TryGetProperty(p, out var v) ? v.GetString() : null)?.Trim() ?? "";
        var name = Get("name");
        var steps = Get("steps");
        if (name.Length == 0) return Task.FromResult("What should I call this skill?");
        if (steps.Length == 0) return Task.FromResult("Give me the steps so I can actually reuse it.");
        var existed = memory.GetSkill(name) is not null;
        memory.SaveSkill(name, Get("keywords"), steps, Get("tags"));
        return Task.FromResult(existed ? $"Refined the skill \"{name}\"." : $"Learned that: \"{name}\".");
    }
}

/// <summary>Recall a saved procedural skill before doing a task Marvin may have done before.</summary>
public sealed class RecallSkillTool(MemoryStore memory) : ITool
{
    public string Name => "recall_skill";
    public string Description =>
        "Look up a procedural skill you saved earlier — BEFORE tackling a task, to check whether you already " +
        "worked out how to do it. Returns matching skills (name + steps), most-proven first, or nothing if you " +
        "haven't learned one. Use the task description as the query. If a skill fits, follow/adapt its steps " +
        "(and it's marked as used so proven skills rank higher). query: what you're about to do.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            query = new { type = "string", description = "What you're about to do — matched against saved skills." },
        },
        required = new[] { "query" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var query = (input.TryGetProperty("query", out var v) ? v.GetString() : null)?.Trim() ?? "";
        var hits = memory.FindSkills(query, 4);
        if (hits.Count == 0)
            return Task.FromResult("No saved skill matches that — you're working it out fresh (remember_skill it when you're done).");
        // Recall counts as use for the top match, so skills that keep proving useful rank first.
        memory.MarkSkillUsed(hits[0].Name);
        var sb = new StringBuilder();
        foreach (var s in hits)
        {
            sb.AppendLine($"SKILL: {s.Name}  (used {s.Uses}×)");
            sb.AppendLine(s.Steps);
            if (s.Tags.Length > 0) sb.AppendLine($"tags: {s.Tags}");
            sb.AppendLine();
        }
        return Task.FromResult(sb.ToString().TrimEnd());
    }
}
