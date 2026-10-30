using System.IO;
using System.Text.Json;
using Aegis.Core;

namespace Aegis.App;

public sealed class Settings
{
    public string AssistantName { get; set; } = "Marvin";   // what the assistant calls itself and answers to
    // Brain: "local" (Ollama, free — the default since 2026-10-26) or "claude" (API credits). With "local", Claude
    // is still the last-resort rescue for a turn the local model fumbles, whenever credits exist.
    public string Brain { get; set; } = "local";
    public string LocalModel { get; set; } = "qwen3:14b";           // picked by the eval harness: 93% / 0 fakes / ~2s / fits 16GB VRAM
    public string LocalVisionModel { get; set; } = "qwen3-vl:4b-instruct"; // eyes: small enough to stay loaded BESIDE the brain; the -instruct build (plain 4b ignores think:false and reasons for ~10s per look)
    public int LocalContextTokens { get; set; } = 8192;            // prompts avg ~2.2k tokens; 8k frees ~1.5GB VRAM so vision fits alongside
    public string OllamaUrl { get; set; } = Aegis.Core.Api.OllamaUrl.Default; // 127.0.0.1, never "localhost" (IPv6-first = +2s/connection)
    public string? MicDeviceId { get; set; }
    public string? OutputDeviceId { get; set; } // speaker/output Marvin talks through; null = system default
    public bool AllowLanAccess { get; set; } // also serve the phone remote on the home Wi-Fi (token still required)
    public bool WakeWordEnabled { get; set; }
    public bool HudVisible { get; set; } = true;
    public string HudCorner { get; set; } = "BottomRight"; // TASK-34: persisted anchor

    // Always-on status pill: a tiny draggable badge showing listening/thinking/speaking, independent of
    // the cockpit and the game overlay, so you always know Marvin's state without the full cockpit open.
    public bool StatusOverlayVisible { get; set; } = true;
    public double? StatusOverlayX { get; set; }            // persisted screen position; null = default spot
    public double? StatusOverlayY { get; set; }
    public int RemotePort { get; set; } = 5800;             // TASK-19R
    public bool ProactiveRecallEnabled { get; set; }        // TASK-17b: OFF by default
    public int MemoryRetentionDays { get; set; } = 90;      // TASK-17b: action_log prune window (recall reaches back this far)
    public bool UsePremiumVoice { get; set; }               // TASK-29: ElevenLabs, OFF by default (D5)
    public string ElevenLabsVoiceId { get; set; } = "21m00Tcm4TlvDq8ikWAM"; // Rachel (default public voice)
    public string? CockpitMonitor { get; set; }             // fullscreen-per-monitor override (Screen.DeviceName); null = primary
    public string? WallMonitor { get; set; }                // Wave B wall mode: the projector's display slot (\.DISPLAYn); null = first non-primary
    public string? WallMonitorId { get; set; }              // ...and its hardware id, which survives replugging (preferred)
    public bool WallModeEnabled { get; set; }               // restore the projector wall HUD on startup
    public bool ConversationMode { get; set; } = true;      // keep listening after each spoken reply (no wake word for follow-ups)
    public bool WallPresence { get; set; }                 // the wall's camera watches for "someone's here" (off by default — it's a camera)
    public bool WallHands { get; set; }                     // point at the wall: hand ring + dwell-to-pick numbered items
    public Aegis.Core.Gestures.GestureCalibration? HandCalibrationLeft { get; set; }  // per-hand hand-control fit
    public Aegis.Core.Gestures.GestureCalibration? HandCalibrationRight { get; set; }
    public string VoiceEngine { get; set; } = "Windows";    // TASK-V1: "Windows" | "ElevenLabs"

    // Brain backend is Claude only — the local Ollama backend was removed. (Legacy Ollama* settings keys, if
    // present in an old settings.json, are simply ignored on load.)
    public string? WindowsVoiceName { get; set; }           // TASK-V1: chosen SAPI voice; null = system default
    public bool StartMinimized { get; set; }                // TASK-C2: boot straight to tray instead of the cockpit

