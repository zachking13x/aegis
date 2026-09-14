using System.IO;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Aegis.Core.Voice;
using WinSpeech = Windows.Media.SpeechSynthesis;

namespace Aegis.App;

/// <summary>
/// TASK-VOICE-B: Windows TTS via the WinRT speech API (Windows.Media.SpeechSynthesis). Unlike the
/// legacy System.Speech path (which only sees the old "Desktop" David/Zira tokens), this enumerates
/// AllVoices — including OneCore + any installed "Natural"/mobile voices (Mark, Aria, Guy, Jenny, …) —
/// so the picker can offer the better Windows voices. Fully on-device. Same ITtsEngine contract.
/// </summary>
public sealed class WinRtTts : ITtsEngine
{
    private readonly WinSpeech.SpeechSynthesizer _synth = new();

    public event Action? SpeakingStarted;
    public event Action<float>? Amplitude;

    public WinRtTts(string? voiceDisplayName = null)
    {
        if (!string.IsNullOrWhiteSpace(voiceDisplayName))
        {
            var match = WinSpeech.SpeechSynthesizer.AllVoices
                .FirstOrDefault(v => v.DisplayName == voiceDisplayName);
            if (match is not null) _synth.Voice = match;
        }
    }

    /// <summary>Every installed voice's display name — the full set, not just the legacy two.</summary>
    public static IReadOnlyList<string> AllVoiceNames()
    {
        try { return WinSpeech.SpeechSynthesizer.AllVoices.Select(v => v.DisplayName).ToList(); }
        catch { return Array.Empty<string>(); }
    }

    public async Task SpeakAsync(IAsyncEnumerable<string> sentences, CancellationToken ct)
    {
        var playing = false;
        try
        {
            await foreach (var sentence in sentences.WithCancellation(ct))
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(sentence)) continue;

                using var stream = await _synth.SynthesizeTextToStreamAsync(sentence).AsTask(ct);
                await using var net = stream.AsStreamForRead();
                using var reader = new WaveFileReader(net);
                var meter = new MeteringSampleProvider(reader.ToSampleProvider(), samplesPerNotification: reader.WaveFormat.SampleRate / 10);
                meter.StreamVolume += (_, e) => Amplitude?.Invoke(Math.Min(1f, e.MaxSampleValues.Max() * 1.4f));

                using var output = new WasapiOut(AudioClientShareMode.Shared, 80);
                output.Init(meter);
                if (!playing) { playing = true; SpeakingStarted?.Invoke(); }
                output.Play();
                while (output.PlaybackState == PlaybackState.Playing)
                {
                    if (ct.IsCancellationRequested) { try { output.Stop(); } catch { } break; }
                    await Task.Delay(40, CancellationToken.None);
                }
            }
        }
        finally { Amplitude?.Invoke(0f); }
    }
}
