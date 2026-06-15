using System.Text.Json;
using NAudio.CoreAudioApi;

namespace Aegis.Core.Tools;

public sealed class SetVolumeTool : ITool
{
    public string Name => "set_volume";

    public string Description =>
        "Control the system master volume. Call this when the user asks to set, raise, lower, " +
        "mute, or unmute the volume. Use 'level' for an absolute value, 'change' for a relative step.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            level = new { type = "integer", description = "Absolute volume 0-100" },
            change = new { type = "integer", description = "Relative change, e.g. 10 or -10" },
            mute = new { type = "boolean", description = "true to mute, false to unmute" },
        },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        int? level = input.TryGetProperty("level", out var l) ? l.GetInt32() : null;
        int? change = input.TryGetProperty("change", out var c) ? c.GetInt32() : null;
        bool? mute = input.TryGetProperty("mute", out var m) ? m.GetBoolean() : null;
        return Task.FromResult(Apply(level, change, mute));
    }

    public string Apply(int? level = null, int? change = null, bool? mute = null)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var endpoint = device.AudioEndpointVolume;

        if (mute is not null)
        {
            endpoint.Mute = mute.Value;
            return mute.Value ? "Muted." : "Unmuted.";
        }

        var current = (int)Math.Round(endpoint.MasterVolumeLevelScalar * 100);
        var target = Math.Clamp(level ?? current + (change ?? 0), 0, 100);
        endpoint.MasterVolumeLevelScalar = target / 100f;
        return $"Volume set to {target}%.";
    }

    public int GetLevel()
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        return (int)Math.Round(device.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
    }
}
