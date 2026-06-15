using System.Diagnostics;
using Whisper.net;

namespace Aegis.Core.Stt;

/// <summary>
/// TASK-31: local Whisper. base.en first; promote to small.en only if a stopwatch
/// on real commands demands it. CUDA runtime is referenced, so the RTX card is used
/// when available, with automatic CPU fallback.
/// </summary>
public sealed class WhisperStt : IDisposable
{
    private const string ModelFile = "ggml-base.en.bin";
    private const string ModelUrl =
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/" + ModelFile;

    public static string ModelPath =>
        Path.Combine(AegisPaths.DataDir, "models", ModelFile);

    public static bool ModelExists => File.Exists(ModelPath);

    private readonly object _lock = new();
    private WhisperFactory? _factory;
    private WhisperProcessor? _processor;

    public static async Task DownloadModelAsync(IProgress<double>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ModelPath)!);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        using var resp = await http.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        var total = resp.Content.Headers.ContentLength ?? -1;
        var tempPath = ModelPath + ".partial";
        await using (var file = File.Create(tempPath))
        await using (var stream = await resp.Content.ReadAsStreamAsync(ct))
        {
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                if (total > 0) progress?.Report((double)done / total);
            }
        }
        File.Move(tempPath, ModelPath, overwrite: true);
    }

    /// <summary>Load the model off the hot path so the first PTT isn't slow.</summary>
    public Task PrewarmAsync() => Task.Run(EnsureLoaded);

    /// <summary>Transcribe 16kHz mono float samples. Returns text + elapsed ms.</summary>
    public async Task<(string Text, long Ms)> TranscribeAsync(float[] samples16k, CancellationToken ct = default)
    {
        EnsureLoaded();
        var sw = Stopwatch.StartNew();
        var text = new System.Text.StringBuilder();
        await foreach (var segment in _processor!.ProcessAsync(samples16k, ct))
            text.Append(segment.Text);
        sw.Stop();

        // Whisper emits bracketed non-speech annotations like [BLANK_AUDIO]/(door slams).
        var cleaned = text.ToString().Trim();
        if (cleaned.StartsWith('[') || cleaned.StartsWith('('))
            cleaned = "";
        return (cleaned, sw.ElapsedMilliseconds);
    }

    private void EnsureLoaded()
    {
        if (_processor is not null) return;
        lock (_lock)
        {
            if (_processor is not null) return;
            if (!ModelExists)
                throw new FileNotFoundException(
                    $"Whisper model missing at {ModelPath} — download it first.", ModelPath);
            _factory = WhisperFactory.FromPath(ModelPath);
            _processor = _factory.CreateBuilder().WithLanguage("en").Build();
        }
    }

    public void Dispose()
    {
        _processor?.Dispose();
        _factory?.Dispose();
    }
}
