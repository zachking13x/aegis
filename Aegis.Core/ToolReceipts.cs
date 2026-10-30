using System.Text.Json;

namespace Aegis.Core;

/// <summary>A short, human "what just happened" card for a tool call that CHANGED something.</summary>
public sealed record ToolReceipt(string Area, string Verb, string? Detail, bool Failed);

/// <summary>
/// Turns a tool call into a receipt for the chat, or null when it only READ something. Reads (weather,
/// recall, "what's on my list") would bury the one card that matters — the calendar entry it actually wrote.
/// Failures always get a receipt: a quietly failed action is exactly what the user needs to see.
/// </summary>
public static class ToolReceipts
{
    // tool → (area, verb when it has no action argument)
    private static readonly Dictionary<string, (string Area, string Verb)> Tools = new()
    {
        ["manage_schedule"] = ("CALENDAR", "UPDATED"),
        ["manage_list"] = ("LIST", "UPDATED"),
        ["manage_notes"] = ("NOTES", "UPDATED"),
        ["manage_contacts"] = ("CONTACTS", "UPDATED"),
        ["manage_modes"] = ("MODES", "UPDATED"),
        ["set_reminder"] = ("REMINDER", "SET"),
        ["cancel_reminder"] = ("REMINDER", "CANCELLED"),
        ["set_timer"] = ("TIMER", "SET"),
        ["cancel_timer"] = ("TIMER", "CANCELLED"),
        ["write_file"] = ("FILE", "WRITTEN"),
        ["edit_file"] = ("FILE", "EDITED"),
        ["delete_file"] = ("FILE", "DELETED"),
        ["write_document"] = ("DOCUMENT", "CREATED"),
        ["launch_app"] = ("APP", "OPENED"),
        ["close_app"] = ("APP", "CLOSED"),
        ["install_app"] = ("APP", "INSTALLED"),
        ["uninstall_app"] = ("APP", "UNINSTALLED"),
        ["open_url"] = ("BROWSER", "OPENED"),
        ["web_search"] = ("WEB", "SEARCHED"),
        ["move_window"] = ("WINDOW", "MOVED"),
        ["snap_window"] = ("WINDOW", "SNAPPED"),
        ["set_volume"] = ("VOLUME", "SET"),
        ["media_control"] = ("MEDIA", "CONTROLLED"),
        ["control_tv"] = ("TV", "CONTROLLED"),
        ["power_action"] = ("POWER", "REQUESTED"),
        ["notify_phone"] = ("PHONE", "NOTIFIED"),
        ["announce"] = ("INTERCOM", "ANNOUNCED"),
        ["remember_preference"] = ("MEMORY", "SAVED"),
        ["remember_alias"] = ("MEMORY", "SAVED"),
        ["remember_skill"] = ("SKILL", "LEARNED"),
        ["forget"] = ("MEMORY", "FORGOTTEN"),
        ["record_correction"] = ("MEMORY", "CORRECTED"),
        ["capability_gap"] = ("FEATURE REQUEST", "LOGGED"),
        ["track_habit"] = ("HABITS", "LOGGED"),
        ["track_finances"] = ("FINANCES", "LOGGED"),
        ["save_routine"] = ("ROUTINE", "SAVED"),
        ["save_startup_routine"] = ("ROUTINE", "SAVED"),
        ["backup_data"] = ("BACKUP", "CREATED"),
        ["undo_last"] = ("LAST CHANGE", "UNDONE"),
        ["enter_game_mode"] = ("GAME MODE", "ON"),
        ["enter_stream_mode"] = ("STREAM MODE", "ON"),
        ["run_in_background"] = ("BACKGROUND TASK", "STARTED"),
        ["start_screen_task"] = ("SCREEN TASK", "STARTED"),
    };

    // action arguments that only look things up
    private static readonly HashSet<string> ReadActions = new(StringComparer.OrdinalIgnoreCase)
        { "read", "week", "next", "show", "lists", "find", "list", "status", "get", "search" };

    private static readonly Dictionary<string, string> ActionVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["add"] = "ADDED", ["save"] = "SAVED", ["update"] = "UPDATED", ["edit"] = "UPDATED",
        ["remove"] = "REMOVED", ["delete"] = "REMOVED", ["clear"] = "CLEARED",
        ["propose"] = "PLAN DRAFTED", ["resolve"] = "CLOSED",
    };

    // the argument most likely to name WHAT was changed, in preference order
    private static readonly string[] DetailKeys =
        { "description", "item", "title", "text", "name", "app", "path", "url", "message", "label", "capability" };

    public static ToolReceipt? Describe(string tool, JsonElement input, bool isError)
    {
        if (!Tools.TryGetValue(tool, out var t)) return null;

        var action = Str(input, "action");
        if (action is not null && ReadActions.Contains(action) && !isError) return null;

        var verb = isError ? "FAILED"
            : action is not null && ActionVerbs.TryGetValue(action, out var v) ? v
            : t.Verb;
        return new ToolReceipt(t.Area, verb, Detail(input), isError);
    }

    private static string? Detail(JsonElement input)
    {
        foreach (var key in DetailKeys)
            if (Str(input, key) is { Length: > 0 } s)
                return s.Length > 90 ? s[..87].TrimEnd() + "…" : s;
        return null;
    }

    private static string? Str(JsonElement input, string key) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()?.Trim()
            : null;
}
