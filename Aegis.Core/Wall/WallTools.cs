using System.Text.Json;
using Aegis.Core.Memory;
using Aegis.Core.Tools;

namespace Aegis.Core.Wall;

/// <summary>
/// show_on_wall — the wall as Marvin's output canvas. Anything worth SEEING from across the room (a list of
/// options, a comparison, a chart, a diagram, a picture) goes up as a big numbered card. Benign display only.
/// </summary>
public sealed class ShowOnWallTool(WallDeck deck, Action ensureWall) : ITool
{
    public string Name => "show_on_wall";

    public string Description =>
        "Show something on the projector WALL as a big, numbered card readable from across the room. Use when Zach " +
        "says 'put that/X on the wall', 'show me on the wall', 'throw that up there', or when an answer is better " +
        "SEEN than heard (options to choose from, a comparison, numbers, a plan, a diagram) and the wall is on. " +
        "Items are numbered on the wall so he can say 'open 3' — end a line with its URL to make it openable. " +
        "kind: 'list' (one item per line, 'Headline — detail' splits nicely), 'pairs' (label: value rows), " +
        "'metric' (first line a big number, then a caption), 'chart' (label: number rows → bar chart), " +
        "'diagram' (put Mermaid source in 'diagram' — flowchart/mindmap/timeline/sequence), 'image' (image_url), " +
        "'text' (a short paragraph). Keep it glanceable: ≤ 8 items, short lines. Prefer this over summon_panel " +
        "for the wall. Still give a one-line spoken reply.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            title = new { type = "string", description = "Short heading." },
            kind = new { type = "string", @enum = WallCard.Kinds },
            content = new { type = "string", description = "The lines to show (see kind). For a diagram/image, an optional caption." },
            diagram = new { type = "string", description = "Mermaid source, for kind 'diagram'." },
            image_url = new { type = "string", description = "An https image URL, for kind 'image'." },
        },
        required = new[] { "title" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        string S(string k) => input.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
        var title = S("title");
        var content = S("content");
        var diagram = S("diagram");
        var image = S("image_url");
        if (content.Length == 0 && diagram.Length == 0 && image.Length == 0)
            return Task.FromResult("Nothing to show — give me content, a diagram, or an image_url.");
        if (image.Length > 0 && !image.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult("Images must be https URLs.");

        var card = WallCard.From(title.Length > 0 ? title : "Marvin", S("kind"), content, diagram, image);
        ensureWall();
        deck.ShowCard(card);
        var links = card.Items.Count(i => i.Url is not null);
        return Task.FromResult($"It's on the wall ({card.Kind}, {card.Items.Count} item{(card.Items.Count == 1 ? "" : "s")}" +
            (links > 0 ? $", {links} openable by number" : "") + "). Say \"clear the wall\" to take it down.");
    }
}

/// <summary>wall_scene — switch what the wall is for (or hand it back to automatic).</summary>
public sealed class WallSceneTool(WallDeck deck, Action ensureWall) : ITool
{
    public string Name => "wall_scene";

    public string Description =>
        "Switch the projector wall's SCENE: home (clock/weather/agenda), morning (briefing + leave-by countdown), " +
        "focus (focus timer + drift), stream (Twitch chat + live clock), kitchen (recipe steps), workout, movie " +
        "(dimmed), ambient (art + music visualizer), business (command center: apps, repos, Store), board (task " +
        "kanban), or 'auto' to let the wall pick from context. Turns the wall on if it's off.";

