using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.Core.Memory;

/// <summary>Search the long conversation archive — reaches back beyond the recent turns already in context,
/// so Marvin can recall something discussed days or weeks ago.</summary>
public sealed class RecallConversationTool(ConversationStore conversation) : ITool
{
    public string Name => "recall_conversation";
    public string Description =>
        "Search PAST conversations with Zach for something discussed earlier — even days or weeks ago, beyond " +
        "what's still in the current chat. Use when he refers back: 'what did I say about the band schedule?', " +
        "'remind me what we decided about X', 'you mentioned Y before', 'didn't I tell you about Z?'. Returns " +
        "the matching lines from your history.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            query = new { type = "string", description = "What to look for, e.g. 'band schedule', 'wifi password', 'dentist'" },
        },
        required = new[] { "query" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var query = (input.TryGetProperty("query", out var q) ? q.GetString() : null)?.Trim() ?? "";
        if (query.Length == 0) return Task.FromResult("What should I search our past conversations for?");

        var hits = conversation.Search(query, 8);
        if (hits.Count == 0)
            return Task.FromResult($"I couldn't find anything about \"{query}\" in our past conversations.");

        var lines = hits.Select(h => $"{(h.Role == "user" ? "You" : "Marvin")}: {h.Text}");
        return Task.FromResult("From earlier conversations:\n" + string.Join("\n", lines));
    }
}
