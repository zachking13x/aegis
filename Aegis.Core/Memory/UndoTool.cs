using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.Core.Memory;

/// <summary>
/// "Undo that" / "never mind, take that back" / "wait, what did you just save?" — reverses the most recent
/// reversible change Marvin made to what it knows (a saved fact, a name shortcut, a routine, a schedule
/// event, or a list item), restoring the prior value if a save had overwritten one. Peeks with no action
/// arg so Marvin can say what it's about to undo before doing it.
/// </summary>
public sealed class UndoLastTool(MemoryStore memory) : ITool
{
    public string Name => "undo_last";
    public string Description =>
        "Undo the LAST change Marvin saved to memory — a remembered fact, a name shortcut, a routine, a " +
        "schedule event, or a list item. Use for 'undo that', 'never mind, take that back', 'undo the last " +
        "thing you saved', or 'that was wrong, revert it'. Restores the previous value if the save had " +
        "replaced one. With no arguments (or action='peek') it just reports what would be undone, without " +
        "changing anything.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new
            {
                type = "string",
                @enum = new[] { "undo", "peek" },
                description = "'undo' reverses the last saved change (default). 'peek' only reports what would be undone.",
            },
        },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var action = (input.TryGetProperty("action", out var a) ? a.GetString() : null)?.Trim().ToLowerInvariant() ?? "undo";

        if (action == "peek")
        {
            var next = memory.PeekUndo();
            return Task.FromResult(next is { } n
                ? $"The last change I can undo: I {n.Label} ({Ago(n.Ts)}). Say \"undo that\" and I'll revert it."
                : "There's nothing to undo — I haven't saved any changes I can reverse.");
        }

        var label = memory.UndoLast();
        return Task.FromResult(label is null
            ? "There's nothing to undo — I haven't saved any changes I can reverse."
            : $"Done — I undid that: {label}.");
    }

    private static string Ago(DateTime tsUtc)
    {
        var span = DateTime.UtcNow - tsUtc;
        if (span < TimeSpan.FromMinutes(1)) return "just now";
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes} min ago";
        if (span < TimeSpan.FromDays(1)) return $"{(int)span.TotalHours} h ago";
        return tsUtc.ToLocalTime().ToString("MMM d");
    }
}
