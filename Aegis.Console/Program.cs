using Aegis.Core;
using Aegis.Core.Api;
using Aegis.Core.Memory;
using Aegis.Core.Routing;
using Aegis.Core.Secrets;
using Aegis.Core.Tools;
using Aegis.Core.Voice;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// Local-brain eval: before anything below opens the REAL memory store (the harness works on a throwaway copy).
// dotnet run -- --eval-local qwen3.5:9b [--tools core|all|picker] [--limit N] [--only cat]
if (args.Length >= 2 && args[0] == "--eval-local")
{
    await LocalEval.RunAsync(args[1..]);
    return;
}

var resolver = new AppResolver();
var launch = new LaunchAppTool(resolver);
var volume = new SetVolumeTool();
var media = new MediaControlTool();
var window = new WindowTool();
using var hardware = new HardwareMonitor();
var stats = new SystemStatsTool(hardware);
using var memory = new MemoryStore();

// Reminder forensics: was a reminder ever actually STORED, and was set_reminder ever CALLED?
// dotnet run -- --reminders
if (args.Length >= 1 && args[0] == "--reminders")
{
    var db = System.IO.Path.Combine(AegisPaths.DataDir, "reminders.db");
    Console.WriteLine($"reminders.db: {db}  (exists {System.IO.File.Exists(db)})");
    if (System.IO.File.Exists(db))
    {
        using var cn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Mode=ReadOnly;Pooling=False");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT id, text, due_utc, fired FROM reminders ORDER BY id";
        using var r = cmd.ExecuteReader();
        var n = 0;
        while (r.Read())
        {
            Console.WriteLine($"  #{r.GetInt64(0)}  fired={r.GetInt32(3)}  due_utc={r.GetString(2)}  :: {r.GetString(1)}");
            n++;
        }
        Console.WriteLine($"  total rows: {n}");
    }
    Console.WriteLine("--- action_log entries mentioning 'reminder' (was the TOOL ever called?) ---");
    var hits = memory.RecentActions(2000).Where(a => a.Tool.Contains("reminder", StringComparison.OrdinalIgnoreCase)
                                                  || a.Input.Contains("remind", StringComparison.OrdinalIgnoreCase)).ToList();
    foreach (var a in hits) Console.WriteLine($"  {a.Ts}  {a.Tool}  ok={a.Ok}  input={a.Input}");
    if (hits.Count == 0) Console.WriteLine("  (none — set_reminder was never called)");
    return;
}

// Memory health dump: what's actually persisted in memory.db (aliases/prefs/routines/lists/log/captures).
// dotnet run -- --memory-dump
if (args.Length >= 1 && args[0] == "--memory-dump")
{
    var aliases = memory.GetAliases();
    Console.WriteLine($"aliases ({aliases.Count}):");       foreach (var (k, v) in aliases) Console.WriteLine($"  {k} = {v}");
    var prefs = memory.GetPreferences();
    Console.WriteLine($"preferences ({prefs.Count}):");     foreach (var (k, v) in prefs) Console.WriteLine($"  {k} = {v}");
    var routines = memory.ListRoutines();
    Console.WriteLine($"routines ({routines.Count}): {string.Join(", ", routines)}");
    var lists = memory.GetListNames();
    Console.WriteLine($"lists ({lists.Count}):");            foreach (var l in lists) Console.WriteLine($"  {l}: {string.Join(", ", memory.GetList(l))}");
    var recent = memory.RecentActions(1000);
    Console.WriteLine($"action_log rows (cap 1000 shown): {recent.Count}");
    if (recent.Count > 0)
    {
        Console.WriteLine($"  newest: {recent[0].Ts}  {recent[0].Tool}");
        Console.WriteLine($"  oldest shown: {recent[^1].Ts}  {recent[^1].Tool}");
    }
    var caps = memory.RecentCaptures(1000);
    Console.WriteLine($"captures: {caps.Count}");
    var clusters = memory.RecentBootClusters(60);
    Console.WriteLine($"boot clusters (60d): {clusters.Count}");
    foreach (var (day, apps) in clusters) Console.WriteLine($"  {day}: {string.Join(", ", apps)}");
    return;
}

