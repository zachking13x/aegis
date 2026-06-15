namespace Aegis.Core.Activation;

/// <summary>Locates and (if needed) downloads the openWakeWord ONNX models — no key, no account.</summary>
public static class OpenWakeWordModels
{
    private const string BaseUrl = "https://github.com/dscripka/openWakeWord/releases/download/v0.5.1";
    private static readonly string[] Files = ["melspectrogram.onnx", "embedding_model.onnx", "hey_jarvis_v0.1.onnx"];

    private static string Dir => Path.Combine(AegisPaths.DataDir, "models");

    public static string MelPath => Path.Combine(Dir, "melspectrogram.onnx");
    public static string EmbPath => Path.Combine(Dir, "embedding_model.onnx");
    public static string WakePath => Path.Combine(Dir, "hey_jarvis_v0.1.onnx");

    public static bool Exist => Files.All(f => File.Exists(Path.Combine(Dir, f)));

    public static async Task DownloadAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(Dir);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        foreach (var f in Files)
        {
            var dest = Path.Combine(Dir, f);
            if (File.Exists(dest)) continue;
            var bytes = await http.GetByteArrayAsync($"{BaseUrl}/{f}", ct);
            await File.WriteAllBytesAsync(dest + ".partial", bytes, ct);
            File.Move(dest + ".partial", dest, overwrite: true);
        }
    }
}
