using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.Core.Memory;

public sealed class RememberAliasTool(MemoryStore memory) : ITool
{
    public string Name => "remember_alias";
    public string Description =>
        "Permanently remember that a word or phrase the user uses refers to something specific. " +
        "Call this when the user says things like 'remember that the tracker means Clean Aim Tracker'. " +
        "Only call when explicitly asked to remember — never infer.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            term = new { type = "string", description = "What the user says, e.g. 'the tracker'" },
            meaning = new { type = "string", description = "What it refers to, e.g. 'Clean Aim Tracker'" },
        },
        required = new[] { "term", "meaning" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var term = input.GetProperty("term").GetString()!;
        var meaning = input.GetProperty("meaning").GetString()!;
        memory.SetAlias(term, meaning);
        return Task.FromResult($"Remembered: '{term}' means '{meaning}'.");
    }
}

public sealed class RememberPreferenceTool(MemoryStore memory) : ITool
{
    public string Name => "remember_preference";
    public string Description =>
        "Permanently remember a DURABLE fact or preference about Zach or his life — his people (Anna, Jay, " +
        "Tanner…), places, habits, likes/dislikes, recurring details, standing decisions. Call it whenever he " +
        "states something lasting, EVEN WITHOUT him saying 'remember' (e.g. 'Jay's school starts at 6:30', 'the " +
        "shop wifi is bluefox42', 'I hate mornings'). Do NOT save transient/one-off stuff (today's mood, a " +
        "single event — that's the schedule/reminders), and don't re-save something already known. Use a short, " +
        "stable key so it can be updated later.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            key = new { type = "string", description = "Short preference key, e.g. 'night volume'" },
            value = new { type = "string", description = "The preference, e.g. '25%'" },
        },
        required = new[] { "key", "value" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var key = input.GetProperty("key").GetString()!;
        var value = input.GetProperty("value").GetString()!;
        memory.SetPreference(key, value);
        return Task.FromResult($"Remembered: {key} = {value}.");
    }
}

public sealed class SaveRoutineTool(MemoryStore memory) : ITool
{
    public string Name => "save_routine";
    public string Description =>
        "Save a named multi-step routine the user can later trigger by name for free. Call when the user " +
        "defines one, e.g. \"when I say 'dev session': open visual studio, open spotify, mute\". " +
        "Steps are plain command utterances exactly as the user would type/say them " +
        "(e.g. 'open visual studio', 'volume to 25', 'mute') — they re-run through the local command router.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            name = new { type = "string", description = "Trigger name, e.g. 'dev session'" },
            steps = new
            {
                type = "array",
                items = new { type = "string" },
                description = "Ordered command utterances",
            },
        },
        required = new[] { "name", "steps" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var name = input.GetProperty("name").GetString()!;
        var steps = input.GetProperty("steps").EnumerateArray()
            .Select(s => s.GetString() ?? "")
            .Where(s => s.Length > 0)
            .ToList();
        if (steps.Count == 0) return Task.FromResult("A routine needs at least one step.");
        memory.SaveRoutine(name, steps);
        return Task.FromResult($"Routine '{name}' saved with {steps.Count} steps. Saying '{name}' now runs it instantly.");
    }
}

public sealed class RecallTool(MemoryStore memory) : ITool
{
    public string Name => "recall";
    public string Description =>
        "Search long-term memory: aliases, preferences, routines, and the log of past tool actions. " +
        "Call this when the user references something from earlier ('what did I ask you to remember about X') " +
        "or when a term isn't in your context.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            query = new { type = "string", description = "Search term" },
        },
        required = new[] { "query" },
    };

    public Task<string> ExecuteAsync(JsonElement input) =>
        Task.FromResult(memory.Recall(input.GetProperty("query").GetString() ?? ""));
}

public sealed class RecentActionsTool(MemoryStore memory) : ITool
{
    public string Name => "recent_actions";
    public string Description =>
        "List the most recent things you did (apps launched, closed, etc.) newest-first. " +
        "Call this for 'what did I just close', 'reopen what I just closed', 'close what I opened earlier' — " +
        "read the log, then act with launch_app / close_app on the relevant entry.";
    public object InputSchema => new
    {
        type = "object",
        properties = new { count = new { type = "integer", description = "How many recent actions (default 10)" } },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var count = input.TryGetProperty("count", out var c) ? Math.Clamp(c.GetInt32(), 1, 50) : 10;
        var actions = memory.RecentActions(count);
        if (actions.Count == 0) return Task.FromResult("No recent actions logged.");
        var lines = actions.Select(a => $"{a.Ts}: {a.Tool}({a.Input}) {(a.Ok ? "ok" : "FAILED")}");
        return Task.FromResult(string.Join("\n", lines));
    }
}

public sealed class SaveStartupRoutineTool(StartupLearner learner) : ITool
{
    public string Name => "save_startup_routine";
    public string Description =>
        "Call ONLY when the user agrees to an offer you made about their startup routine — either to SAVE " +
        "their observed startup cluster as a new 'startup' routine, OR to ADD a newly-habitual app you " +
        "offered to add to the existing routine. Writes/updates the editable 'startup' routine. Never unprompted.";
    public object InputSchema => new { type = "object", properties = new { } };
    public Task<string> ExecuteAsync(JsonElement input) => Task.FromResult(learner.Accept());
}

public sealed class DismissStartupRoutineTool(StartupLearner learner) : ITool
{
    public string Name => "dismiss_startup_routine";
    public string Description =>
        "Call when the user declines the offered startup routine. Goes quiet about it for a while.";
    public object InputSchema => new { type = "object", properties = new { } };
    public Task<string> ExecuteAsync(JsonElement input) => Task.FromResult(learner.Decline());
}

public sealed class ForgetTool(MemoryStore memory) : ITool
{
    public string Name => "forget";
    public string Description =>
        "Permanently delete a remembered alias, preference, or routine by name. " +
        "Call when the user says 'forget X' or 'delete the X routine'.";
    public object InputSchema => new
    {
        type = "object",
        properties = new { term = new { type = "string", description = "The alias/preference/routine name to remove" } },
        required = new[] { "term" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var term = input.GetProperty("term").GetString() ?? "";
        var removed = memory.Forget(term);
        return Task.FromResult(removed.Count == 0
            ? $"Nothing called '{term}' in memory."
            : $"Forgot {string.Join(", ", removed)}.");
    }
}
