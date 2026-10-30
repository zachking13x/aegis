using NAudio.Dsp;
using NAudio.Wave;

namespace Aegis.Core.Audio;

/// <summary>
/// What the speakers are playing, as 16 log-spaced loudness bands (0..1) ~30×/s — the wall's ambient art breathes
/// with whatever music is on. WASAPI loopback reads the mixed output: no mic, nothing recorded, nothing stored,
/// and it only runs while a scene that draws it is on screen.
/// </summary>
public sealed class LoopbackBands : IDisposable
{
    public const int BandCount = 16;
    private const int FftSize = 2048, FftLog2 = 11;

    private WasapiLoopbackCapture? _cap;
    private readonly float[] _window = new float[FftSize];
    private int _filled;
    private readonly float[] _peak = Enumerable.Repeat(0.02f, BandCount).ToArray();
    private readonly float[] _smooth = new float[BandCount];
    private DateTime _lastEmit;

    public event Action<float[]>? Bands;
    public bool Running => _cap is not null;

    public void Start()
    {
        if (_cap is not null) return;
        try
        {
            _cap = new WasapiLoopbackCapture();
            _cap.DataAvailable += OnData;
            _cap.RecordingStopped += (_, _) => { };
            _cap.StartRecording();
        }
        catch { _cap?.Dispose(); _cap = null; } // no output device — the art just doesn't react
    }

    public void Stop()
    {
        var c = _cap; _cap = null;
        if (c is null) return;
        try { c.DataAvailable -= OnData; c.StopRecording(); } catch { }
        try { c.Dispose(); } catch { }
        Array.Clear(_smooth);
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        if (_cap is not { } cap) return;
        var fmt = cap.WaveFormat;
        if (fmt.Encoding != WaveFormatEncoding.IeeeFloat || fmt.BitsPerSample != 32) return;
        var ch = fmt.Channels;
        var frames = e.BytesRecorded / (4 * ch);
        for (var i = 0; i < frames; i++)
        {
            float sum = 0;
            for (var c = 0; c < ch; c++) sum += BitConverter.ToSingle(e.Buffer, (i * ch + c) * 4);
            _window[_filled++] = sum / ch;
            if (_filled == FftSize) { Analyze(fmt.SampleRate); _filled = 0; }
        }
    }

    private void Analyze(int sampleRate)
    {
        if ((DateTime.UtcNow - _lastEmit).TotalMilliseconds < 30) return;
        _lastEmit = DateTime.UtcNow;
        var buf = new Complex[FftSize];
        for (var i = 0; i < FftSize; i++)
        {
            buf[i].X = (float)(_window[i] * FastFourierTransform.HannWindow(i, FftSize));
            buf[i].Y = 0;
        }
        FastFourierTransform.FFT(true, FftLog2, buf);

        var mags = new float[FftSize / 2];
        for (var i = 0; i < mags.Length; i++) mags[i] = MathF.Sqrt(buf[i].X * buf[i].X + buf[i].Y * buf[i].Y);
        var bands = Bin(mags, sampleRate);

        for (var b = 0; b < BandCount; b++)
        {
            // Self-normalizing per band (slow-decaying peak) so quiet and loud music both fill the range.
            _peak[b] = Math.Max(bands[b], _peak[b] * 0.997f);
            var v = Math.Clamp(bands[b] / Math.Max(_peak[b], 1e-4f), 0, 1);
            _smooth[b] = v > _smooth[b] ? v : _smooth[b] * 0.82f + v * 0.18f; // fast attack, soft release
        }
        Bands?.Invoke((float[])_smooth.Clone());
    }

    /// <summary>Average FFT magnitudes into 16 log-spaced bands from 40 Hz to 16 kHz.</summary>
    public static float[] Bin(float[] mags, int sampleRate)
    {
        var bands = new float[BandCount];
        var hzPerBin = sampleRate / 2.0 / mags.Length;
        for (var b = 0; b < BandCount; b++)
        {
            var lo = 40 * Math.Pow(400, b / (double)BandCount);
            var hi = 40 * Math.Pow(400, (b + 1) / (double)BandCount);
            int i0 = Math.Clamp((int)(lo / hzPerBin), 0, mags.Length - 1), i1 = Math.Clamp((int)Math.Ceiling(hi / hzPerBin), i0 + 1, mags.Length);
            float s = 0;
            for (var i = i0; i < i1; i++) s += mags[i];
            bands[b] = s / (i1 - i0);
        }
        return bands;
    }

    public void Dispose() => Stop();
}
