using System.IO;
using System.Text.Json;
using Aegis.Core;

namespace Aegis.App;

public sealed class Settings
{
    public string? MicDeviceId { get; set; }
    public bool WakeWordEnabled { get; set; }
    public bool HudVisible { get; set; } = true;
    public string HudCorner { get; set; } = "BottomRight"; // TASK-34: persisted anchor
    public int RemotePort { get; set; } = 5800;             // TASK-19R
    public bool ProactiveRecallEnabled { get; set; }        // TASK-17b: OFF by default
    public int MemoryRetentionDays { get; set; } = 30;      // TASK-17b: action_log prune window
    public bool UsePremiumVoice { get; set; }               // TASK-29: ElevenLabs, OFF by default (D5)
    public string ElevenLabsVoiceId { get; set; } = "21m00Tcm4TlvDq8ikWAM"; // Rachel (default public voice)
    public string? CockpitMonitor { get; set; }             // fullscreen-per-monitor override (Screen.DeviceName); null = primary
    public string VoiceEngine { get; set; } = "Windows";    // TASK-V1: "Windows" | "ElevenLabs"
    public string? WindowsVoiceName { get; set; }           // TASK-V1: chosen SAPI voice; null = system default
    public bool StartMinimized { get; set; }                // TASK-C2: boot straight to tray instead of the cockpit
    public double WakeThreshold { get; set; } = 0.4;        // TASK-L1: wake-word sensitivity (lower = more sensitive)
    public int ListenSilenceMs { get; set; } = 1300;        // TASK-L2: silence before a turn ends (don't cut off pauses)
    public double ListenMaxSeconds { get; set; } = 12;      // TASK-L2: max length of one spoken command

    private static string FilePath => Path.Combine(AegisPaths.DataDir, "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { /* corrupt settings shouldn't kill startup */ }
        return new();
    }

    public void Save() =>
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
}
