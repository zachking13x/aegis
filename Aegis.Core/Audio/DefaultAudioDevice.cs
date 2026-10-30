using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace Aegis.Core.Audio;

/// <summary>
/// Sets the WINDOWS default mic/speaker (what OBS, Discord, games pick up), not just Marvin's own device.
/// Windows has no public API for this — every tool (SoundVolumeView, AudioDeviceCmdlets) uses the undocumented
/// IPolicyConfig COM interface, stable since Windows 7. Devices are matched by a loose name hint
/// ("airhug", "usb 2.0") because endpoint ids change when a device moves USB ports.
/// </summary>
public static class DefaultAudioDevice
{
    /// <summary>Make the active device whose name matches <paramref name="hint"/> the default for every role.
    /// Returns its friendly name, or null if no active device matches (unplugged).</summary>
    public static string? Set(DataFlow flow, string hint)
    {
        using var e = new MMDeviceEnumerator();
        var devices = e.EnumerateAudioEndPoints(flow, DeviceState.Active).Select(d => (d.ID, d.FriendlyName)).ToList();
        if (Pick(devices, hint) is not { } hit) return null;

        var policy = (IPolicyConfig)new PolicyConfigClient();
        try
        {
            // Console + Multimedia + Communications — otherwise Discord/Teams keep the old "communications" device.
            foreach (var role in new[] { 0, 1, 2 })
                Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(hit.Id, role));
        }
        finally { Marshal.ReleaseComObject(policy); }
        return hit.Name;
    }

    /// <summary>First device whose name contains the hint, ignoring case/spaces/punctuation, so a spoken
    /// "usb 2.0 speaker" matches "Speakers (USB2.0 Device)". Trailing "speaker(s)/mic/microphone" in the hint
    /// is dropped — it's the device-type word Windows already prefixes.</summary>
    internal static (string Id, string Name)? Pick(IEnumerable<(string Id, string Name)> devices, string hint)
    {
        var words = hint.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w is not ("speaker" or "speakers" or "mic" or "microphone" or "headset"));
        var key = Squash(string.Join("", words));
        if (key.Length == 0) return null;
        foreach (var d in devices)
            if (Squash(d.Name).Contains(key, StringComparison.Ordinal)) return d;
        return null;
    }

    private static string Squash(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClient { }

    // Vtable order matters — the unused slots are declared only to keep SetDefaultEndpoint at the right offset.
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(string id, nint format);
        [PreserveSig] int GetDeviceFormat(string id, int defaultFormat, nint format);
        [PreserveSig] int ResetDeviceFormat(string id);
        [PreserveSig] int SetDeviceFormat(string id, nint endpointFormat, nint mixFormat);
        [PreserveSig] int GetProcessingPeriod(string id, int defaultPeriod, nint defPeriod, nint minPeriod);
        [PreserveSig] int SetProcessingPeriod(string id, nint period);
        [PreserveSig] int GetShareMode(string id, nint mode);
        [PreserveSig] int SetShareMode(string id, nint mode);
        [PreserveSig] int GetPropertyValue(string id, nint key, nint value);
        [PreserveSig] int SetPropertyValue(string id, nint key, nint value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility(string id, int visible);
    }
}
