using System.Diagnostics;
using System.Threading.Channels;
using Aegis.Core.Activation;
using Aegis.Core.Api;
using Aegis.Core.Audio;
using Aegis.Core.Memory;
using Aegis.Core.Routing;
using Aegis.Core.Stt;
using Aegis.Core.Voice;

namespace Aegis.Core;

public enum AssistantState { Idle, Listening, Transcribing, Thinking, Speaking }

/// <summary>
/// TASK-32: the single owner of conversation state. Everything — typed input, PTT,
/// wake word — funnels through here; the window and HUD are views subscribing to
/// events (one source of truth, two views — TASK-36).
/// </summary>
public sealed class ConversationController : IDisposable
{
    // ---- events (fire on worker threads — subscribers marshal to UI; R5) ----
    public event Action<AssistantState>? StateChanged;
    public event Action<string>? Heard;          // STT transcript echo (TASK-32 telemetry rule)
    public event Action<string>? UserText;       // input entering the pipeline
    public event Action<string>? AssistantDelta; // streaming response text
    public event Action<string>? LocalReply;     // router (zero-token) responses
    public event Action<string>? StatusLine;     // latency/cost telemetry
    public event Action<string>? Error;
    public event Action<float>? MicLevel;        // HUD waveform
    public event Action<float>? TtsAmplitude;    // HUD speaking glow
    public event Action<string>? Proactive;      // TASK-17b unsolicited (opt-in) suggestion

    public AssistantState State { get; private set; } = AssistantState.Idle;
    public bool IsDnd { get; set; }
    public bool SpeakEnabled { get; set; } = true;

    // Serializes brain access — the message history isn't thread-safe, and a phone
    // turn must not interleave with a voice turn (TASK-19R).
    private readonly SemaphoreSlim _turnGate = new(1, 1);

    public sealed record RemoteResult(
        string Reply, bool ConfirmRequired, string? Action, Confirm.ActionPayload? Payload = null);

    private readonly MicCapture _mic;
    private readonly WhisperStt _stt;
    private readonly Brain _brain;
    private readonly LocalIntentRouter _router;
    private readonly ITtsEngine _tts;
    private readonly UsageLogger _usage;

    private readonly object _stateLock = new();
    private CancellationTokenSource? _turnCts;
    private List<float>? _recording;
    private bool _wakeWordWantsMic;
    private WakeWordSource? _wakeWord;

    // Endpointer (wake-word path only — PTT's boundary is the key release)
    private const float SilenceRmsThreshold = 0.012f;

    // TASK-L1/L2: tunable from VoiceView so Zach can dial them to his mic/room/voice.
    // SilenceTolerance: continuous silence before a turn is "done" (don't cut off mid-sentence
    // pauses). MaxListen: hard cap on a single utterance. WakeThreshold: wake-word sensitivity.
    // All apply to BOTH the wake-word command path and the F4 follow-up path.
    public TimeSpan SilenceTolerance { get; set; } = TimeSpan.FromMilliseconds(1300);
    public TimeSpan MaxListen { get; set; } = TimeSpan.FromSeconds(12);

    private float _wakeThreshold = 0.4f;
    public float WakeThreshold
    {
        get => _wakeThreshold;
        set { _wakeThreshold = value; if (_wakeWord is not null) _wakeWord.Threshold = value; }
    }
    private long _lastLoudTimestamp;
    private long _captureStartTimestamp;
    private bool _endpointerActive;

    // TASK-F4: only AEGIS-initiated questions open the follow-up mic (a trailing '?').
    internal static bool EndsWithQuestion(string reply) => reply.TrimEnd().EndsWith('?');

    // TASK-F4 conversational follow-up: after AEGIS asks a question, open the mic for the
    // reply with NO wake word/PTT — but time-boxed and never while it's still speaking.
    private bool _followUpListen;
    private bool _hasSpoken;
    private TimeSpan _speechGrace;
    private bool _pendingFollowUp;
    private static readonly TimeSpan FollowUpGrace = TimeSpan.FromSeconds(6); // wait for the answer to start

