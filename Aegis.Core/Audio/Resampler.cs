using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Aegis.Core.Audio;

/// <summary>
/// RISK R3: Whisper requires 16kHz mono float — anything else silently produces
/// garbage transcription with no error. Every audio path funnels through here,
/// and this class is unit-tested against a known waveform.
/// </summary>
public static class Resampler
{
    public const int WhisperRate = 16000;

    /// <summary>Convert raw PCM bytes in the given format to 16kHz mono float samples.</summary>
    public static float[] To16kMonoFloat(byte[] rawPcm, WaveFormat sourceFormat)
    {
        using var source = new RawSourceWaveStream(new MemoryStream(rawPcm), sourceFormat);
        ISampleProvider samples = source.ToSampleProvider();
        if (sourceFormat.Channels == 2)
            samples = new StereoToMonoSampleProvider(samples) { LeftVolume = 0.5f, RightVolume = 0.5f };
        if (samples.WaveFormat.SampleRate != WhisperRate)
            samples = new WdlResamplingSampleProvider(samples, WhisperRate);

        var output = new List<float>(rawPcm.Length / sourceFormat.BlockAlign);
        var buffer = new float[4096];
        int read;
        while ((read = samples.Read(buffer, 0, buffer.Length)) > 0)
            output.AddRange(buffer.Take(read));
        return [.. output];
    }

    /// <summary>Builds a streaming pipeline fed by AddBytes, drained by ReadAvailable.</summary>
    public sealed class Streaming
    {
        private readonly BufferedWaveProvider _buffer;
        private readonly ISampleProvider _pipeline;

        public Streaming(WaveFormat sourceFormat)
        {
            _buffer = new BufferedWaveProvider(sourceFormat)
            {
                DiscardOnBufferOverflow = true,
                BufferDuration = TimeSpan.FromSeconds(10),
                // CRITICAL: default true makes Read() return silence forever when the
                // buffer drains, so MicCapture's read loop never terminates. false ->
                // Read returns 0 when empty, the loop exits, frames stop. (PTT killer.)
                ReadFully = false,
            };
            ISampleProvider samples = _buffer.ToSampleProvider();
            if (sourceFormat.Channels == 2)
                samples = new StereoToMonoSampleProvider(samples) { LeftVolume = 0.5f, RightVolume = 0.5f };
            if (samples.WaveFormat.SampleRate != WhisperRate)
                samples = new WdlResamplingSampleProvider(samples, WhisperRate);
            _pipeline = samples;
        }

        public void AddBytes(byte[] data, int count) => _buffer.AddSamples(data, 0, count);

        public int ReadAvailable(float[] destination) => _pipeline.Read(destination, 0, destination.Length);
    }
}
