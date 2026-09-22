using System.Text.Json;
using Aegis.Core.Roku;

namespace Aegis.Core.Tools;

/// <summary>
/// Control Zach's Roku TVs from the PC over the local network (no key, no cloud). He has SEVERAL in the house,
/// so a command can name WHICH one ("the living room TV"); with one TV, the name is optional. Turn on/off,
/// volume, navigate, play/pause, launch a channel — plus 'list' the TVs and 'rename' one to a room. Reversible
/// and ungated (like media_control).
/// </summary>
public sealed class TvControlTool(IRokuControl roku) : ITool
{
    public string Name => "control_tv";

    public string Description =>
        "Control the TVs (Roku devices on the local network). 'action': power_on, power_off, home, play_pause, " +
        "volume_up, volume_down, mute, up, down, left, right, select, back, launch (a channel — needs 'app'), " +
        "list (name every TV I can see), or rename (give a TV a room name — needs 'tv' to identify it and " +
        "'name' for the new name). Zach has MULTIPLE TVs, so pass 'tv' with the room/name he said ('living " +
        "room', 'bedroom') to target one; omit 'tv' only if there's just one. Optional 'amount' = presses for " +
        "volume/navigation. Use for 'turn on the living room TV', 'turn the bedroom TV up', 'open Netflix on " +
        "the living room TV', 'what TVs do you see', 'call this one the living room'.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new
            {
                type = "string",
                @enum = new[] { "power_on", "power_off", "home", "play_pause", "volume_up", "volume_down",
                                "mute", "up", "down", "left", "right", "select", "back", "launch", "list", "rename" },
                description = "What to do.",
            },
            tv = new { type = "string", description = "Which TV — the room/name Zach used ('living room'). Omit only if there's a single TV." },
            app = new { type = "string", description = "Channel name to launch (launch action only), e.g. 'Netflix'." },
            name = new { type = "string", description = "New room name (rename action only), e.g. 'living room'." },
            amount = new { type = "integer", description = "How many presses (volume/navigation). Optional." },
        },
        required = new[] { "action" },
    };

    private static readonly Dictionary<string, string> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["power_off"] = "PowerOff", ["home"] = "Home", ["play_pause"] = "Play",
        ["volume_up"] = "VolumeUp", ["volume_down"] = "VolumeDown", ["mute"] = "VolumeMute",
        ["up"] = "Up", ["down"] = "Down", ["left"] = "Left", ["right"] = "Right",
        ["select"] = "Select", ["back"] = "Back",
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        string S(string k) => input.TryGetProperty(k, out var v) ? v.GetString()?.Trim() ?? "" : "";
        var action = S("action").ToLowerInvariant();
        var tv = S("tv");
        var app = S("app");
        var amount = input.TryGetProperty("amount", out var am) && am.TryGetInt32(out var n) ? n : 0;

        switch (action)
        {
            case "list":
            {
                var ds = await roku.DevicesAsync(rediscover: true);
                if (ds.Count == 0) return "I don't see any Roku on the network right now.";
                return "TVs I can see: " + string.Join("; ", ds.Select(d =>
                    $"{d.Name}{(d.IsTv ? "" : " (streaming device)")}{(d.Reachable ? "" : " — offline")}"));
            }
            case "rename":
            {
                var newName = S("name");
                if (tv.Length == 0 || newName.Length == 0) return "Tell me which TV and what to call it (e.g. \"call the onn TV the living room\").";
                var label = await roku.RenameAsync(tv, newName);
                return label is null
                    ? $"I couldn't find a TV matching \"{tv}\". Say \"list my TVs\" and I'll show you what I see."
                    : $"Got it — that one's now \"{label}\".";
            }
            case "launch":
                return await LaunchAsync(app, tv);
        }

        // Power on covers BOTH states: Wake-on-LAN rouses a deep-asleep TV (ECP can't reach it); ECP PowerOn
        // handles it when it's already on the network.
        if (action == "power_on")
        {
            var woke = await roku.WakeAsync(tv);
            var lit = await roku.KeyAsync("PowerOn", tv);
            if (lit) return $"{Where(tv)} on.";
            if (woke) return $"Waking {Which(tv)} — give it a few seconds.";
            return await AmbiguityOr(tv, "I couldn't reach the TV. If it's fully off, enable 'Fast TV start' on the Roku so I can wake it.");
        }

        if (!Keys.TryGetValue(action, out var key))
            return "I can turn a TV on/off, change volume, navigate, play/pause, launch a channel, or list/rename your TVs.";

        var repeat = amount > 0 ? Math.Clamp(amount, 1, 30) : action is "volume_up" or "volume_down" ? 3 : 1;
        var ok = true;
        for (var i = 0; i < repeat && ok; i++) ok = await roku.KeyAsync(key, tv);
        if (!ok) return await AmbiguityOr(tv, "I couldn't reach that TV — is it on the same Wi-Fi with network control enabled?");

        return action switch
        {
            "power_off" => $"{Where(tv)} off.",
            "mute" => $"Toggled mute on {Which(tv)}.",
            "volume_up" => $"Turned {Which(tv)} up ({repeat}).",
            "volume_down" => $"Turned {Which(tv)} down ({repeat}).",
            "play_pause" => $"Play/pause on {Which(tv)}.",
            _ => "Done.",
        };
    }

    // "The living room TV's" / "The TV's"
    private static string Where(string tv) => (tv.Length > 0 ? $"The {tv} TV's" : "TV's");
    // "the living room TV" / "the TV"
    private static string Which(string tv) => tv.Length > 0 ? $"the {tv} TV" : "the TV";

    // When no TV was named and reaching it failed, it may be that there are several — list them to disambiguate.
    private async Task<string> AmbiguityOr(string tv, string fallback)
    {
        if (tv.Length == 0)
        {
            var ds = (await roku.DevicesAsync()).Where(d => d.Reachable).Select(d => d.Name).ToList();
            if (ds.Count > 1) return $"Which TV? I see: {string.Join(", ", ds)}. Say e.g. \"turn the {ds[0]} TV up\".";
        }
        return fallback;
    }

    private async Task<string> LaunchAsync(string app, string tv)
    {
        if (app.Length == 0) return "Which channel should I open?";
        var apps = await roku.AppsAsync(tv);
        if (apps.Count == 0) return await AmbiguityOr(tv, "I couldn't reach the TV to see its channels.");
        var hit = apps.FirstOrDefault(x => x.Name.Equals(app, StringComparison.OrdinalIgnoreCase));
        if (hit.Id is null or "") hit = apps.FirstOrDefault(x => x.Name.Contains(app, StringComparison.OrdinalIgnoreCase));
        if (hit.Id is null or "")
            return $"I don't see \"{app}\" on that TV. Installed: {string.Join(", ", apps.Take(12).Select(x => x.Name))}.";
        return await roku.LaunchAsync(hit.Id, tv) ? $"Opening {hit.Name} on {Which(tv)}." : $"I couldn't launch {hit.Name}.";
    }
}