// TASK-38 diagnostic: why is/isn't the startup routine + prompt happening?
// dotnet run -- --startup-status
if (args.Length >= 1 && args[0] == "--startup-status")
{
    var routine = memory.GetRoutine("startup");
    Console.WriteLine($"startup routine: {(routine is null ? "(NONE — nothing to launch, no prompt)" : string.Join(" | ", routine))}");

    var clusters = memory.RecentBootClusters(14);
    Console.WriteLine($"boot clusters recorded (last 14 days): {clusters.Count}  [need {StartupLearner.MinDays}+ days for an offer]");
    foreach (var (day, apps) in clusters)
        Console.WriteLine($"  {day}: {string.Join(", ", apps)}");

    var dayCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    foreach (var (_, apps) in clusters)
        foreach (var app in apps.Distinct(StringComparer.OrdinalIgnoreCase))
            dayCounts[app] = dayCounts.GetValueOrDefault(app) + 1;
    var stable = dayCounts.Where(kv => kv.Value >= StartupLearner.MinDays).Select(kv => $"{kv.Key}({kv.Value}d)").ToList();
    Console.WriteLine($"stable cluster (apps on {StartupLearner.MinDays}+ days): {(stable.Count == 0 ? "(none yet)" : string.Join(", ", stable))}");

    var decision = memory.GetDecision("startup-cluster");
    Console.WriteLine($"learned decision: {(decision is { } d ? $"{d.Status} @ {d.Ts:yyyy-MM-dd}" : "(none)")}");
    return;
}

// Ground-truth: what does AEGIS's OWN code read as the remote token (vs a raw DPAPI decrypt)?
if (args.Length >= 1 && args[0] == "--token-check")
{
    var tok = Aegis.Core.Secrets.SecretStore.Get("remote_token");
    Console.WriteLine($"SecretStore.State = {Aegis.Core.Secrets.SecretStore.State}");
    Console.WriteLine($"remote_token via app code = {(string.IsNullOrEmpty(tok) ? "(EMPTY)" : tok)}");
    Console.WriteLine($"file = {System.IO.Path.Combine(AegisPaths.DataDir, "secrets.dat")}");
    return;
}

// Save/replace a named routine from the CLI: dotnet run -- --save-routine startup "open claude" "open vs"
if (args.Length >= 3 && args[0] == "--save-routine")
{
    var name = args[1];
    var steps = args.Skip(2).ToList();
    memory.SaveRoutine(name, steps);
    Console.WriteLine($"saved routine '{name}': {string.Join(" | ", steps)}");
    return;
}

// Offline router check: dotnet run -- --test-router "utterance"
if (args.Length >= 1 && args[0] == "--test-router")
{
    var testRouter = new LocalIntentRouter(resolver, volume, media, stats, memory, window, setDnd: _ => { });
    foreach (var utterance in args.Skip(1))
    {
        var hit = testRouter.TryMatch(utterance, out var routed);
        Console.WriteLine($"'{utterance}' -> {(hit ? $"ROUTED: {routed}" : "MISS (would hit API)")}");
    }
    return;
}

