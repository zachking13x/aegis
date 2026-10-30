using Aegis.Core.Audio;
using Aegis.Core.Routing;
using Aegis.Core.Tools;

namespace Aegis.Tests;

/// <summary>
/// Stream mode: the spoken triggers reach the deterministic setup (not the app launcher or the brain), and
/// the audio-device hints match Zach's real endpoint names — not a look-alike (Steam's virtual devices).
/// </summary>
public class StreamModeTests
{
    private static LocalIntentRouter Router(Action onStream) => new(
        new AppResolver(), new SetVolumeTool(), new MediaControlTool(),
        new SystemStatsTool(new HardwareMonitor()), enterStreamMode: () => { onStream(); return "stream on"; });

    [Theory]
    [InlineData("stream mode")]
    [InlineData("Stream mode.")]
    [InlineData("let's stream")]
    [InlineData("Let’s stream!")]
    [InlineData("lets stream")]
    [InlineData("let's go live")]
    [InlineData("enter stream mode")]
    [InlineData("switch to streaming mode")]
    [InlineData("time to stream")]
    public void Stream_phrases_fire_stream_mode(string phrase)
    {
        var fired = 0;
        Assert.True(Router(() => fired++).TryMatch(phrase, out var reply));
        Assert.Equal(1, fired);
        Assert.Equal("stream on", reply);
    }

    [Theory]
    [InlineData("is the stream mode broken")]
    [InlineData("stop streaming")]
    [InlineData("what's streaming on netflix")]
    public void Other_stream_talk_does_not_fire_it(string phrase)
    {
        var fired = 0;
        Router(() => fired++).TryMatch(phrase, out _);
        Assert.Equal(0, fired);
    }

    // Zach's actual active endpoints (Get-PnpDevice, 2026-10-12) — incl. the Steam/Razer/USB-camera decoys.
    private static readonly (string Id, string Name)[] Mics =
    [
        ("m1", "Microphone (Steam Streaming Microphone)"), ("m2", "Microphone (USB CAMERA)"),
        ("m3", "Microphone (Razer Barracuda X 2.4)"), ("m4", "Microphone (USB2.0 Device)"),
        ("m5", "Microphone (AIRHUG 21)"),
    ];
    private static readonly (string Id, string Name)[] Speakers =
    [
        ("s1", "Speakers (Steam Streaming Speakers)"), ("s2", "MAG 321CQ E18 (NVIDIA High Definition Audio)"),
        ("s3", "Speakers (Steam Streaming Microphone)"), ("s4", "Speakers (USB2.0 Device)"),
        ("s5", "Speakers (Razer Barracuda X 2.4)"),
    ];

    [Fact]
    public void Stream_mode_hints_pick_the_airhug_and_usb_speaker()
    {
        Assert.Equal("m5", DefaultAudioDevice.Pick(Mics, EnterStreamModeTool.MicHint)?.Id);
        Assert.Equal("s4", DefaultAudioDevice.Pick(Speakers, EnterStreamModeTool.SpeakerHint)?.Id);
    }

    [Theory]
    [InlineData("usb 2.0 speaker", "s4")]
    [InlineData("USB2.0", "s4")]
    [InlineData("razer", "s5")]
    public void Spoken_hints_ignore_spacing_punctuation_and_device_words(string hint, string id) =>
        Assert.Equal(id, DefaultAudioDevice.Pick(Speakers, hint)?.Id);

    [Theory]
    [InlineData("airhug")]   // a mic name never matches a speaker
    [InlineData("speaker")]  // device-type word alone is not a match for "everything"
    [InlineData("")]
    public void No_match_returns_null(string hint) => Assert.Null(DefaultAudioDevice.Pick(Speakers, hint));
}