    private readonly ProactiveRecall? _proactive;
    private readonly StartupLearner? _startupLearner;
    private readonly Diag.DiagnosticsStore? _diag;   // TASK-T1 self-telemetry (report only)
    private bool _captureFromWake;                    // last capture came from the wake word?
    private bool _healthFlagged;                      // proactive health surfaced this session?

    public ConversationController(
        MicCapture mic, WhisperStt stt, Brain brain, LocalIntentRouter router,
        ITtsEngine tts, UsageLogger usage, ProactiveRecall? proactive = null,
        StartupLearner? startupLearner = null, Diag.DiagnosticsStore? diag = null)
    {
        _mic = mic;
        _stt = stt;
        _brain = brain;
        _router = router;
        _tts = tts;
        _usage = usage;
        _proactive = proactive;
        _startupLearner = startupLearner;
        _diag = diag;

        _mic.FrameAvailable += OnMicFrame;
        _mic.Level += level => MicLevel?.Invoke(level);
        _tts.Amplitude += amplitude => TtsAmplitude?.Invoke(amplitude);
    }

    // ---------- typed path (window input box) ----------

    public async Task SubmitTextAsync(string text)
    {
        if (State != AssistantState.Idle) return;
        UserText?.Invoke(text);
        await RunTurnAsync(text, sttMs: null);
    }

    // ---------- remote path (TASK-19R: phone -> same router/brain, no TTS) ----------

    public async Task<RemoteResult> RunRemoteTurnAsync(string text, bool confirmed)
    {
        await _turnGate.WaitAsync();
        var watch = Stopwatch.StartNew();
        try
        {
            using var _ = RemoteGuard.Begin(confirmed);

            // Surface remote turns on the local views too, so the desk sees phone activity.
            UserText?.Invoke($"📱 {text}");

            // D3 zero-token fast path. Router commands are non-destructive, so they're
            // safe without a confirm round-trip.
            if (_router.TryMatch(text, out var ack))
            {
                _brain.LastCommand = text;
                LocalReply?.Invoke(ack);
                _diag?.RecordTurn("remote", routed: true, null, null, null, watch.ElapsedMilliseconds, ok: true);
                return new RemoteResult(AppendProactive(ack), false, null);
            }

            var reply = await _brain.ConverseAsync(text);
            _brain.LastCommand = text;
            _diag?.RecordTurn("remote", routed: false, null, watch.ElapsedMilliseconds, null, watch.ElapsedMilliseconds, ok: true);
            AssistantDelta?.Invoke(reply); // show it in the desk log as a complete bubble

            // PowerTool / close_app / the confirmation gate set Pending* when they
            // refused a destructive remote action pending a web-UI confirm tap.
            var scope = RemoteGuard.Current;
            if (scope?.PendingAction is { } pending)
                return new RemoteResult(reply, true, pending, scope.PendingPayload);
            return new RemoteResult(AppendProactive(reply), false, null);
        }
        catch (AnthropicApiException ex)
        {
            _diag?.RecordTurn("remote", routed: false, null, null, null, watch.ElapsedMilliseconds, ok: false);
            return new RemoteResult(ex.Message, false, null);
        }
        finally
        {
            _turnGate.Release();
        }
    }

    // ---------- PTT path (TASK-30: key release is the utterance boundary) ----------

    public void BeginPushToTalk()
    {
        lock (_stateLock)
        {
            if (State != AssistantState.Idle) return;
            _recording = [];
            _endpointerActive = false;
            _captureFromWake = false; // PTT, not wake
            SetState(AssistantState.Listening);
        }
        _mic.Start();
    }

    public void EndPushToTalk()
    {
        List<float>? samples;
        lock (_stateLock)
        {
            if (State != AssistantState.Listening || _recording is null) return;
            samples = _recording;
            _recording = null;
        }
        if (!_wakeWordWantsMic) _mic.Stop();
        _ = ProcessUtteranceAsync(samples);
    }

