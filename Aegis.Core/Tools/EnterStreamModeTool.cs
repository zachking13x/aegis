using System.Text.Json;
using Aegis.Core.Audio;
using NAudio.CoreAudioApi;

namespace Aegis.Core.Tools;

/// <summary>
/// Stream mode (Zach's spec): set the Windows default mic to the AIRHUG and output to the USB 2.0 speaker, open
/// Stream Command (the Store build pinned to his taskbar), then boot Fortnite through the Epic launcher.
/// Fully deterministic — the router fires <see cref="Enter"/> on "stream mode"/"let's stream" with zero tokens;
/// the tool is the brain path for other phrasings. Audio goes FIRST so OBS/Fortnite open on the right devices.
/// </summary>
public sealed class EnterStreamModeTool : ITool
{
    internal const string MicHint = "airhug";
    internal const string SpeakerHint = "usb 2.0";

    private readonly AppResolver _resolver;
    public EnterStreamModeTool(AppResolver resolver) => _resolver = resolver;

    public string Name => "enter_stream_mode";
    public string Description =>
        "Start stream mode: switches the Windows default mic to the AIRHUG and speakers to the USB 2.0 device, " +
        "opens Stream Command, and launches Fortnite via Epic. Call this whenever Zach says 'stream mode', " +
        "'let's stream', 'time to stream', 'go live', or similar. Relay its result as-is.";
    public object InputSchema => new { type = "object", properties = new { } };

    public Task<string> ExecuteAsync(JsonElement input) => Task.FromResult(Enter());

    public string Enter()
    {
        var problems = new List<string>();
        SetAudio(DataFlow.Capture, MicHint, "the AIRHUG mic", problems);
        SetAudio(DataFlow.Render, SpeakerHint, "the USB 2.0 speaker", problems);

        foreach (var app in new[] { "stream command", "fortnite" })
        {
            var (launched, message, _) = _resolver.Launch(app);
            // A slow Fortnite window ("couldn't confirm") is normal; a real failure is !launched or the UWP
            // path's "couldn't launch" (which it reports with Launched=true).
            if (!launched || message.Contains("couldn't launch", StringComparison.OrdinalIgnoreCase))
                problems.Add(message.TrimEnd('.'));
        }

        return problems.Count == 0
            ? "Stream mode — AIRHUG mic and USB speaker set, Stream Command's up, and Fortnite is launching."
            : $"Stream mode — mostly set, but: {string.Join("; ", problems)}.";
    }

    private static void SetAudio(DataFlow flow, string hint, string label, List<string> problems)
    {
        try
        {
            if (DefaultAudioDevice.Set(flow, hint) is null) problems.Add($"I couldn't find {label} — is it plugged in");
        }
        catch (Exception ex) { problems.Add($"switching to {label} failed ({ex.Message.Trim()})"); }
    }
}