// Dump every hardware sensor LibreHardwareMonitor exposes (run elevated for CPU temp).
// dotnet run -- --dump-sensors
if (args.Length >= 1 && args[0] == "--dump-sensors")
{
    var computer = new LibreHardwareMonitor.Hardware.Computer
    { IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true, IsMotherboardEnabled = true };
    computer.Open();
    void Dump(LibreHardwareMonitor.Hardware.IHardware hw, string indent)
    {
        hw.Update();
        Console.WriteLine($"{indent}== {hw.HardwareType}: {hw.Name} ==");
        foreach (var s in hw.Sensors)
            Console.WriteLine($"{indent}  [{s.SensorType}] {s.Name} = {(s.Value.HasValue ? s.Value.Value.ToString("0.##") : "null")}");
        foreach (var sub in hw.SubHardware) Dump(sub, indent + "  ");
    }
    foreach (var hw in computer.Hardware) Dump(hw, "");
    computer.Close();
    return;
}

// Read-only peek at FocusLens's real DailySummaries for the last 5 days.
// dotnet run -- --focuslens
if (args.Length >= 1 && args[0] == "--focuslens")
{
    var fl = new Aegis.Core.FocusLens.FocusLensReader();
    Console.WriteLine($"db exists: {fl.DatabaseExists}");
    for (var i = 0; i < 5; i++)
    {
        var d = DateOnly.FromDateTime(DateTime.Now).AddDays(-i);
        var day = fl.Day(d);
        Console.WriteLine(day is null
            ? $"{d}: (no row)"
            : $"{d}: score={day.FocusScore} prod={day.ProductiveSeconds}s dist={day.DistractingSeconds}s switches={day.SwitchCount} deepBlocks={day.DeepWorkBlocks}");
    }
    return;
}

// Offline STT round-trip: synthesize speech with Windows TTS, transcribe with
// Whisper — validates the R3 resampler + model + (CUDA) runtime without a mic.
// dotnet run -- --test-stt "phrase to speak and transcribe"
if (args.Length >= 1 && args[0] == "--test-stt")
{
    var phrase = args.Length > 1 ? args[1] : "open epic games and what is my GPU temperature";

    if (!Aegis.Core.Stt.WhisperStt.ModelExists)
    {
        Console.WriteLine("Downloading Whisper model...");
        await Aegis.Core.Stt.WhisperStt.DownloadModelAsync(
            new Progress<double>(p => Console.Write($"\r{p:P0}   ")));
        Console.WriteLine();
    }

    using var synth = new System.Speech.Synthesis.SpeechSynthesizer();
    using var wav = new MemoryStream();
    synth.SetOutputToWaveStream(wav);
    synth.Speak(phrase);
    wav.Position = 0;

    using var reader = new NAudio.Wave.WaveFileReader(wav);
    var rawPcm = new byte[reader.Length];
    var totalRead = 0;
    while (totalRead < rawPcm.Length)
    {
        var read = reader.Read(rawPcm, totalRead, rawPcm.Length - totalRead);
        if (read == 0) break;
        totalRead += read;
    }
    var samples = Aegis.Core.Audio.Resampler.To16kMonoFloat(rawPcm, reader.WaveFormat);
    Console.WriteLine($"spoke: \"{phrase}\" ({reader.WaveFormat} -> {samples.Length} samples @16k)");

    using var stt = new Aegis.Core.Stt.WhisperStt();
    var (text, ms) = await stt.TranscribeAsync(samples);
    Console.WriteLine($"heard: \"{text}\"");
    Console.WriteLine($"transcription: {ms}ms (budget: <800ms for a 4s utterance)");
    return;
}

// TASK-29 latency check: dotnet run -- --test-eleven "text to speak"
// Reads the ElevenLabs key from ELEVENLABS_API_KEY or SecretStore; measures send->first audio.
if (args.Length >= 1 && args[0] == "--test-eleven")
{
    var text = args.Length > 1 ? args[1] : "AEGIS online. Premium voice latency check.";
    var elevenKey = Environment.GetEnvironmentVariable("ELEVENLABS_API_KEY")
                    ?? SecretStore.Get("elevenlabs_api_key");
    if (string.IsNullOrWhiteSpace(elevenKey))
    {
        Console.WriteLine("No ElevenLabs key (set ELEVENLABS_API_KEY or store via the app first).");
        return;
    }
    var voiceId = Environment.GetEnvironmentVariable("ELEVENLABS_VOICE_ID") ?? "21m00Tcm4TlvDq8ikWAM";
    using var eleven = new ElevenLabsTts(elevenKey, voiceId);
    var sw = System.Diagnostics.Stopwatch.StartNew();
    long firstAudioMs = -1;
    eleven.SpeakingStarted += () => { firstAudioMs = sw.ElapsedMilliseconds; };

    static async IAsyncEnumerable<string> Lines(string t)
    {
        foreach (var s in t.Split(['.', '!', '?'], StringSplitOptions.RemoveEmptyEntries))
        { yield return s.Trim() + "."; await Task.CompletedTask; }
    }
    await eleven.SpeakAsync(Lines(text), CancellationToken.None);
    Console.WriteLine($"first audio {firstAudioMs}ms (target <1500ms) | total {sw.ElapsedMilliseconds}ms");
    return;
}

// Store analytics setup: dotnet run -- --store-config   (S1-2: paste creds into ready code)
if (args.Length >= 1 && args[0] == "--store-config")
{
    Console.Write("Azure AD Directory (tenant) ID: ");
    var tenant = Console.ReadLine()?.Trim();
    Console.Write("Application (client) ID: ");
    var clientId = Console.ReadLine()?.Trim();
    Console.Write("Client secret VALUE (hidden): ");
    var secret = ReadSecret();
    if (!string.IsNullOrWhiteSpace(tenant)) SecretStore.Set(Aegis.Core.Store.StoreReportTool.TenantKey, tenant);
    if (!string.IsNullOrWhiteSpace(clientId)) SecretStore.Set(Aegis.Core.Store.StoreReportTool.ClientIdKey, clientId);
    if (!string.IsNullOrWhiteSpace(secret)) SecretStore.Set(Aegis.Core.Store.StoreReportTool.ClientSecretKey, secret);

    var map = new Dictionary<string, string>();
    Console.WriteLine("App name → Store ID pairs (blank name to finish). Store ID is the 12-char product ID, e.g. 9NBLGGH....");
    while (true)
    {
        Console.Write("  app name: ");
        var name = Console.ReadLine()?.Trim();
        if (string.IsNullOrWhiteSpace(name)) break;
        Console.Write("  store id: ");
        var id = Console.ReadLine()?.Trim();
        if (!string.IsNullOrWhiteSpace(id)) map[name] = id;
    }
    if (map.Count > 0)
        SecretStore.Set(Aegis.Core.Store.StoreReportTool.AppMapKey,
            System.Text.Json.JsonSerializer.Serialize(map));
    Console.WriteLine("Stored (DPAPI). Run --test-store to verify.");
    return;
}

// Store analytics verify: dotnet run -- --test-store [app] [period] [raw]
if (args.Length >= 1 && args[0] == "--test-store")
{
    var appName = args.Length > 1 ? args[1] : "";
    var period = args.Length > 2 ? args[2] : "month";
    var dumpRaw = args.Contains("raw");

    var tenant = SecretStore.Get(Aegis.Core.Store.StoreReportTool.TenantKey);
    var clientId = SecretStore.Get(Aegis.Core.Store.StoreReportTool.ClientIdKey);
    var secret = SecretStore.Get(Aegis.Core.Store.StoreReportTool.ClientSecretKey);
    if (tenant is null || clientId is null || secret is null) { Console.WriteLine("Run --store-config first."); return; }

    var (label, start, end) = Aegis.Core.Store.StoreReportTool.ParsePeriod(period);
    var mapJson = SecretStore.Get(Aegis.Core.Store.StoreReportTool.AppMapKey) ?? "{}";
    var map = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(mapJson) ?? new();
    var storeId = appName.Length > 0 && map.ContainsKey(appName) ? map[appName]
                : map.Values.FirstOrDefault();
    if (storeId is null) { Console.WriteLine($"No Store ID for '{appName}'. Configured: {string.Join(", ", map.Keys)}"); return; }

    var storeClient = new Aegis.Core.Store.StoreAnalyticsClient(tenant, clientId, secret);
    Console.WriteLine($"Querying {storeId} for {label} ({start:yyyy-MM-dd}..{end:yyyy-MM-dd})...");
    if (dumpRaw)
        foreach (var ep in new[] { "appacquisitions", "ratings", "reviews" })
        {
            try
            {
                var raw = (await storeClient.GetRawAsync(ep, storeId, start, end)).Trim();
                Console.WriteLine($"\n=== {ep} ===\n{raw[..Math.Min(2000, raw.Length)]}");
            }
            catch (Exception ex) { Console.WriteLine($"{ep} ERROR: {ex.Message}"); }
        }
    var report = await storeClient.GetReportAsync(appName.Length > 0 ? appName : "app", storeId, label, start, end);
    Console.WriteLine("\n" + report.ToSummary());
    return;
}

// Wake-word check: dotnet run -- --test-wake   (TTS "hey jarvis" vs a control, through openWakeWord)
if (args.Length >= 1 && args[0] == "--test-wake")
{
    if (!Aegis.Core.Activation.OpenWakeWordModels.Exist)
    {
        Console.WriteLine("Downloading openWakeWord models...");
        await Aegis.Core.Activation.OpenWakeWordModels.DownloadAsync();
    }

    static float[] Synthesize(string text)
    {
        using var synth = new System.Speech.Synthesis.SpeechSynthesizer();
        using var wav = new MemoryStream();
        synth.SetOutputToWaveStream(wav);
        synth.Speak(text);
        wav.Position = 0;
        using var reader = new NAudio.Wave.WaveFileReader(wav);
        var raw = new byte[reader.Length];
        var read = 0; int n;
        while (read < raw.Length && (n = reader.Read(raw, read, raw.Length - read)) > 0) read += n;
        return Aegis.Core.Audio.Resampler.To16kMonoFloat(raw, reader.WaveFormat);
    }

    static float PeakScore(float[] phrase)
    {
        // ~1.7s warmup silence so the 16-embedding window fills before the phrase.
        var stream = new float[16000 * 17 / 10 + phrase.Length + 16000 / 3];
        Array.Copy(phrase, 0, stream, 16000 * 17 / 10, phrase.Length);
        using var det = new Aegis.Core.Activation.OpenWakeWordDetector(
            Aegis.Core.Activation.OpenWakeWordModels.MelPath,
            Aegis.Core.Activation.OpenWakeWordModels.EmbPath,
            Aegis.Core.Activation.OpenWakeWordModels.WakePath);
        var peak = 0f;
        const int chunk = 1280;
        for (var i = 0; i < stream.Length; i += chunk)
        {
            var len = Math.Min(chunk, stream.Length - i);
            var s = det.Accept(stream.AsSpan(i, len));
            if (s > peak) peak = s;
        }
        return peak;
    }

    Console.WriteLine($"'hey jarvis'        peak score: {PeakScore(Synthesize("hey jarvis")):0.000}");
    Console.WriteLine($"'what time is it'   peak score: {PeakScore(Synthesize("what time is it")):0.000}  (control)");
    Console.WriteLine("(detection threshold is 0.5 — wake phrase should be well above, control well below)");
    return;
}

// Custom wake-model check on real recordings, through the SAME streaming detector the app uses:
// dotnet run -- --test-wake-files <model.onnx> <threshold> <dir> [dir...]
// Scores every .wav per folder (peak score) — e.g. Zach's "Hey Marvin" takes vs his negatives vs held-out speech.
if (args.Length >= 4 && args[0] == "--test-wake-files")
{
    var model = args[1];
    var thr = float.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture);
    int wakeWindow;
    using (var probe = new Aegis.Core.Activation.OpenWakeWordDetector(
               Aegis.Core.Activation.OpenWakeWordModels.MelPath, Aegis.Core.Activation.OpenWakeWordModels.EmbPath, model))
        wakeWindow = probe.Window;
    Console.WriteLine($"model={Path.GetFileName(model)}  window={wakeWindow} embeddings  threshold={thr}");

    float Peak(string wavPath)
    {
        float[] clip;
        using (var reader = new NAudio.Wave.WaveFileReader(wavPath))
        {
            var raw = new byte[reader.Length];
            var read = 0; int n;
            while (read < raw.Length && (n = reader.Read(raw, read, raw.Length - read)) > 0) read += n;
            clip = Aegis.Core.Audio.Resampler.To16kMonoFloat(raw, reader.WaveFormat);
        }
        // Warm-up silence long enough to fill the mel + embedding windows for THIS model's window, then a short tail.
        var warm = (76 + 8 * wakeWindow) * 160 + 1280;
        var stream = new float[warm + clip.Length + 8000];
        Array.Copy(clip, 0, stream, warm, clip.Length);
        using var det = new Aegis.Core.Activation.OpenWakeWordDetector(
            Aegis.Core.Activation.OpenWakeWordModels.MelPath, Aegis.Core.Activation.OpenWakeWordModels.EmbPath, model);
        var peak = 0f;
        for (var i = 0; i < stream.Length; i += 1280)
            peak = Math.Max(peak, det.Accept(stream.AsSpan(i, Math.Min(1280, stream.Length - i))));
        return peak;
    }

    foreach (var dir in args.Skip(3))
    {
        var files = Directory.GetFiles(dir, "*.wav").OrderBy(f => f).ToArray();
        var scores = files.Select(Peak).ToArray();
        var sorted = scores.OrderBy(s => s).ToArray();
        var hits = scores.Count(s => s >= thr);
        Console.WriteLine($"\n{dir}\n  n={scores.Length}  min={sorted[0]:0.000}  median={sorted[sorted.Length / 2]:0.000}  " +
                          $"max={sorted[^1]:0.000}  >=threshold: {hits}/{scores.Length}");
    }
    return;
}

