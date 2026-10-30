using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aegis.Core.Tools;

namespace Aegis.Core.Routing;

/// <summary>
/// Layer 3 of the local brain: catch a small model's mistakes in CODE instead of hoping it doesn't make them.
///   • Validate — a call missing a required input, or using an action that doesn't exist (eval: manage_contacts
///     action "update"), is bounced back with the exact problem BEFORE the tool runs, so the model can retry.
///   • Fake completion — "Got it, I'll note that" with no tool call behind it (Sept 2026's worst habit) is caught
///     so the Brain can push the model to actually call the tool, once.
/// Claude never goes through this; its calls are already reliable.
/// </summary>
public static class LocalGuard
{
    private static readonly ConcurrentDictionary<string, JsonElement> Schemas = new(StringComparer.Ordinal);

    /// <summary>Null when the call is well-formed; otherwise a precise, model-readable correction.</summary>
    public static string? Validate(ITool tool, JsonElement input)
    {
        var schema = Schemas.GetOrAdd(tool.Name, _ => JsonSerializer.SerializeToElement(tool.InputSchema));
        if (input.ValueKind != JsonValueKind.Object)
            return $"{tool.Name} needs its arguments as a JSON object.";

        if (schema.TryGetProperty("required", out var req) && req.ValueKind == JsonValueKind.Array)
            foreach (var r in req.EnumerateArray())
            {
                var key = r.GetString()!;
                if (!input.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null ||
                    (v.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(v.GetString())))
                    return $"{tool.Name} is missing required '{key}'. Call it again with '{key}' filled in — or ask Zach if you truly don't know it.";
            }

        if (schema.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Object)
            foreach (var p in input.EnumerateObject())
            {
                if (!props.TryGetProperty(p.Name, out var spec) || !spec.TryGetProperty("enum", out var en) || en.ValueKind != JsonValueKind.Array)
                    continue;
                var allowed = en.EnumerateArray().Select(x => x.GetString() ?? "").ToList();
                var got = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.GetRawText();
                if (!allowed.Contains(got, StringComparer.Ordinal))
                    return $"{tool.Name}: '{p.Name}' can't be \"{got}\" — it must be one of: {string.Join(", ", allowed)}. Pick the right one and call again" +
                           (allowed.Contains(got, StringComparer.OrdinalIgnoreCase) ? " (exact lowercase)." : ", or use a different tool if none fits.");
            }
        return null;
    }

    // A reply claiming an action happened. Only meaningful when NO tool ran this turn.
    private static readonly Regex Claim = new(
        @"\b(added|done|opened|launched|saved|scheduled|set (it|a|the|your|for)|turned (it )?(on|off|up|down)|created|started|closed|sent|removed|updated|playing|noted|got it|i've|i have (added|set|saved|opened)|i'll (note|remember|remind|add|save|set|open)|on it|it's set|all set|is (now )?(on|off|enabled|disabled)|now (on|off|enabled|disabled))\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool ClaimsAction(string text) => Claim.IsMatch(text);

    /// <summary>Tools whose answer is ALWAYS "as of right now". A small model happily re-reads a previous answer from
    /// the conversation history instead (live 2026-10-26: "what's on my screen" recited the last description and never
    /// looked — Sept 2026 did the same with the grocery list). If the request plainly asks for one of these and the turn
    /// ran no tool, the Brain pushes it to call the tool.</summary>
    public static readonly IReadOnlySet<string> LiveDataTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "look_at_screen", "manage_list", "get_weather", "list_reminders", "timer_status", "get_system_stats",
        "disk_usage", "manage_schedule", "check_tasks", "browser_list_tabs", "web_search",
    };

    // "I don't have that information" with web_search in hand and no search run (live 2026-10-30, twice in a row).
    private static readonly Regex Ignorance = new(
        @"\b(i don'?t (have|know)|i do not (have|know)|no (information|info|data) (on|about)|i'?m not sure|i couldn'?t find|i can'?t (find|look|search|browse)|not able to (find|look|search|browse)|unable to (find|look|search|browse)|i don'?t have access|(is )?not on your (calendar|schedule))\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Questions about Zach himself ("what's my dog's name") are memory, not the web — never push those to a search.
    private static readonly Regex AboutHim = new(@"\b(my|mine|me|i)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>True when the model shrugged at an outside-world question it could have searched.</summary>
    public static bool ShouldHaveSearched(string utterance, string reply) =>
        Ignorance.IsMatch(reply) && !AboutHim.IsMatch(utterance);

    public const string SearchNudge =
        "Don't say you don't know — you can search. Call web_search for this now, then answer from what it returns " +
        "(name the site). Only if the results don't answer it, say so.";

    public static string StaleAnswerNudge(string tool) =>
        $"That needs CURRENT data — things change. Call {tool} now instead of answering from earlier in the " +
        "conversation, then answer from what it returns.";

    public const string FakeCompletionNudge =
        "You just told Zach it was handled, but NO tool ran this turn — so nothing actually happened. Call the right " +
        "tool now to really do it. If none of your tools can do it, say plainly that you can't yet.";
}
