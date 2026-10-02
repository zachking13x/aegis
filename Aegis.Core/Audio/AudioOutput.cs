using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Aegis.Core.Audio;

/// <summary>
/// Shared speaker/output selection for every TTS engine. They all render through WasapiOut; this lets Zach
/// pick which device Marvin SPEAKS through (headset vs desk speakers) instead of always the system default.
/// <see cref="DeviceId"/> null = system default render device. Enumerate + set it from the Voice settings.
/// </summary>
public static class AudioOutput
{
    /// <summary>Selected render-device id, or null for the system default.</summary>
    public static string? DeviceId { get; set; }

    public static IReadOnlyList<(string Id, string Name)> ListDevices()
    {
        using var e = new MMDeviceEnumerator();
        return e.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
            .Select(d => (d.ID, d.FriendlyName))
            .ToList();
    }

    /// <summary>A WasapiOut on the selected device (or the default) for a TTS engine to play through.
    /// Falls back to the default device if the chosen one was unplugged.</summary>
    public static WasapiOut Create(int latencyMs)
    {
        var id = DeviceId;
        if (!string.IsNullOrEmpty(id))
        {
            try
            {
                using var e = new MMDeviceEnumerator();
                var device = e.GetDevice(id);
                return new WasapiOut(device, AudioClientShareMode.Shared, false, latencyMs);
            }
            catch { /* device gone — fall through to the system default */ }
        }
        return new WasapiOut(AudioClientShareMode.Shared, latencyMs);
    }
}
