using System.Text.Json;
using Aegis.Core.Roku;

namespace Aegis.Core.Tools;

/// <summary>
/// Control Zach's Roku TV from the PC over the local network (no key, no cloud) — turn it on/off, adjust
/// volume, navigate, play/pause, and launch a channel by name. Works from voice or the phone. It's a TV, so
/// actions are reversible and ungated (like media_control).
/// </summary>
public sealed class TvControlTool(IRokuControl roku) : ITool
{
    public string Name => "control_tv";

    public string Description =>
        "Control the TV (a Roku TV on the local network). 'action': power_on, power_off, home, play_pause, " +
        "volume_up, volume_down, mute, up, down, left, right, select, back, or launch (a channel — needs 'app', " +
        "e.g. Netflix, YouTube, Hulu). Optional 'amount' = number of presses for volume/navigation (default 3 " +
        "for volume, 1 otherwise). Use for 'turn on the TV', 'turn the TV up', 'open Netflix on the TV', 'turn " +
        "the TV off'. Turning it on wakes it from standby.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new
            {
                type = "string",
                @enum = new[] { "power_on", "power_off", "home", "play_pause", "volume_up", "volume_down",
                                "mute", "up", "down", "left", "right", "select", "back", "launch" },
                description = "What to do on the TV.",
            },
            app = new { type = "string", description = "Channel name to launch (launch action only), e.g. 'Netflix'." },
            amount = new { type = "integer", description = "How many presses (volume/navigation). Optional." },
        },
        required = new[] { "action" },
    };

    private static readonly Dictionary<string, string> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["power_on"] = "PowerOn", ["power_off"] = "PowerOff", ["home"] = "Home", ["play_pause"] = "Play",
        ["volume_up"] = "VolumeUp", ["volume_down"] = "VolumeDown", ["mute"] = "VolumeMute",
        ["up"] = "Up", ["down"] = "Down", ["left"] = "Left", ["right"] = "Right",
        ["select"] = "Select", ["back"] = "Back",
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var action = (input.TryGetProperty("action", out var a) ? a.GetString() : null)?.Trim().ToLowerInvariant() ?? "";
        var app = (input.TryGetProperty("app", out var ap) ? ap.GetString() : null)?.Trim() ?? "";
        var amount = input.TryGetProperty("amount", out var am) && am.TryGetInt32(out var n) ? n : 0;

        if (action == "launch")
            return await LaunchAsync(app);

        // Power on has to cover BOTH states: a Wake-on-LAN magic packet rouses the TV from deep sleep (when
        // ECP can't reach it), and the ECP PowerOn handles it when it's already on the network.
        if (action == "power_on")
        {
            var woke = await roku.WakeAsync();
            var lit = await roku.KeyAsync("PowerOn");
            return lit ? "TV's on."
                 : woke ? "Waking the TV — give it a few seconds."
                 : "I couldn't reach the TV. If it's fully off, enable 'Fast TV start' on the Roku so I can wake it.";
        }

        if (!Keys.TryGetValue(action, out var key))
            return "I can turn the TV on/off, change volume, navigate, play/pause, or launch a channel.";

        // Repeat presses for volume/navigation; single press for everything else.
        var repeat = amount > 0 ? Math.Clamp(amount, 1, 30)
                   : action is "volume_up" or "volume_down" ? 3 : 1;

        var ok = true;
        for (var i = 0; i < repeat && ok; i++) ok = await roku.KeyAsync(key);
        if (!ok) return "I couldn't reach the TV — is it on the same Wi-Fi and network control enabled?";

        return action switch
        {
            "power_on" => "TV's on.",
            "power_off" => "TV's off.",
            "mute" => "Toggled mute on the TV.",
            "volume_up" => $"Turned the TV up ({repeat}).",
            "volume_down" => $"Turned the TV down ({repeat}).",
            "play_pause" => "Play/pause on the TV.",
            _ => "Done.",
        };
    }

    private async Task<string> LaunchAsync(string app)
    {
        if (app.Length == 0) return "Which channel should I open on the TV?";
        var apps = await roku.AppsAsync();
        if (apps.Count == 0) return "I couldn't reach the TV to see its channels.";
        var hit = apps.FirstOrDefault(x => x.Name.Equals(app, StringComparison.OrdinalIgnoreCase));
        if (hit.Id is null or "")
            hit = apps.FirstOrDefault(x => x.Name.Contains(app, StringComparison.OrdinalIgnoreCase));
        if (hit.Id is null or "")
            return $"I don't see \"{app}\" on the TV. Installed: {string.Join(", ", apps.Take(12).Select(x => x.Name))}.";
        return await roku.LaunchAsync(hit.Id) ? $"Opening {hit.Name} on the TV." : $"I couldn't launch {hit.Name}.";
    }
}