    public object InputSchema => new
    {
        type = "object",
        properties = new { scene = new { type = "string", description = "Scene name, or 'auto'." } },
        required = new[] { "scene" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var name = input.TryGetProperty("scene", out var s) ? s.GetString() ?? "" : "";
        ensureWall();
        if (name.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            deck.SetScene(null);
            return Task.FromResult($"Wall on auto — showing {WallScenes.Label(deck.Scene)}.");
        }
        if (WallScenes.Parse(name) is not { } scene)
            return Task.FromResult($"No wall scene called '{name}'. Scenes: home, morning, focus, stream, kitchen, workout, movie, ambient, business, board, auto.");
        deck.SetScene(scene);
        return Task.FromResult($"Wall switched to {WallScenes.Label(scene)} (pinned for 3 hours, or say 'wall on auto').");
    }
}

/// <summary>wall_scenery — a scenery video (YouTube) playing full-bleed on the wall.</summary>
public sealed class WallSceneryTool(Func<string, string> find) : ITool
{
    public string Name => "wall_scenery";

    public string Description =>
        "Put a SCENERY video on the projector wall, full-screen: 'put on a fall scene', 'show me a beach at sunset', " +
        "'something cozy for the wall — snowy cabin'. Give 'scene' as a short description (season, place, weather, " +
        "time of day). Finds one on YouTube and plays it; 'different one' / 'stop the scenery' are handled for you.";

    public object InputSchema => new
    {
        type = "object",
        properties = new { scene = new { type = "string", description = "e.g. 'fall forest', 'rainy tokyo at night'" } },
        required = new[] { "scene" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var q = input.TryGetProperty("scene", out var s) ? s.GetString()?.Trim() ?? "" : "";
        return Task.FromResult(q.Length == 0 ? "What kind of scene?" : find(q));
    }
}

/// <summary>wall_steps — a hands-free step-by-step on the wall (recipe, workout, any procedure).</summary>
public sealed class WallStepsTool(WallDeck deck, Action ensureWall) : ITool
{
    public string Name => "wall_steps";

    public string Description =>
        "Put a hands-free STEP-BY-STEP on the wall: a recipe (scene 'kitchen'), a workout (scene 'workout'), or any " +
        "procedure. One big step at a time; Zach says 'next' / 'back' / 'repeat' / 'all done' (handled for you). " +
        "Use for 'walk me through making X', 'put the recipe on the wall', 'give me a workout'. Write each step as " +
        "one short imperative sentence with times/quantities in it ('Simmer 10 minutes'). Ingredients for a " +
        "recipe go in as step 1 ('Get out: …'). Then speak only the first step.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            title = new { type = "string" },
            steps = new { type = "array", items = new { type = "string" } },
            scene = new { type = "string", @enum = new[] { "kitchen", "workout" }, description = "Default 'kitchen'." },
        },
        required = new[] { "title", "steps" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var title = input.TryGetProperty("title", out var t) ? t.GetString()?.Trim() ?? "" : "";
        var steps = input.TryGetProperty("steps", out var s) && s.ValueKind == JsonValueKind.Array
            ? s.EnumerateArray().Select(x => x.GetString()?.Trim() ?? "").Where(x => x.Length > 0).Take(40).ToList()
            : [];
        if (steps.Count == 0) return Task.FromResult("Give me the steps.");
        var scene = input.TryGetProperty("scene", out var sc) && WallScenes.Parse(sc.GetString()) == WallScene.Workout
            ? WallScene.Workout : WallScene.Kitchen;
        ensureWall();
        var session = deck.StartSteps(title.Length > 0 ? title : "Steps", steps, scene);
        return Task.FromResult($"On the wall — {steps.Count} steps. {session.Spoken}");
    }
}

/// <summary>focus_session — a focus block with a countdown and drift tracking on the wall.</summary>
public sealed class FocusSessionTool(WallDeck deck, Action ensureWall) : ITool
{
    public string Name => "focus_session";