// What's actually on a set of recordings: dotnet run -- --transcribe-wavs <file.wav|dir> [...]
// Whisper text + length/loudness/speech-onset, to tell a bad take (clipped, quiet, late start) from a model miss.
if (args.Length >= 2 && args[0] == "--transcribe-wavs")
{
    if (!Aegis.Core.Stt.WhisperStt.ModelExists) { Console.WriteLine("Whisper model missing."); return; }
    using var stt = new Aegis.Core.Stt.WhisperStt();
    var files = args.Skip(1).SelectMany(p => Directory.Exists(p)
        ? Directory.GetFiles(p, "*.wav").OrderBy(f => f).ToArray()
        : new[] { p });
    foreach (var f in files)
    {
        float[] s;
        using (var r = new NAudio.Wave.WaveFileReader(f))
        {
            var raw = new byte[r.Length]; var read = 0; int n;
            while (read < raw.Length && (n = r.Read(raw, read, raw.Length - read)) > 0) read += n;
            s = Aegis.Core.Audio.Resampler.To16kMonoFloat(raw, r.WaveFormat);
        }
        var peak = s.Length == 0 ? 0 : s.Max(Math.Abs);
        var rms = s.Length == 0 ? 0 : Math.Sqrt(s.Average(v => (double)v * v));
        // Speech onset/offset: first/last 20 ms frame whose RMS clears 10% of the take's peak.
        int frame = 320, on = -1, off = -1;
        for (var i = 0; i + frame <= s.Length; i += frame)
        {
            double e = 0; for (var j = i; j < i + frame; j++) e += s[j] * s[j];
            if (Math.Sqrt(e / frame) > peak * 0.1) { if (on < 0) on = i; off = i + frame; }
        }
        var (text, _) = await stt.TranscribeAsync(s);
        Console.WriteLine($"{Path.GetFileName(f),-18} len={s.Length / 16000.0:0.00}s peak={peak:0.00} rms={rms:0.000} " +
                          $"speech={(on < 0 ? "none" : $"{on / 16000.0:0.00}-{off / 16000.0:0.00}s")}  \"{text.Trim()}\"");
    }
    return;
}

