using System.Speech.Synthesis;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Aegis.Core.Voice;

/// <summary>
/// Free built-in voice (D5: validate the pipeline for $0; premium voice is the LAST swap).
/// Synthesizes each sentence to memory, plays via NAudio — that gives mid-sentence
/// cancellation and live amplitude for the HUD, and ElevenLabsTts will reuse the same
/// playback shape (R2: one audio path).
/// </summary>
public sealed class WindowsTts : ITtsEngine, IDisposable
{
    private readonly SpeechSynthesizer _synth = new();
    private readonly object _synthLock = new();

    public event Action? SpeakingStarted;
    public event Action<float>? Amplitude;

    public WindowsTts(string? voiceName = null)
    {
        _synth.Rate = 1; // slightly brisk; default 0 drags
        SelectVoice(voiceName);
    }

    /// <summary>TASK-V1: installed SAPI voice names, for the picker.</summary>
    public static IReadOnlyList<string> InstalledVoices()
    {
        try
        {
            using var s = new SpeechSynthesizer();
            return s.GetInstalledVoices()
                .Where(v => v.Enabled)
                .Select(v => v.VoiceInfo.Name)
                .ToList();
        }
        catch { return []; }
    }

    /// <summary>Pick a specific installed voice (null/unknown → leave the system default).</summary>
    public void SelectVoice(string? voiceName)
    {
        if (string.IsNullOrWhiteSpace(voiceName)) return;
        try
        {
            lock (_synthLock)
                if (_synth.GetInstalledVoices().Any(v => v.Enabled && v.VoiceInfo.Name == voiceName))
                    _synth.SelectVoice(voiceName);
        }
        catch { /* a missing voice shouldn't break TTS — stay on the default */ }
    }

    public async Task SpeakAsync(IAsyncEnumerable<string> sentences, CancellationToken ct)
    {
        var first = true;
        try
        {
            await foreach (var sentence in sentences.WithCancellation(ct))
            {
                ct.ThrowIfCancellationRequested();

                // Synthesis to memory is fast (~50-150ms/sentence) and involves no audio device.
                using var wav = new MemoryStream();
                lock (_synthLock)
                {
                    _synth.SetOutputToWaveStream(wav);
                    _synth.Speak(sentence);
                    _synth.SetOutputToNull();
                }
                wav.Position = 0;

                if (first)
                {
                    SpeakingStarted?.Invoke();
                    first = false;
                }
                await PlayAsync(wav, ct);
            }
        }
        finally
        {
            Amplitude?.Invoke(0f);
        }
    }

    private async Task PlayAsync(Stream wav, CancellationToken ct)
    {
        using var reader = new WaveFileReader(wav);
        var meter = new MeteringSampleProvider(reader.ToSampleProvider(), samplesPerNotification: 1600);
        meter.StreamVolume += (_, e) =>
            Amplitude?.Invoke(Math.Min(1f, e.MaxSampleValues.Max() * 1.4f));

        using var output = new WasapiOut(AudioClientShareMode.Shared, 60);
        output.Init(meter);

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, _) => done.TrySetResult();
        // Kill behavior: cancelling the token cuts playback off mid-sentence.
        await using var registration = ct.Register(() => { try { output.Stop(); } catch { /* already stopped */ } });

        output.Play();
        await done.Task;
        ct.ThrowIfCancellationRequested();
    }

    public void Dispose() => _synth.Dispose();
}