    public string Description =>
        "Start, stop or check a FOCUS block: a big countdown on the wall with the task, and Marvin tracks drift " +
        "(time on YouTube/Reddit/games while the block runs) and nudges once if it runs 3+ minutes. Default 25 " +
        "minutes. action: start | stop | status.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new { type = "string", @enum = new[] { "start", "stop", "status" } },
            task = new { type = "string", description = "What he's focusing on." },
            minutes = new { type = "integer" },
        },
        required = new[] { "action" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var action = input.TryGetProperty("action", out var a) ? a.GetString() : "start";
        var now = DateTime.UtcNow;
        switch (action)
        {
            case "stop":
                return Task.FromResult(deck.StopFocus(now) ?? "There's no focus block running.");
            case "status":
                return Task.FromResult(deck.Focus is { } f
                    ? $"{(int)Math.Ceiling(f.Remaining(now).TotalMinutes)} min left on {f.Task}; {(int)f.Drift.TotalMinutes} min drift so far."
                    : "No focus block running.");
            default:
                var task = input.TryGetProperty("task", out var t) ? t.GetString()?.Trim() : null;
                var minutes = input.TryGetProperty("minutes", out var m) && m.TryGetInt32(out var n) && n > 0 ? Math.Min(n, 480) : 25;
                ensureWall();
                deck.StartFocus(string.IsNullOrWhiteSpace(task) ? "the task at hand" : task, TimeSpan.FromMinutes(minutes), now);
                return Task.FromResult($"Focus block on — {minutes} minutes{(string.IsNullOrWhiteSpace(task) ? "" : $" on {task}")}. It's on the wall.");
        }
    }
}

/// <summary>board — the wall's voice-driven kanban.</summary>
public sealed class BoardTool(MemoryStore memory, WallDeck deck) : ITool
{
    public string Name => "board";

    public string Description =>
        "Zach's TASK BOARD (kanban on the wall: to do / doing / done). action: add (text, optional column), move " +
        "(text = which card, column), remove (text), list, clear_done. Use for 'add X to the board', 'what's on my " +
        "board', 'move X to doing', 'X is done'. Columns: todo, doing, done. Brainstorms → add several cards.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new { type = "string", @enum = new[] { "add", "move", "remove", "list", "clear_done" } },
            text = new { type = "string" },
            items = new { type = "array", items = new { type = "string" }, description = "For add: several cards at once." },
            column = new { type = "string", @enum = MemoryStore.BoardColumns },
        },
        required = new[] { "action" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        string S(string k) => input.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
        var action = S("action");
        var text = S("text");
        var column = S("column");
        string reply;
        switch (action)
        {
            case "add":
                var items = input.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Select(x => x.GetString()?.Trim() ?? "").Where(x => x.Length > 0).ToList() : [];
                if (text.Length > 0) items.Insert(0, text);
                if (items.Count == 0) return Task.FromResult("What should go on the board?");
                foreach (var i in items.Take(20)) memory.BoardAdd(i, column.Length > 0 ? column : "todo");
                reply = items.Count == 1 ? $"Added \"{items[0]}\" to the board." : $"Added {Math.Min(items.Count, 20)} cards to the board.";
                break;
            case "move":
                reply = memory.BoardMove(text, column) is { } moved
                    ? $"Moved \"{moved.Text}\" to {WallCommands.ColumnName(moved.Column)}."
                    : $"No card matching '{text}' (or '{column}' isn't a column).";
                break;
            case "remove":
                reply = memory.BoardRemove(text) is { } gone ? $"Took \"{gone.Text}\" off the board." : $"No card matching '{text}'.";
                break;
            case "clear_done":
                reply = $"Cleared {memory.BoardClearDone()} done cards.";
                break;
            default:
                var cards = memory.BoardCards();
                if (cards.Count == 0) return Task.FromResult("The board is empty.");
                return Task.FromResult(string.Join("\n", MemoryStore.BoardColumns.Select(c =>
                    $"{WallCommands.ColumnName(c).ToUpperInvariant()}: " +
                    string.Join("; ", cards.Where(x => x.Column == c).Select(x => x.Text).DefaultIfEmpty("—")))));
        }
        deck.Touch();
        return Task.FromResult(reply);
    }
}