// Mic diagnostic: dotnet run -- --test-mic   (records 3s through the real PTT path)
if (args.Length >= 1 && args[0] == "--test-mic")
{
    Console.WriteLine("--- capture devices ---");
    foreach (var (id, name) in Aegis.Core.Audio.MicCapture.ListDevices())
        Console.WriteLine($"  {name}");

    using var mic = new Aegis.Core.Audio.MicCapture();
    var samples = new List<float>();
    float peak = 0;
    var frames = 0;
    mic.FrameAvailable += f => { lock (samples) { samples.AddRange(f); } frames++; };
    mic.Level += rms => { if (rms > peak) peak = rms; };

    Console.WriteLine("Recording 3s — SPEAK NOW...");
    mic.Start();
    await Task.Delay(3000);
    mic.Stop();

    float[] captured;
    lock (samples) captured = [.. samples];
    Console.WriteLine($"frames={frames}  samples={captured.Length} ({captured.Length / 16000.0:0.0}s)  peakRMS={peak:0.0000}");
    if (peak < 0.005f)
        Console.WriteLine("⚠ Near-silence. Mic isn't delivering audio — check the device AND Windows " +
                          "Settings → Privacy → Microphone → 'Let desktop apps access your microphone'.");

    if (captured.Length > 4800 && Aegis.Core.Stt.WhisperStt.ModelExists)
    {
        using var stt = new Aegis.Core.Stt.WhisperStt();
        var (text, ms) = await stt.TranscribeAsync(captured);
        Console.WriteLine($"transcript ({ms}ms): \"{text}\"");
    }
    return;
}

