using Aegis.Core.Audio;
using NAudio.Wave;

namespace Aegis.Tests;

/// <summary>
/// RISK R3: wrong sample rate = silent garbage transcription, no error.
/// These tests pin the resampler against known waveforms.
/// </summary>
public class ResamplerTests
{
    [Fact]
    public void Stereo_48k_16bit_resamples_to_16k_mono_with_correct_length()
    {
        const int sourceRate = 48000;
        const double seconds = 0.5;
        var raw = GenerateSine16BitStereo(sourceRate, seconds, frequencyHz: 440);

        var samples = Resampler.To16kMonoFloat(raw, new WaveFormat(sourceRate, 16, 2));

        var expected = (int)(Resampler.WhisperRate * seconds);
        Assert.InRange(samples.Length, expected * 0.95, expected * 1.05);
    }

    [Fact]
    public void Resampled_signal_preserves_energy()
    {
        var raw = GenerateSine16BitStereo(48000, 0.5, 440);
        var samples = Resampler.To16kMonoFloat(raw, new WaveFormat(48000, 16, 2));

        var rms = Math.Sqrt(samples.Sum(s => (double)s * s) / samples.Length);
        // 0.5-amplitude sine has RMS ~0.35; garbage (silence or noise blowup) lands far away.
        Assert.InRange(rms, 0.2, 0.5);
    }

    [Fact]
    public void Already_16k_mono_passes_through_unchanged_in_length()
    {
        var raw = GenerateSine16BitMono(16000, 1.0, 200);
        var samples = Resampler.To16kMonoFloat(raw, new WaveFormat(16000, 16, 1));
        Assert.InRange(samples.Length, 15900, 16100);
    }

    private static byte[] GenerateSine16BitStereo(int rate, double seconds, double frequencyHz)
    {
        var count = (int)(rate * seconds);
        var bytes = new byte[count * 4]; // 2 channels x 2 bytes
        for (var i = 0; i < count; i++)
        {
            var value = (short)(Math.Sin(2 * Math.PI * frequencyHz * i / rate) * 0.5 * short.MaxValue);
            BitConverter.GetBytes(value).CopyTo(bytes, i * 4);
            BitConverter.GetBytes(value).CopyTo(bytes, i * 4 + 2);
        }
        return bytes;
    }

    private static byte[] GenerateSine16BitMono(int rate, double seconds, double frequencyHz)
    {
        var count = (int)(rate * seconds);
        var bytes = new byte[count * 2];
        for (var i = 0; i < count; i++)
        {
            var value = (short)(Math.Sin(2 * Math.PI * frequencyHz * i / rate) * 0.5 * short.MaxValue);
            BitConverter.GetBytes(value).CopyTo(bytes, i * 2);
        }
        return bytes;
    }
}