    // TASK-MORN1: warm morning boot sequence (greeting + weather + yesterday's notes + launch offer).
    public bool MorningSequenceSpoken { get; set; } = true;  // false = still show the card, just don't talk

    public bool PhonePushEnabled { get; set; } = true;       // push reminders/timers/alerts to the phone (Pushover); keys in SecretStore

    // Proactive "daily rhythm": morning brief + event alerts + evening recap, pushed to phone (PC must be on).
    public bool DayRhythmEnabled { get; set; } = true;
    public string MorningBriefTime { get; set; } = "07:00";  // HH:mm; brief fires at/after this once a day
    public string EveningRecapTime { get; set; } = "20:00";
    public int EventAlertLeadMinutes { get; set; } = 30;     // heads-up this long before a timed schedule event
    public DateTime LastMorningBrief { get; set; } = DateTime.MinValue;
    public DateTime LastEveningRecap { get; set; } = DateTime.MinValue;
    public string MorningSalutation { get; set; } = "sir";   // customizable ("Good morning, <salutation>")
    public DateTime LastMorningSequence { get; set; } = DateTime.MinValue; // once-per-day guard
    public double WakeThreshold { get; set; } = 0.4;        // TASK-L1: wake-word sensitivity (lower = more sensitive)
    public bool VoiceBargeIn { get; set; } = true;          // talk over a reply (no wake word) to cut it off + be heard; needs the mic live (wake-word/always-listening mode)
    public int ListenSilenceMs { get; set; } = 1300;        // TASK-L2: silence before a turn ends (don't cut off pauses)
    public double ListenMaxSeconds { get; set; } = 12;      // TASK-L2: max length of one spoken command

    // TASK-R1: 3x-daily briefing. Morning fires on startup/unlock; afternoon/evening at these hours.
    public bool BriefingsEnabled { get; set; } = true;
    public int AfternoonReportHour { get; set; } = 13;      // ~1pm
    public int EveningReportHour { get; set; } = 19;        // ~7pm
    public string LastMorningReport { get; set; } = "";     // "yyyy-MM-dd" per-slot last-fired (no double-fire)
    public string LastAfternoonReport { get; set; } = "";
    public string LastEveningReport { get; set; } = "";
    public bool BriefingCardCollapsed { get; set; }         // remembers if the cockpit summary card is collapsed

    // Update watch: check apps (winget) + Windows updates, nudge phone + a subtle desktop popup, apply on OK.
    public bool UpdateWatchEnabled { get; set; } = true;
    public string LastUpdateSignature { get; set; } = "";   // dedup: only nudge once per distinct update set
    public int ScreenReadDailyCap { get; set; } = 25;       // TASK-VIS1 cost guard: max on-demand screen-reads/day
    public string ThemeId { get; set; } = "cyberpunk";      // TASK-THEME0 active theme (persists across restart)
    public bool DeckThemeMigrated { get; set; }             // one-time switch of the old default to the green Command Deck theme
    public string OverlayAnimation { get; set; } = "reduced"; // full | reduced | off — overlay scene cost dial
    public bool ContextAdaptationEnabled { get; set; } = true;  // TASK-INT2 tone/verbosity adapts to context
    public string PiperVoiceId { get; set; } = "en_US-amy-medium"; // TASK-VOICE-A local neural voice

    // TASK-INT3 proactive alerts — OFF by default, opt-in PER category. Informational/offer-only,
    // DND-respecting, idle-aware, cooled down so it never nags.
    public bool ProactiveAlertsEnabled { get; set; }            // master switch (off = quiet everything)
    public bool FlagDiskLow { get; set; }
    public int DiskLowPct { get; set; } = 10;
    public bool FlagStaleRepo { get; set; }
    public int StaleRepoDays { get; set; } = 5;
    public bool FlagLongProcess { get; set; }
    public int LongProcessHours { get; set; } = 10;
    public bool FlagLateNight { get; set; }
    public bool FlagHealth { get; set; }
    public bool FlagAppRoutine { get; set; }                 // "you usually open X around now — want it?" (anticipation from your own launch history)
    public int ProactiveCooldownHours { get; set; } = 6;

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