// TASK-39 winget check: dotnet run -- --test-winget  (verifies the parser + game filter)
if (args.Length >= 1 && args[0] == "--test-winget")
{
    var updates = await new WingetUpdates().CheckAsync();
    Console.WriteLine($"{updates.Count} non-game update(s):");
    foreach (var u in updates)
        Console.WriteLine($"  {u.Name} [{u.Id}] {u.Current} -> {u.Available}");
    return;
}

Console.WriteLine("AEGIS — console harness. Type a command, 'exit' to quit.");

// TASK-15: key lives DPAPI-encrypted under %APPDATA%\Aegis, never in source.
// Env var takes precedence so test runs don't touch the stored key.
var apiKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")
             ?? SecretStore.Get("anthropic_api_key");
if (string.IsNullOrWhiteSpace(apiKey))
{
    Console.Write("First run — paste your Anthropic API key (input hidden): ");
    apiKey = ReadSecret();
    if (string.IsNullOrWhiteSpace(apiKey))
    {
        Console.WriteLine("No key, no brain. Exiting.");
        return;
    }
    SecretStore.Set("anthropic_api_key", apiKey);
    Console.WriteLine("Stored (DPAPI, current user only).");
}

var usage = new UsageLogger(AegisPaths.DataDir);
var guard = new SpendGuard(usage);
var client = new AnthropicClient(apiKey, usage);

var confirmGate = new Aegis.Core.Confirm.ConfirmationGate(memory, (p, _) =>
{
    Console.WriteLine($"[CONFIRM] {p.Title}");
    foreach (var f in p.Fields) Console.WriteLine($"  {f.Name}: {f.Value}");
    if (p.Body is not null) Console.WriteLine($"  Body: {p.Body}");
    Console.Write("Approve? (y/N): ");
    var ok = Console.ReadLine()?.Trim().ToLowerInvariant() is "y" or "yes";
    return Task.FromResult(new Aegis.Core.Confirm.ConfirmOutcome(
        ok ? Aegis.Core.Confirm.ConfirmDecision.Approved : Aegis.Core.Confirm.ConfirmDecision.Cancelled, p));
});