    // ---------- wake-word path (TASK-33) ----------

    public bool WakeWordEnabled => _wakeWord is not null;

    public void EnableWakeWord()
    {
        DisableWakeWord();
        // Suppression rules (all required, UNCHANGED): DND, fullscreen game, and any
        // non-idle state — Speaking included, so AEGIS's own voice can't re-trigger it (R6).
        _wakeWord = new WakeWordSource(() =>
            IsDnd || State != AssistantState.Idle || FullscreenDetector.IsFullscreenAppForeground(),
            _wakeThreshold);
        _wakeWord.WakeDetected += OnWakeDetected;
        _wakeWordWantsMic = true;
        _mic.Start();
    }

    public void DisableWakeWord()
    {
        _wakeWordWantsMic = false;
        if (_wakeWord is not null)
        {
            _wakeWord.WakeDetected -= OnWakeDetected;
            _wakeWord.Dispose();
            _wakeWord = null;
        }
        if (State == AssistantState.Idle) _mic.Stop();
    }

    private void OnWakeDetected()
    {
        lock (_stateLock)
        {
            if (State != AssistantState.Idle) return;
            _recording = [];
            _captureStartTimestamp = Stopwatch.GetTimestamp();
            _lastLoudTimestamp = _captureStartTimestamp;
            _endpointerActive = true; // dumb and effective: 700ms RMS silence or 10s max
            _captureFromWake = true;  // TASK-T1: a wake fired — track whether it pans out
            SetState(AssistantState.Listening);
        }
    }

    private void OnMicFrame(float[] frame)
    {
        _wakeWord?.ProcessSamples(frame);

        List<float>? finished = null;
        var followUpGaveUp = false;
        lock (_stateLock)
        {
            if (State != AssistantState.Listening || _recording is null) return;
            _recording.AddRange(frame);

            if (_endpointerActive || _followUpListen)
            {
                double sum = 0;
                foreach (var s in frame) sum += s * s;
                var now = Stopwatch.GetTimestamp();
                if (Math.Sqrt(sum / frame.Length) > SilenceRmsThreshold)
                {
                    _lastLoudTimestamp = now;
                    _hasSpoken = true;
                }

                if (_followUpListen && !_hasSpoken)
                {
                    // F4 grace: wait for the reply to START; give up gracefully if it never does.
                    if (Stopwatch.GetElapsedTime(_captureStartTimestamp, now) > _speechGrace)
                    {
                        _recording = null;
                        _followUpListen = false;
                        followUpGaveUp = true;
                    }
                }
                else if (Stopwatch.GetElapsedTime(_lastLoudTimestamp, now) > SilenceTolerance
                         || Stopwatch.GetElapsedTime(_captureStartTimestamp, now) > MaxListen)
                {
                    finished = _recording;
                    _recording = null;
                    _endpointerActive = false;
                    _followUpListen = false;
                }
            }
        }

        if (followUpGaveUp)
        {
            if (!_wakeWordWantsMic) _mic.Stop();
            StatusLine?.Invoke("no answer — standing by");
            SetState(AssistantState.Idle);
            return;
        }

        if (finished is not null)
        {
            if (!_wakeWordWantsMic) _mic.Stop();
            _ = ProcessUtteranceAsync(finished);
        }
    }

    // ---------- shared pipeline ----------

