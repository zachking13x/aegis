using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.Core.Memory;

/// <summary>
/// Remember people and businesses — "remember my supplier Dana at Linen Co, she prefers email, invoices due
/// the 1st", "who's my dentist?", "what's Dana's email?". Local only. Saving an existing name merges the new
/// details in. No email/calendar sync — that's the deferred account work.
/// </summary>
public sealed class ContactTool(MemoryStore memory) : ITool
{
    public string Name => "manage_contacts";
    public string Description =>
        "Remember people/businesses and recall them (local only). action: 'save' (name + any of role, " +
        "contact [phone/email/handle], dates [important dates as text], notes — saving an existing name " +
        "merges, never duplicates); 'find' (by name/role/notes — 'who's my dentist', 'what's Dana's number'); " +
        "'list' (everyone); 'remove' (by name). Save proactively when Zach introduces someone he'll refer to " +
        "again. Does NOT read email or sync an address book.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new { type = "string", @enum = new[] { "save", "find", "list", "remove" } },
            name = new { type = "string", description = "Person or business name (required for save/remove)." },
            role = new { type = "string", description = "Who they are — 'dentist', 'linen supplier', 'landlord'." },
            contact = new { type = "string", description = "Preferred contact method — phone/email/handle." },
            dates = new { type = "string", description = "Important dates as text — 'birthday Mar 4; invoices due 1st'." },
            notes = new { type = "string", description = "Anything else worth remembering." },
            query = new { type = "string", description = "For 'find': name/role/keyword to search." },
        },
        required = new[] { "action" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        string Get(string p) => (input.TryGetProperty(p, out var v) ? v.GetString() : null)?.Trim() ?? "";
        var action = Get("action").ToLowerInvariant();

        switch (action)
        {
            case "save":
            {
                var name = Get("name");
                if (name.Length == 0) return Task.FromResult("Who should I remember? I need a name.");
                memory.SaveContact(name, Get("role"), Get("contact"), Get("dates"), Get("notes"));
                return Task.FromResult($"Got it — I'll remember {name}.");
            }

            case "find":
            {
                var q = Get("query");
                if (q.Length == 0) q = Get("name");
                var hits = memory.FindContacts(q);
                if (hits.Count == 0) return Task.FromResult($"I don't have anyone matching \"{q}\".");
                return Task.FromResult(string.Join("\n", hits.Select(Format)));
            }

            case "list":
            {
                var all = memory.AllContacts();
                if (all.Count == 0) return Task.FromResult("I'm not remembering any contacts yet.");
                return Task.FromResult(string.Join("\n", all.Select(Format)));
            }

            case "remove":
            {
                var name = Get("name");
                if (name.Length == 0) return Task.FromResult("Which contact? Give me the name.");
                var removed = memory.RemoveContacts(name);
                return Task.FromResult(removed.Count == 0
                    ? $"I don't have a contact named like \"{name}\"."
                    : $"Removed: {string.Join(", ", removed)}.");
            }

            default:
                return Task.FromResult("I can save, find, list, or remove contacts.");
        }
    }

    private static string Format(MemoryStore.Contact c)
    {
        var parts = new List<string> { c.Name };
        if (c.Role.Length > 0) parts.Add($"({c.Role})");
        var line = string.Join(" ", parts);
        var detail = new List<string>();
        if (c.ContactMethod.Length > 0) detail.Add(c.ContactMethod);
        if (c.Dates.Length > 0) detail.Add(c.Dates);
        if (c.Notes.Length > 0) detail.Add(c.Notes);
        return detail.Count > 0 ? $"{line} — {string.Join("; ", detail)}" : line;
    }
}
