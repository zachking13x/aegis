using System.Text.Json;
using System.Windows;
using Aegis.Core.Confirm;
using Aegis.Core.Tools;

namespace Aegis.App;

/// <summary>
/// Lets Marvin work its OWN switches — "turn on hand control", "wall mode on the projector", "do not disturb",
/// "put the wall on the second screen". It drives the same data-driven list the Settings tab renders
/// (App.GetSettingsControls), so a control added there is voice-controllable the same day with no work here.
/// Toggles and pick-one lists only: the one-shot buttons (clear memory, restore a backup, regenerate the phone
/// token) stay hands-on, and the two switches that cost money or open a door ask first.
/// </summary>
public sealed class SettingsTool(Func<IReadOnlyList<SettingsControl>> controls, ConfirmationGate gate) : ITool
{
    // Switches worth a confirm: one spends money per sentence, the other opens the remote to the whole house Wi-Fi.
    private static readonly string[] Sensitive = ["premium voice", "home network access"];

    // what people actually say → the control's real name
    private static readonly (string Said, string Control)[] Synonyms =
    {
        ("gesture", "hand control"), ("gestures", "hand control"), ("camera cursor", "hand control"),
        ("projector", "wall mode"), ("wall hud", "wall mode"), ("wall display screen", "wall display"),
        ("dnd", "do not disturb"), ("quiet mode", "do not disturb"),
        ("pill", "status overlay"), ("status pill", "status overlay"),
        ("overlay", "game overlay"), ("hey jarvis", "wake word"), ("hey marvin", "wake word"),
        ("barge in", "talk over me"), ("interrupt", "talk over me"),
        ("morning greeting", "speak the morning greeting"), ("autostart", "start with windows"),
        ("lan", "home network access"), ("wifi access", "home network access"),
        ("push notifications", "push notifications"), ("alerts", "alerts (master)"),
    };

    public string Name => "control_setting";

    public string Description =>
        "Turn one of Marvin's own switches on/off, or choose an option in one of its settings — hand control " +
        "(the webcam cursor), wall mode (the projector wall itself), wall presence (the wall's camera noticing " +
        "you're in the room), wall hands (point at the wall to pick items), which display the wall or cockpit uses, do not " +
        "disturb, the status pill, the game overlay, the wake word, talk-over-me, conversation mode (listening for " +
        "follow-ups without the wake word), daily rhythm, proactive " +
        "alerts and their categories, push notifications, the microphone, overlay animation. Use this whenever " +
        "Zach says to turn something of Marvin's on or off — never tell him to open Settings himself. Pass the " +
        "switch's own name ('wall presence', not 'wall') — several share a word, and a vague name gets a 'which one?'. " +
        "action 'list' returns every switch with its current state.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new { type = "string", description = "'set' (default) or 'list'." },
            name = new { type = "string", description = "Which setting, e.g. 'hand control', 'wall mode', 'do not disturb', 'wall display'." },
            state = new { type = "string", description = "For a switch: 'on', 'off' or 'toggle' (default 'toggle')." },
            option = new { type = "string", description = "For a pick-one setting: the option to choose, e.g. a display or microphone name." },
        },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var action = Str(input, "action")?.ToLowerInvariant() ?? "set";
        var name = Str(input, "name") ?? "";
        var state = Str(input, "state")?.ToLowerInvariant() ?? "toggle";
        var option = Str(input, "option");

        var list = await OnUi(controls);
        if (action == "list" || name.Length == 0) return Describe(list);

        var wanted = Resolve(name);
        // First-substring-wins flipped the WRONG switch: "wall" matched "Wall mode" when "Wall presence" was meant,
        // turning the projector off. An exact name wins; otherwise one match is fine and several means ask.
        var hits = list.Where(c => c is SettingsToggle or SettingsChoice && Matches(c.Name, wanted)).ToList();
        var exact = hits.FirstOrDefault(c => Normalize(c.Name) == wanted || Normalize(StripParen(c.Name)) == wanted);
        if (exact is null && hits.Count > 1)
            return $"Which one — {string.Join(" or ", hits.Select(c => c.Name))}?";
        var hit = exact ?? hits.FirstOrDefault();
        var toggle = hit as SettingsToggle;
        var choice = hit as SettingsChoice;
        if (toggle is null && choice is null)
            return $"I don't have a setting called \"{name}\". Say \"list my settings\" and I'll read them out.";

        if (toggle is not null)
        {
            var now = await OnUi(() => toggle.Get());
            var want = state switch { "on" or "enable" or "enabled" or "true" => true, "off" or "disable" or "disabled" or "false" => false, _ => !now };
            if (want == now) return $"{toggle.Name} is already {(now ? "on" : "off")}.";

            if (Sensitive.Any(s => toggle.Name.ToLowerInvariant().Contains(s)))
            {
                var (ok, message, _) = await gate.RequireAsync(new ActionPayload(
                    "setting", $"Turn {(want ? "on" : "off")} {toggle.Name}",
                    [new ActionField("Setting", toggle.Name), new ActionField("New state", want ? "on" : "off")],
                    Body: null));
                if (!ok) return message;
            }

            await OnUi(() => { toggle.Toggle(); return true; });
            var after = await OnUi(() => toggle.Get());
            return after == want
                ? $"{toggle.Name} is {(after ? "on" : "off")}."
                : $"I couldn't switch {toggle.Name} — it's still {(after ? "on" : "off")}.";
        }

        var options = await OnUi(() => choice!.Options());
        if (option is null || option.Length == 0)
            return $"{choice!.Name}: " + string.Join(", ", options.Select(o => o.Selected ? $"{o.Label} (current)" : o.Label));

        var pick = options.FirstOrDefault(o => Matches(o.Label, option.ToLowerInvariant()));
        if (pick is null)
            return $"No option like \"{option}\" for {choice!.Name}. Choices: " + string.Join(", ", options.Select(o => o.Label)) + ".";

        await OnUi(() => { pick.Choose(); return true; });
        return $"{choice!.Name}: {pick.Label}.";
    }

    private static string Describe(IReadOnlyList<SettingsControl> list)
    {
        var lines = list.OfType<SettingsToggle>().Select(t => $"{t.Name}: {(SafeGet(t) ? "on" : "off")}")
            .Concat(list.OfType<SettingsChoice>().Select(c => $"{c.Name}: {Current(c)}"));
        return string.Join("\n", lines);
    }

    private static bool SafeGet(SettingsToggle t) { try { return t.Get(); } catch { return false; } }

    private static string Current(SettingsChoice c)
    {
        try { return c.Options().FirstOrDefault(o => o.Selected)?.Label ?? "—"; }
        catch { return "—"; }
    }

    /// <summary>Everything here touches WPF state, so it has to run on the UI thread — tools run on a worker.</summary>
    private static async Task<T> OnUi<T>(Func<T> read) =>
        Application.Current is { } app ? await app.Dispatcher.InvokeAsync(read) : read();

    private static string Resolve(string said)
    {
        var s = Normalize(said);
        foreach (var (word, control) in Synonyms)
            if (s.Contains(word)) return control;
        return s;
    }

    private static string StripParen(string s) => s.Contains('(') ? s[..s.IndexOf('(')].Trim() : s;

    private static bool Matches(string controlName, string wanted)
    {
        var a = Normalize(controlName);
        return a.Contains(wanted) || wanted.Contains(a);
    }

    private static string Normalize(string s) =>
        new(s.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray());

    private static string? Str(JsonElement input, string name) =>
        input.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null;
}