var tools = new ToolRegistry(memory);
tools.Register(launch);
tools.Register(volume);
tools.Register(media);
tools.Register(window);
tools.Register(new PowerTool(confirmGate));
tools.Register(stats);
tools.Register(new CloseAppTool(confirmGate));
tools.Register(new RestartAppTool(resolver));
tools.Register(new OpenUrlTool(memory));
tools.Register(new CheckUpdatesTool(new WingetUpdates()));
tools.Register(new ApplyUpdateTool(new WingetUpdates(), confirmGate));
tools.Register(new InstallAppTool(new WingetUpdates(), confirmGate));
tools.Register(new UninstallAppTool(new WingetUpdates(), confirmGate));
tools.Register(new ReadFileTool());
tools.Register(new ListDirectoryTool());
tools.Register(new WriteFileTool(confirmGate));
tools.Register(new EditFileTool(confirmGate));          // surgical code edits → gated
tools.Register(new DeleteFileTool(confirmGate));
var reminderStore = new Aegis.Core.Reminders.ReminderStore();
tools.Register(new Aegis.Core.Reminders.SetReminderTool(reminderStore));
tools.Register(new Aegis.Core.Reminders.ListRemindersTool(reminderStore));
tools.Register(new Aegis.Core.Reminders.CancelReminderTool(reminderStore));
var timerStore = new Aegis.Core.Timers.TimerStore();                 // TASK-LIFE4
tools.Register(new Aegis.Core.Timers.SetTimerTool(timerStore));
tools.Register(new Aegis.Core.Timers.TimerStatusTool(timerStore));
tools.Register(new Aegis.Core.Timers.CancelTimerTool(timerStore));
tools.Register(new Aegis.Core.Diag.SelfReportTool(new Aegis.Core.Diag.DiagnosticsStore(), memory, usage));
var flReader = new Aegis.Core.FocusLens.FocusLensReader();
tools.Register(new Aegis.Core.FocusLens.FocusLensReportTool(flReader));
tools.Register(new Aegis.Core.Briefing.DailyBriefingTool(
    new Aegis.Core.Briefing.BriefingComposer(hardware, new Aegis.Core.Diag.DiagnosticsStore(), memory, usage, flReader),
    reminderStore, memory));
tools.Register(new Aegis.Core.Store.StoreReportTool());
tools.Register(new ListsTool(memory));                  // TASK-LIFE2 named lists
tools.Register(new WeatherTool(new Aegis.Core.WeatherService())); // auto-located weather + forecast
tools.Register(new Aegis.Core.Notify.NotifyPhoneTool()); // phone push (Pushover)
tools.Register(new Aegis.Core.Schedule.ScheduleTool(memory)); // weekly schedule
tools.Register(new Aegis.Core.Household.AnnaHomeTool(memory));   // TASK-ANNA1
tools.Register(new Aegis.Core.Household.AnnaUpdateTool(memory)); // TASK-ANNA2/3/4
tools.Register(new RememberAliasTool(memory));
tools.Register(new RememberPreferenceTool(memory));
tools.Register(new SaveRoutineTool(memory));
tools.Register(new RecallTool(memory));
tools.Register(new Aegis.Core.Memory.RecallConversationTool(new Aegis.Core.Memory.ConversationStore())); // search past chats
tools.Register(new RecentActionsTool(memory));
tools.Register(new ForgetTool(memory));
tools.Register(new UndoLastTool(memory));               // "undo that" — revert the last saved change
var startupLearner = new StartupLearner(memory);
tools.Register(new SaveStartupRoutineTool(startupLearner));
tools.Register(new DismissStartupRoutineTool(startupLearner));
tools.Register(new Aegis.Core.Confirm.ConfirmSelfTestTool(confirmGate));

var liveContext = new LiveContext();
var router = new LocalIntentRouter(resolver, volume, media, stats, memory, window,
    setDnd: _ => { }, openUrl: new OpenUrlTool(memory));