    private async Task ProcessUtteranceAsync(List<float> samples)
    {
        // < 0.3s of audio is a misfire, not a command.
        if (samples.Count < Resampler.WhisperRate * 3 / 10)
        {
            NoteWakeOutcome(usable: false); // a wake that captured almost nothing = false positive
            SetState(AssistantState.Idle);
            return;
        }

        SetState(AssistantState.Transcribing);
        string text;
        long sttMs;
        try
        {
            (text, sttMs) = await _stt.TranscribeAsync([.. samples]);
        }
        catch (Exception ex)
        {
            Error?.Invoke($"STT failed: {ex.Message}");
            NoteWakeOutcome(usable: false);
            SetState(AssistantState.Idle);
            return;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            StatusLine?.Invoke($"heard nothing usable ({sttMs}ms STT)");
            NoteWakeOutcome(usable: false);
            SetState(AssistantState.Idle);
            return;
        }

        NoteWakeOutcome(usable: true); // wake produced a real command
        Heard?.Invoke(text); // show what it THINKS you said before acting on it
        await RunTurnAsync(text, sttMs);
    }

    private async Task RunTurnAsync(string text, long? sttMs)
    {
        _turnCts = new CancellationTokenSource();
        var ct = _turnCts.Token;
        var gateHeld = false;
        var turnWatch = Stopwatch.StartNew();
        long firstAudioMs = -1;
        _pendingFollowUp = false;
        var reply = new System.Text.StringBuilder();
        void OnSpeakingStarted()
        {
            firstAudioMs = turnWatch.ElapsedMilliseconds;
            SetState(AssistantState.Speaking);
        }

        try
        {
            await _turnGate.WaitAsync(ct); // serialize with remote turns
            gateHeld = true;

            // D3: deterministic commands never hit the API — but they still speak.
            if (_router.TryMatch(text, out var ack))
            {
                LocalReply?.Invoke(ack);
                _brain.LastCommand = text;
                if (SpeakEnabled)
                {
                    _tts.SpeakingStarted += OnSpeakingStarted;
                    try { await _tts.SpeakAsync(Single(ack), ct); }
                    finally { _tts.SpeakingStarted -= OnSpeakingStarted; }
                }
                StatusLine?.Invoke($"{(sttMs is not null ? $"{sttMs}ms STT | " : "")}local route | 0 tokens");
                _diag?.RecordTurn("desktop", routed: true, sttMs, null,
                    firstAudioMs >= 0 ? firstAudioMs : null, turnWatch.ElapsedMilliseconds, ok: true);
                MaybeProactive();
                return;
            }

            SetState(AssistantState.Thinking);
            var sentences = Channel.CreateUnbounded<string>();
            _tts.SpeakingStarted += OnSpeakingStarted;
            var ttsTask = SpeakEnabled
                ? _tts.SpeakAsync(sentences.Reader.ReadAllAsync(ct), ct)
                : Task.CompletedTask;

            var brainWatch = Stopwatch.StartNew();
            try
            {
                var chunker = new SentenceChunker();
                await foreach (var delta in _brain.ConverseStreamAsync(text, ct))
                {
                    reply.Append(delta);
                    AssistantDelta?.Invoke(delta);
                    foreach (var sentence in chunker.Push(delta))
                        await sentences.Writer.WriteAsync(sentence, ct);
                }
                foreach (var sentence in chunker.Flush())
                    await sentences.Writer.WriteAsync(sentence, ct);
                brainWatch.Stop();
                sentences.Writer.TryComplete();
                await ttsTask;
            }
            finally
            {
                sentences.Writer.TryComplete();
                _tts.SpeakingStarted -= OnSpeakingStarted;
            }

            _brain.LastCommand = text;
            var sttNote = sttMs is not null ? $"{sttMs}ms STT | " : "";
            var audioNote = firstAudioMs >= 0 ? $"{firstAudioMs}ms to audio | " : "";
            StatusLine?.Invoke(
                $"{sttNote}{audioNote}{turnWatch.ElapsedMilliseconds}ms total | " +
                $"turn ${_usage.LastTurnCost:0.######} | today ${_usage.CostToday():0.####}");
            _diag?.RecordTurn("desktop", routed: false, sttMs, brainWatch.ElapsedMilliseconds,
                firstAudioMs >= 0 ? firstAudioMs : null, turnWatch.ElapsedMilliseconds, ok: true);
            // TASK-F4: if AEGIS just asked the user something (voice context), auto-listen for
            // the reply after it finishes speaking. Skipped in DND or text-only mode.
            _pendingFollowUp = SpeakEnabled && !IsDnd && EndsWithQuestion(reply.ToString());
            MaybeProactive();
        }
        catch (OperationCanceledException)
        {
            StatusLine?.Invoke("cancelled");
        }
        catch (AnthropicApiException ex)
        {
            _diag?.RecordTurn("desktop", routed: false, sttMs, null, null, turnWatch.ElapsedMilliseconds, ok: false);
            Error?.Invoke(ex.Message);
        }
        finally
        {
            if (gateHeld) _turnGate.Release();
            SetState(AssistantState.Idle);
            MaybeBeginFollowUp(); // only acts when AEGIS asked a question (and we're now Idle)
        }
    }

