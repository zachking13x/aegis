using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Aegis.Core.Activation;

/// <summary>
/// TASK-33 (re-engined): openWakeWord pipeline, fully local ONNX, no key/account.
/// Three stages, streaming at 16kHz: raw audio → melspectrogram → speech embeddings →
/// per-wakeword classifier. Mirrors openWakeWord's framing: 80ms steps (1280 samples,
/// 8 mel frames each), 76-frame embedding window stepped by 8, 16-embedding prediction
/// window. Replaces Porcupine 1:1 behind WakeWordSource.
/// </summary>
public sealed class OpenWakeWordDetector : IDisposable
{
    public const int StepSamples = 1280;   // 80 ms @ 16 kHz
    private const int MelContext = 480;    // 3 * 160 hop — left context so boundary frames are correct
    private const int MelFramesPerStep = 8;
    private const int MelBins = 32;
    private const int EmbWindow = 76;      // mel frames per embedding
    private const int EmbDim = 96;
    private const int DefaultWakeWindow = 16; // embeddings per prediction (~1.28 s) — the stock models' size

    private readonly InferenceSession _mel, _emb, _wake;
    private readonly string _melIn, _embIn, _wakeIn;
    // Read from the classifier's input shape [1, N, 96]: a custom-trained model's N follows its training clip
    // length, so hard-coding the stock 16 would feed a "Hey Marvin" model the wrong number of frames.
    private readonly int WakeWindow;

    private readonly List<float> _raw = new();     // int16-scale samples
    private readonly List<float[]> _mels = new();  // mel frames (32 each)
    private readonly List<float[]> _embs = new();  // embeddings (96 each)
    private int _consumed;                          // samples already turned into mel frames

    public float LastScore { get; private set; }

    public OpenWakeWordDetector(string melPath, string embPath, string wakePath)
    {
        var opts = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
        _mel = new InferenceSession(melPath, opts);
        _emb = new InferenceSession(embPath, opts);
        _wake = new InferenceSession(wakePath, opts);
        _melIn = _mel.InputMetadata.Keys.First();
        _embIn = _emb.InputMetadata.Keys.First();
        _wakeIn = _wake.InputMetadata.Keys.First();
        var dims = _wake.InputMetadata[_wakeIn].Dimensions;
        WakeWindow = dims.Length >= 2 && dims[1] > 0 ? dims[1] : DefaultWakeWindow;
    }

    /// <summary>Embeddings the loaded classifier scores per prediction (16 for the stock models).</summary>
    public int Window => WakeWindow;

    public void Reset()
    {
        _raw.Clear(); _mels.Clear(); _embs.Clear();
        _consumed = 0; LastScore = 0;
    }

    /// <summary>Feed mic samples in [-1,1]. Returns the highest score this batch crossed.</summary>
    public float Accept(ReadOnlySpan<float> samples)
    {
        foreach (var s in samples) _raw.Add(s * 32767f); // openWakeWord melspec wants int16-scale

        var peak = 0f;
        while (_raw.Count - _consumed >= StepSamples)
        {
            StepOnce();
            _consumed += StepSamples;
            if (_embs.Count >= WakeWindow)
            {
                LastScore = RunWake();
                if (LastScore > peak) peak = LastScore;
            }
        }
        Trim();
        return peak;
    }

    private void StepOnce()
    {
        var end = _consumed + StepSamples;
        var start = end - (StepSamples + MelContext);
        var audio = new float[StepSamples + MelContext];
        for (var i = 0; i < audio.Length; i++)
        {
            var idx = start + i;
            audio[i] = idx >= 0 && idx < _raw.Count ? _raw[idx] : 0f; // left-pad early on
        }

        var input = new DenseTensor<float>(new[] { 1, audio.Length });
        for (var i = 0; i < audio.Length; i++) input[0, i] = audio[i];
        using var r = _mel.Run([NamedOnnxValue.CreateFromTensor(_melIn, input)]);
        var flat = r.First().AsTensor<float>().ToArray(); // [.., frames, 32] -> flat
        var frames = flat.Length / MelBins;

        // Append the last 8 mel frames (the ones the new 1280 samples produced),
        // applying openWakeWord's mel transform.
        for (var f = Math.Max(0, frames - MelFramesPerStep); f < frames; f++)
        {
            var mf = new float[MelBins];
            for (var b = 0; b < MelBins; b++) mf[b] = flat[f * MelBins + b] / 10f + 2f;
            _mels.Add(mf);
        }

        // One embedding per step once a full mel window exists.
        if (_mels.Count >= EmbWindow)
        {
            var win = new DenseTensor<float>(new[] { 1, EmbWindow, MelBins, 1 });
            var b0 = _mels.Count - EmbWindow;
            for (var i = 0; i < EmbWindow; i++)
                for (var b = 0; b < MelBins; b++)
                    win[0, i, b, 0] = _mels[b0 + i][b];
            using var er = _emb.Run([NamedOnnxValue.CreateFromTensor(_embIn, win)]);
            _embs.Add(er.First().AsTensor<float>().ToArray()); // 96-dim
        }
    }

    private float RunWake()
    {
        var t = new DenseTensor<float>(new[] { 1, WakeWindow, EmbDim });
        var b0 = _embs.Count - WakeWindow;
        for (var i = 0; i < WakeWindow; i++)
            for (var d = 0; d < EmbDim; d++)
                t[0, i, d] = _embs[b0 + i][d];
        using var r = _wake.Run([NamedOnnxValue.CreateFromTensor(_wakeIn, t)]);
        return r.First().AsTensor<float>().ToArray()[0];
    }

    private void Trim()
    {
        // Keep just enough raw history for the next window's left-context.
        var keepFrom = _consumed - MelContext;
        if (keepFrom > StepSamples)
        {
            _raw.RemoveRange(0, keepFrom);
            _consumed -= keepFrom;
        }
        if (_mels.Count > EmbWindow + MelFramesPerStep * WakeWindow + 16)
            _mels.RemoveRange(0, _mels.Count - (EmbWindow + MelFramesPerStep * WakeWindow + 16));
        if (_embs.Count > WakeWindow)
            _embs.RemoveRange(0, _embs.Count - WakeWindow);
    }

    public void Dispose()
    {
        _mel.Dispose(); _emb.Dispose(); _wake.Dispose();
    }
}
