using System.IO;
using System.IO.Compression;

namespace Aegis.Core.Voice;

/// <summary>
/// TASK-VOICE-A: manages the LOCAL Piper neural TTS binary + voice models. Everything runs on-device:
/// the binary (piper.exe + bundled espeak-ng + onnxruntime) and the chosen voice model are downloaded
/// ONCE from GitHub/Hugging Face, then synthesis is fully offline — no account, no key, no per-use
/// network call, no cost. Lives under %APPDATA%\Aegis\piper.
/// </summary>
public static class PiperModels
{
    public static string Dir => Path.Combine(AegisPaths.DataDir, "piper");
    public static string ExePath => Path.Combine(Dir, "piper", "piper.exe"); // the zip extracts to a piper/ subfolder
    public static string VoicesDir => Path.Combine(Dir, "voices");

    public static bool BinaryInstalled => File.Exists(ExePath);

    private const string BinaryUrl =
        "https://github.com/rhasspy/piper/releases/download/2023.11.14-2/piper_windows_amd64.zip";

    /// <summary>The voices Marvin offers — clear, pleasant medium-quality models (~60MB each).</summary>
    public static readonly IReadOnlyList<(string Id, string Label)> Voices = new[]
    {
        ("en_GB-alan-medium", "Alan (British male) — Jarvis-like, neural"),
        ("en_GB-northern_english_male-medium", "Northern English male — neural"),
        ("en_US-ryan-medium", "Ryan (US male) — neural"),
        ("en_US-amy-medium", "Amy (US female, warm) — neural"),
        ("en_US-hfc_female-medium", "HFC Female (clear) — neural"),
        ("en_GB-alba-medium", "Alba (UK female, Scottish) — neural"),
    };

    public static string ModelPath(string voiceId) => Path.Combine(VoicesDir, voiceId + ".onnx");
    public static bool VoiceInstalled(string voiceId) => File.Exists(ModelPath(voiceId));

    /// <summary>Download + extract the piper binary if it isn't present yet (~20MB, one time).</summary>
    public static async Task EnsureBinaryAsync(CancellationToken ct = default)
    {
        if (BinaryInstalled) return;
        Directory.CreateDirectory(Dir);
        var zip = Path.Combine(Dir, "piper_bin.zip");
        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(8) })
        await using (var s = await http.GetStreamAsync(BinaryUrl, ct))
        await using (var f = File.Create(zip))
            await s.CopyToAsync(f, ct);
        ZipFile.ExtractToDirectory(zip, Dir, overwriteFiles: true);
        File.Delete(zip);
        if (!BinaryInstalled) throw new InvalidOperationException("Piper extracted but piper.exe wasn't where expected.");
    }

    /// <summary>Download a voice model (.onnx + .onnx.json) if not present (~60MB, one time per voice).</summary>
    public static async Task EnsureVoiceAsync(string voiceId, CancellationToken ct = default)
    {
        if (VoiceInstalled(voiceId)) return;
        Directory.CreateDirectory(VoicesDir);
        var (onnx, json) = VoiceUrls(voiceId);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(8) };
        await DownloadAsync(http, json, ModelPath(voiceId) + ".json", ct); // config first (small)
        await DownloadAsync(http, onnx, ModelPath(voiceId), ct);
    }

    /// <summary>The model's audio sample rate (from its .json), default 22050 for medium models.</summary>
    public static int SampleRate(string voiceId)
    {
        try
        {
            var json = File.ReadAllText(ModelPath(voiceId) + ".json");
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("audio", out var a) && a.TryGetProperty("sample_rate", out var sr))
                return sr.GetInt32();
        }
        catch { }
        return 22050;
    }

    private static (string onnx, string json) VoiceUrls(string voiceId)
    {
        // en_US-amy-medium -> en/en_US/amy/medium/en_US-amy-medium.onnx
        var parts = voiceId.Split('-');            // [en_US, amy, medium]
        var locale = parts[0];                     // en_US
        var lang = locale.Split('_')[0];           // en
        var name = parts[1];
        var quality = parts[2];
        var baseUrl = $"https://huggingface.co/rhasspy/piper-voices/resolve/main/{lang}/{locale}/{name}/{quality}/{voiceId}";
        return ($"{baseUrl}.onnx", $"{baseUrl}.onnx.json");
    }

    private static async Task DownloadAsync(HttpClient http, string url, string dest, CancellationToken ct)
    {
        await using var s = await http.GetStreamAsync(url, ct);
        await using var f = File.Create(dest);
        await s.CopyToAsync(f, ct);
    }
}
