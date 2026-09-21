using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.Core.Memory;

/// <summary>
/// TASK-LIFE2: named lists by voice — grocery, to-do, or any custom list. One tool with an action so
/// the brain has a single obvious capability for "add milk to my grocery list", "what's on my to-do?",
/// "remove milk", "clear my list". Stored locally in the memory DB; persists across restarts and days.
/// </summary>
public sealed class ListsTool(MemoryStore memory, Action? showLists = null) : ITool
{
    public string Name => "manage_list";
    public string Description =>
        "Manage Zach's named lists (grocery, to-do, or any custom list). Use for 'add milk to my grocery list', " +
        "'add finish the CAT build to my to-do list', 'what's on my grocery list?', 'remove milk', 'clear my " +
        "to-do list', 'what lists do I have?'. To OPEN/SHOW/PULL UP a list on screen ('open my grocery list', " +
        "'show me my list'), use action 'show' — it reads the list AND pops the list panel up. Actions: 'add' " +
        "(needs list+item), 'remove' (needs list+item), 'read' (needs list — answer only), 'show' (needs list — " +
        "read it AND open it on screen), 'clear' (needs list), 'lists' (no args — names all lists). The lists " +
        "live IN this app (not files) — 'open my list' means action 'show', never find_file/open_url. Default " +
        "the list name to 'grocery' or 'to-do' from context. Persists locally across restarts.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new { type = "string", @enum = new[] { "add", "remove", "read", "show", "clear", "lists" },
                           description = "What to do. 'show' = read a list AND open it on screen (for 'open/show my list')." },
            list = new { type = "string", description = "List name, e.g. 'grocery', 'to-do'. Required for all but 'lists'." },
            item = new { type = "string", description = "The item text. Required for 'add' and 'remove'." },
        },
        required = new[] { "action" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var action = (input.TryGetProperty("action", out var a) ? a.GetString() : null)?.Trim().ToLowerInvariant() ?? "";
        var list = (input.TryGetProperty("list", out var l) ? l.GetString() : null)?.Trim() ?? "";
        var item = (input.TryGetProperty("item", out var i) ? i.GetString() : null)?.Trim() ?? "";

        switch (action)
        {
            case "lists":
                var names = memory.GetListNames();
                showLists?.Invoke(); // surface the lists panel on screen
                return Task.FromResult(names.Count == 0
                    ? "You don't have any lists yet. Say something like \"add milk to my grocery list\"."
                    : $"Your lists: {string.Join(", ", names)}.");

            case "add":
                if (list.Length == 0 || item.Length == 0) return Task.FromResult("What item, and on which list?");
                var added = memory.AddListItem(list, item);
                return Task.FromResult(added
                    ? $"Added \"{item}\" to your {list} list."
                    : $"\"{item}\" is already on your {list} list.");

            case "remove":
                if (list.Length == 0 || item.Length == 0) return Task.FromResult("What item should I remove, and from which list?");
                var removed = memory.RemoveListItem(list, item);
                return Task.FromResult(removed.Count == 0
                    ? $"I didn't find \"{item}\" on your {list} list."
                    : $"Removed {string.Join(", ", removed.Select(r => $"\"{r}\""))} from your {list} list.");

            case "read":
            case "show":
                if (list.Length == 0) return Task.FromResult("Which list?");
                var items = memory.GetList(list);
                // Any read/show pops the list panel (KNOWS tab) up on screen — the lists live in the app, not
                // as files, so this is what "open it" means. Popping on read too (not just show) makes it
                // robust to the local model picking either action.
                showLists?.Invoke();
                return Task.FromResult(items.Count == 0
                    ? $"Your {list} list is empty (opened it on screen)."
                    : $"Your {list} list ({items.Count}): {string.Join(", ", items)}. (Opened it on screen.)");

            case "clear":
                if (list.Length == 0) return Task.FromResult("Which list should I clear?");
                var n = memory.ClearList(list);
                return Task.FromResult(n == 0
                    ? $"Your {list} list was already empty."
                    : $"Cleared your {list} list ({n} item{(n == 1 ? "" : "s")} removed).");

            default:
                return Task.FromResult("I can add, remove, read, clear a list, or tell you what lists you have.");
        }
    }
}