    /// <summary>TASK-32 kill switch: stops TTS, cancels the in-flight API call, back to Idle.</summary>
    public void CancelAll()
    {
        _turnCts?.Cancel();
        _pendingFollowUp = false;
        lock (_stateLock)
        {
            _recording = null;
            _endpointerActive = false;
            _followUpListen = false;
        }
        if (!_wakeWordWantsMic) _mic.Stop();
        SetState(AssistantState.Idle);
    }

    // TASK-38 startup suggestion (consented learning) takes priority over the
    // generic launch-frequency nudge; both are once-per-session and gated by the
    // opt-in proactive setting.
    private string? NextProactiveSuggestion()
    {
        var enabled = _proactive?.Enabled ?? false;
        return _startupLearner?.TryGetSuggestion(enabled) ?? _proactive?.TryGetSuggestion();
    }

    // TASK-T1: record whether a wake-word capture turned into a real command. Only counts
    // when the capture actually came from the wake word (PTT misfires aren't false positives).
    private void NoteWakeOutcome(bool usable)
    {
        if (!_captureFromWake) return;
        _captureFromWake = false;
        _diag?.RecordWake(falsePositive: !usable);
    }

    // TASK-F4: open the follow-up mic after AEGIS asked a question and finished speaking.
    private void MaybeBeginFollowUp()
    {
        if (!_pendingFollowUp) return;
        _pendingFollowUp = false;
        BeginFollowUp();
    }

    private void BeginFollowUp()
    {
        lock (_stateLock)
        {
            if (State != AssistantState.Idle) return; // never while still busy/speaking (R6)
            _recording = [];
            _captureStartTimestamp = Stopwatch.GetTimestamp();
            _lastLoudTimestamp = _captureStartTimestamp;
            _followUpListen = true;
            _hasSpoken = false;
            _speechGrace = FollowUpGrace;
            _captureFromWake = false;
            SetState(AssistantState.Listening);
        }
        if (!_wakeWordWantsMic) _mic.Start(); // mic may already be running for the wake word
    }

    private void MaybeProactive()
    {
        // TASK-T1 proactive health flag — gated by the same opt-in as suggestions, at most
        // once per session, inform-only. Never self-fixes.
        if (!_healthFlagged && (_proactive?.Enabled ?? false) && _diag?.HealthWarning() is { } warning)
        {
            _healthFlagged = true;
            Proactive?.Invoke(warning);
            return;
        }

        var suggestion = NextProactiveSuggestion();
        if (suggestion is not null) Proactive?.Invoke(suggestion);
    }

    private string AppendProactive(string reply)
    {
        var suggestion = NextProactiveSuggestion();
        return suggestion is null ? reply : $"{reply}\n\n💡 {suggestion}";
    }

    private void SetState(AssistantState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(state);
    }

    private static async IAsyncEnumerable<string> Single(string s)
    {
        yield return s;
        await Task.CompletedTask;
    }

    public void Dispose()
    {
        DisableWakeWord();
        _turnCts?.Cancel();
        _mic.Dispose();
        _stt.Dispose();
    }
}
