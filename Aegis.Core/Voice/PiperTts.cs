using System.Diagnostics;
using System.IO;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Aegis.Core.Voice;

/// <summary>
/// TASK-VOICE-A: LOCAL neural TTS via Piper. Spawns piper.exe (which bundles espeak-ng + onnxruntime),
/// pipes the sentence in on stdin, and reads raw 16-bit mono PCM back on stdout — all on-device. NO
/// network call happens to synthesize (the model was downloaded once); nothing spoken leaves the
/// machine. Same ITtsEngine contract as the other engines (amplitude + SpeakingStarted), so the rest
/// of AEGIS is unchanged.
/// </summary>
public sealed class PiperTts : ITtsEngine
{
    private readonly string _exe;
    private readonly string _model;
    private readonly WaveFormat _format;

    public event Action? SpeakingStarted;
    public event Action<float>? Amplitude;

    public PiperTts(string exePath, string modelPath, int sampleRate)
    {
        _exe = exePath;
        _model = modelPath;
        _format = new WaveFormat(sampleRate, 16, 1); // piper raw = 16-bit mono at the model's rate
    }

    public async Task SpeakAsync(IAsyncEnumerable<string> sentences, CancellationToken ct)
    {
        var buffer = new BufferedWaveProvider(_format)
        {
            BufferDuration = TimeSpan.FromSeconds(60),
            DiscardOnBufferOverflow = false,
            ReadFully = true,
        };
        var meter = new MeteringSampleProvider(buffer.ToSampleProvider(), samplesPerNotification: _format.SampleRate / 10);
        meter.StreamVolume += (_, e) => Amplitude?.Invoke(Math.Min(1f, e.MaxSampleValues.Max() * 1.4f));

        using var output = new WasapiOut(AudioClientShareMode.Shared, 80);
        output.Init(meter);
        var playing = false;

        try
        {
            await foreach (var sentence in sentences.WithCancellation(ct))
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(sentence)) continue;

                await SynthSentenceAsync(sentence, buffer, ct, onFirstBytes: () =>
                {
                    if (playing) return;
                    playing = true;
                    output.Play();
                    SpeakingStarted?.Invoke();
                });
            }

            while (playing && buffer.BufferedBytes > 0)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(40, ct);
            }
            if (playing) await Task.Delay(150, ct);
        }
        finally
        {
            try { output.Stop(); } catch { }
            Amplitude?.Invoke(0f);
        }
    }

    private async Task SynthSentenceAsync(string text, BufferedWaveProvider buffer, CancellationToken ct, Action onFirstBytes)
    {
        var psi = new ProcessStartInfo(_exe, $"--model \"{_model}\" --output_raw")
        {
            WorkingDirectory = Path.GetDirectoryName(_exe)!, // so it finds its espeak-ng-data + dlls
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start piper.exe.");

        // Feed the sentence and close stdin so piper synthesizes and flushes the PCM.
        await proc.StandardInput.WriteLineAsync(text.AsMemory(), ct);
        proc.StandardInput.Close();

        var stdout = proc.StandardOutput.BaseStream;
        var chunk = new byte[4096];
        var first = true;
        int read;
        while ((read = await stdout.ReadAsync(chunk, ct)) > 0)
        {
            if (first) { onFirstBytes(); first = false; }
            buffer.AddSamples(chunk, 0, read);
            while (buffer.BufferedDuration > TimeSpan.FromSeconds(20))
                await Task.Delay(50, ct);
        }
        await proc.WaitForExitAsync(ct);
    }
}
