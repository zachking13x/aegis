using System.Net.Http.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Aegis.Core.Voice;

/// <summary>
/// TASK-29 (the LAST swap, per D5): premium voice via ElevenLabs streaming.
/// Requests output_format=pcm_24000 and pipes raw PCM straight into NAudio —
/// 24kHz mono 16-bit hardcoded end to end (R2: any sample-rate mismatch = chipmunk/
/// slow-mo). Same ITtsEngine contract as WindowsTts, so the rest of the app is unchanged.
/// </summary>
public sealed class ElevenLabsTts : ITtsEngine, IDisposable
{
    // Lowest-latency multilingual model; swap to eleven_turbo_v2_5 if a voice needs it.
    private const string ModelId = "eleven_flash_v2_5";
    private static readonly WaveFormat Format = new(24000, 16, 1); // R2: locked end to end

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly string _apiKey;
    private readonly string _voiceId;

    public event Action? SpeakingStarted;
    public event Action<float>? Amplitude;

    public ElevenLabsTts(string apiKey, string voiceId)
    {
        _apiKey = apiKey;
        _voiceId = voiceId;
    }

    public async Task SpeakAsync(IAsyncEnumerable<string> sentences, CancellationToken ct)
    {
        var buffer = new BufferedWaveProvider(Format)
        {
            BufferDuration = TimeSpan.FromSeconds(60),
            DiscardOnBufferOverflow = false,
            ReadFully = true, // play silence on underrun instead of stopping mid-stream
        };
        var meter = new MeteringSampleProvider(buffer.ToSampleProvider(), samplesPerNotification: 2400);
        meter.StreamVolume += (_, e) =>
            Amplitude?.Invoke(Math.Min(1f, e.MaxSampleValues.Max() * 1.4f));

        using var output = new WasapiOut(AudioClientShareMode.Shared, 60);
        output.Init(meter);
        var playing = false;

        try
        {
            await foreach (var sentence in sentences.WithCancellation(ct))
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(sentence)) continue;

                await StreamSentenceAsync(sentence, buffer, ct, onFirstBytes: () =>
                {
                    if (playing) return;
                    playing = true;
                    output.Play();
                    SpeakingStarted?.Invoke();
                });
            }

            // Drain: ReadFully keeps the device alive, so wait for real audio to finish.
            while (playing && buffer.BufferedBytes > 0)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(40, ct);
            }
            if (playing) await Task.Delay(120, ct); // let the last frames flush
        }
        finally
        {
            try { output.Stop(); } catch { /* already stopped */ }
            Amplitude?.Invoke(0f);
        }
    }

    private async Task StreamSentenceAsync(
        string text, BufferedWaveProvider buffer, CancellationToken ct, Action onFirstBytes)
    {
        var url = $"https://api.elevenlabs.io/v1/text-to-speech/{_voiceId}/stream?output_format=pcm_24000";
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("xi-api-key", _apiKey);
        request.Content = JsonContent.Create(new
        {
            text,
            model_id = ModelId,
            voice_settings = new { stability = 0.5, similarity_boost = 0.75 },
        });

        using var resp = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"ElevenLabs {(int)resp.StatusCode}: {body}");
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        var chunk = new byte[4800]; // 0.05s at 24kHz/16-bit
        var first = true;
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (first) { onFirstBytes(); first = false; }
            buffer.AddSamples(chunk, 0, read);

            // Light backpressure so a long reply can't overflow the 60s buffer.
            while (buffer.BufferedDuration > TimeSpan.FromSeconds(20))
                await Task.Delay(50, ct);
        }
    }

    public void Dispose() => _http.Dispose();
}