// Parity with the App composition root for the new MODES/SEARCH/CLIP tools (move_window is WPF-only).
var fileIndex = new FileIndex(FileIndex.DefaultRoots);
tools.Register(new QueryHistoryTool(memory, flReader)); // TASK-INT1
tools.Register(new DevTool(confirmGate));               // TASK-INT4
tools.Register(new Aegis.Core.Dev.CodeTool(confirmGate)); // coding agent: overview/search/build/test, versatile
tools.Register(new EnterGameModeTool(resolver));
tools.Register(new FindFileTool(fileIndex));
tools.Register(new LocateFileTool(fileIndex));
tools.Register(new CaptureClipboardTool(memory, () => null));
tools.Register(new ListCapturesTool(memory));
tools.Register(new Aegis.Core.Backup.BackupTool());     // export/list local backups
tools.Register(new RememberSkillTool(memory));          // learning: record HOW it did a reusable task
tools.Register(new RecallSkillTool(memory));            // learning: recall a procedure before doing it
tools.Register(new RecordCorrectionTool(memory));       // correction loop: learn from a mistake, don't repeat it
tools.Register(new RecordTool(memory));                 // notes / decisions / ideas
tools.Register(new ContactTool(memory));                // people & businesses
tools.Register(new HabitTool(memory));                  // wellness check-ins (tracker only)
tools.Register(new FinanceTool(memory));                // bills/subscriptions/spending (no banking)
tools.Register(new TravelTool(memory));                 // trips + packing lists
tools.Register(new Aegis.Core.Documents.DocumentTool()); // read local docs
var modes = new ModeManager(memory, cmd => { var ok = router.TryMatch(cmd, out var r); return (ok, r); });
tools.Register(new ManageModesTool(modes));

var brain = new Brain(client, tools, guard, resolver, memory, liveContext, usage);

// Live SSE check: dotnet run -- --test-stream "prompt" (prints chunked sentences, no audio)
if (args.Length >= 1 && args[0] == "--test-stream")
{
    var prompt = args.Length > 1 ? args[1] : "Say two short sentences about anything.";
    var chunker = new SentenceChunker();
    var streamWatch = System.Diagnostics.Stopwatch.StartNew();
    long firstDeltaMs = -1;

    await foreach (var delta in brain.ConverseStreamAsync(prompt))
    {
        if (firstDeltaMs < 0) firstDeltaMs = streamWatch.ElapsedMilliseconds;
        foreach (var sentence in chunker.Push(delta))
            Console.WriteLine($"[SENTENCE @{streamWatch.ElapsedMilliseconds}ms] {sentence}");
    }
    foreach (var sentence in chunker.Flush())
        Console.WriteLine($"[SENTENCE @{streamWatch.ElapsedMilliseconds}ms] {sentence}");

    Console.WriteLine($"first delta {firstDeltaMs}ms | total {streamWatch.ElapsedMilliseconds}ms | turn ${usage.LastTurnCost:0.######}");
    return;
}

Console.WriteLine($"Spend today: ${usage.CostToday():0.####} | this month: ${usage.CostThisMonth():0.####}");
Console.WriteLine();

while (true)
{
    Console.Write("you> ");
    var line = Console.ReadLine();
    if (line is null) break;
    line = line.Trim().Trim('\uFEFF'); // piped stdin can carry a UTF-8 BOM
    if (line.Length == 0) continue;
    if (line is "exit" or "quit") break;

    if (line == "spend")
    {
        Console.WriteLine($"aegis> Today ${usage.CostToday():0.####}, month ${usage.CostThisMonth():0.####}.");
        continue;
    }

    // D3: deterministic commands never hit the API.
    if (router.TryMatch(line, out var ack))
    {
        Console.WriteLine($"aegis> {ack}");
        brain.LastCommand = line;
        continue;
    }

    try
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var reply = await brain.ConverseAsync(line);
        sw.Stop();
        Console.WriteLine($"aegis> {reply}");
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine($"       [{sw.ElapsedMilliseconds}ms | turn ${usage.LastTurnCost:0.######} | today ${usage.CostToday():0.####}]");
        Console.ResetColor();
        brain.LastCommand = line;
    }
    catch (AnthropicApiException ex)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine($"aegis> {ex.Message}");
        Console.ResetColor();
    }
}

// TASK-00: key entry must never echo. Falls back to ReadLine when stdin is
// redirected (piped test runs) because ReadKey throws there.
static string? ReadSecret()
{
    if (Console.IsInputRedirected) return Console.ReadLine()?.Trim();

    var sb = new System.Text.StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) { Console.WriteLine(); break; }
        if (key.Key == ConsoleKey.Backspace)
        {
            if (sb.Length > 0) { sb.Length--; Console.Write("\b \b"); }
            continue;
        }
        if (!char.IsControl(key.KeyChar)) { sb.Append(key.KeyChar); Console.Write('*'); }
    }
    return sb.ToString().Trim();
}
