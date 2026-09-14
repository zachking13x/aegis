using System.Text.Json;
using Aegis.Core.Routing;

namespace Aegis.Core.Tools;

/// <summary>
/// TASK-MODE1/2: one tool for context modes. enter/exit/show/list/define/add_step. Modes are routines,
/// so "work mode" also fires instantly from the router; this is the brain path for natural phrasing
/// ("switch to work mode", "what's in my school mode?", "school mode should also open Brightspace").
/// HARD boundary: a school mode OPENS the SNHU portal; it never enters credentials or logs in.
/// </summary>
public sealed class ManageModesTool : ITool
{
    private readonly ModeManager _modes;
    public ManageModesTool(ModeManager modes) => _modes = modes;

    public string Name => "manage_modes";
    public string Description =>
        "Manage context modes (school/work/gaming, extensible). action: 'enter' (run a mode), 'exit' " +
        "(run its restore steps, e.g. 'done gaming'), 'show' (what a mode does), 'list', 'define' (set a " +
        "mode's steps from scratch), 'add_step' (append one step). Steps are plain commands like 'open " +
        "https://…', 'do not disturb on', 'overlay off', 'launch steam'. For a mode's exit/restore actions " +
        "set exit=true. Note: a school mode OPENS the SNHU page — it must NOT enter credentials or log in.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new { type = "string", @enum = new[] { "enter", "exit", "show", "list", "define", "add_step" } },
            name = new { type = "string", description = "Mode name, e.g. 'school', 'work', 'gaming'" },
            steps = new { type = "array", items = new { type = "string" }, description = "For 'define': the full step list" },
            step = new { type = "string", description = "For 'add_step': the one step to append" },
            exit = new { type = "boolean", description = "Target the mode's exit/restore routine instead of its enter steps" },
        },
        required = new[] { "action" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var action = input.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "";
        var name = input.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
        var isExit = input.TryGetProperty("exit", out var e) && e.ValueKind == JsonValueKind.True;

        switch (action)
        {
            case "list":
                return Task.FromResult(_modes.List());
            case "enter":
                return Need(name) ?? Task.FromResult(_modes.Enter(name));
            case "exit":
                return Need(name) ?? Task.FromResult(_modes.Exit(name));
            case "show":
                return Need(name) ?? Task.FromResult(_modes.Show(name));
            case "define":
                if (Need(name) is { } d) return d;
                var steps = input.TryGetProperty("steps", out var s) && s.ValueKind == JsonValueKind.Array
                    ? s.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
                    : new List<string>();
                return steps.Count == 0
                    ? Task.FromResult("What should that mode do? Give me the steps.")
                    : Task.FromResult(_modes.Define(name, steps, isExit));
            case "add_step":
                if (Need(name) is { } a2) return a2;
                var step = input.TryGetProperty("step", out var st) ? st.GetString() ?? "" : "";
                return string.IsNullOrWhiteSpace(step)
                    ? Task.FromResult("What step should I add?")
                    : Task.FromResult(_modes.AddStep(name, step, isExit));
            default:
                return Task.FromResult("Unknown mode action.");
        }
    }

    private static Task<string>? Need(string name) =>
        string.IsNullOrWhiteSpace(name) ? Task.FromResult("Which mode?") : null;
}
