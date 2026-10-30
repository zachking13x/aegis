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
    public event Action<ToolReceipt>? Receipt;   // a tool call that changed something (chat receipt card)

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
    private readonly Screen.ScreenSession? _screenSession;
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

    // TASK-F4: only Marvin-initiated questions open the follow-up mic (a trailing '?').
    internal static bool EndsWithQuestion(string reply) => reply.TrimEnd().EndsWith('?');

    /// <summary>HAND1: the last thing Marvin said on the desk (so "continue on my phone" can push it).</summary>
    public string? LastReply { get; private set; }

    // Startup offer (boot): Marvin asks aloud whether to open the usual apps, listens for the answer,
    // and acts on it; no answer leaves it queued. _startupOffer makes the NEXT utterance be read as
    // the answer. StartupAnswered tells the App to hide the queued card once the answer is handled.
    private bool _startupOffer;
    public event Action? StartupAnswered;

    /// <summary>Speak the startup question and open the mic for the reply. If it can't speak/listen
    /// right now (muted / DND / busy), it no-ops so the App's visual card stays queued for later.</summary>
    public async Task OfferStartupAsync(string question)
    {
        if (State != AssistantState.Idle || !SpeakEnabled || IsDnd) return;
        _startupOffer = true;
        _tts.SpeakingStarted += OnSpeakingStartedNoop;
        SetState(AssistantState.Speaking);
        try { await _tts.SpeakAsync(Single(question), CancellationToken.None); }
        catch { /* a TTS hiccup shouldn't strand the boot flow */ }
        finally { _tts.SpeakingStarted -= OnSpeakingStartedNoop; SetState(AssistantState.Idle); }
        _pendingFollowUp = true; // the question ends with '?'; open the mic for the answer
        _softFollowUp = false;
        MaybeBeginFollowUp();
    }

    private void OnSpeakingStartedNoop() { }

    // Whether Marvin "just asked something" is a property of what it SAID, not which subsystem
    // produced it — so a local-router ack (e.g. launch disambiguation "which Xbox app?") arms
    // the follow-up mic exactly like a brain reply does. Voice-only, never in DND. The phone
    // path deliberately never calls this, so a remote turn can't open the desk mic.
    // Conversation mode: after a VOICE reply the mic stays open briefly even when Marvin didn't ask anything, so a
    // back-and-forth doesn't need "Hey Marvin" before every line. Typed turns only open it for an actual question.
    private void ArmFollowUpIfQuestion(string spoken, bool voice = false)
    {
        var question = EndsWithQuestion(spoken);
        _pendingFollowUp = SpeakEnabled && !IsDnd && (question || (voice && ConversationMode));
        _softFollowUp = !question;
    }

    /// <summary>Keep listening after every spoken reply (no wake word for follow-ups). On by default.</summary>
    public bool ConversationMode { get; set; } = true;

    /// <summary>Every desk turn's words (voice or typed — never the phone), so a pending spoken approval can hear "yes".</summary>
    public Action<string>? DeskUtterance { get; set; }

    private bool _softFollowUp;      // the open mic is conversation mode, not an answer to a question
    private bool _captureSoft;       // the capture in flight came from a soft follow-up window
    private static readonly TimeSpan SoftFollowUpGrace = TimeSpan.FromSeconds(5);

    /// <summary>What an open mic hears when nobody's really talking to it: Whisper's classic silence hallucinations and
    /// conversation-closers. Dropped (no turn, no re-arm) only in a soft follow-up window — so the conversation ends
    /// quietly instead of Marvin answering the room's background noise forever.</summary>
    internal static bool IsIdleChatter(string text)
    {
        var t = text.Trim().TrimEnd('.', '!', '?', ',').Trim().ToLowerInvariant();
        return t.Length < 2 || t is "you" or "thank you" or "thanks" or "thank you so much" or "thanks for watching"
            or "thank you for watching" or "bye" or "mm" or "mhm" or "hmm" or "uh" or "um"
            or "that's all" or "that's it" or "never mind" or "nevermind" or "stop listening" or "all good" or "cool"
            or "nice" or "got it" or "perfect" or "great" or "awesome" or "sounds good";
    }

    // TASK-F4 conversational follow-up: after Marvin asks a question, open the mic for the
    // reply with NO wake word/PTT — but time-boxed and never while it's still speaking.
    private bool _followUpListen;
    private bool _hasSpoken;
    private TimeSpan _speechGrace;
    private bool _pendingFollowUp;
    private static readonly TimeSpan FollowUpGrace = TimeSpan.FromSeconds(6); // wait for the answer to start

    private readonly ProactiveRecall? _proactive;
    private readonly StartupLearner? _startupLearner;
    private readonly Diag.DiagnosticsStore? _diag;   // TASK-T1 self-telemetry (report only)
    private readonly Memory.ConversationStore? _conversation; // persisted transcript for cross-restart memory
    private bool _captureFromWake;                    // last capture came from the wake word?
    private bool _healthFlagged;                      // proactive health surfaced this session?

    // True voice barge-in (Wave A #1): while Marvin is speaking, sustained user speech that's louder than
    // Marvin's own playback cuts the reply off and captures the new command — no wake word, no key. Needs the
    // mic live during Speaking, which is the "always-listening" (wake-word on) mode. On a headset it's clean;
    // on open speakers it's best-effort until AEC lands. Toggle from settings.
    public bool VoiceBargeIn { get; set; } = true;
    private readonly BargeInDetector _bargeIn = new();
    private volatile float _lastTtsAmplitude;         // Marvin's current TTS output level, to reject self-echo
    private long _speakingSince;                      // when the current reply started speaking (onset grace)
    private bool _turnActive;                         // a normal RunTurnAsync reply is in flight (barge-able)
    private bool _bargeInPending;                     // the user barged in; capture their command once Idle

    public ConversationController(
        MicCapture mic, WhisperStt stt, Brain brain, LocalIntentRouter router,
        ITtsEngine tts, UsageLogger usage, ProactiveRecall? proactive = null,
        StartupLearner? startupLearner = null, Diag.DiagnosticsStore? diag = null,
        Memory.ConversationStore? conversation = null, Screen.ScreenSession? screenSession = null)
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
        _conversation = conversation;
        _screenSession = screenSession;
        _brain.ToolExecuted += (name, input, isError) =>
        {
            if (ToolReceipts.Describe(name, input, isError) is { } r) Receipt?.Invoke(r);
        };

        _mic.FrameAvailable += OnMicFrame;
        _mic.Level += level => MicLevel?.Invoke(level);
        _tts.Amplitude += amplitude => { _lastTtsAmplitude = amplitude; TtsAmplitude?.Invoke(amplitude); };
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

            // A new user turn ends any leftover autonomous screen task, so an unfinished session can't carry
            // its no-re-ask autonomy into an unrelated request. A task re-approved this turn reopens it.
            _screenSession?.End();

            // Surface remote turns on the local views too, so the desk sees phone activity.
            UserText?.Invoke($"📱 {text}");

            // D3 zero-token fast path. Router commands are non-destructive, so they're
            // safe without a confirm round-trip.
            if (_router.TryMatch(text, out var ack))
            {
                _brain.LastCommand = text;
                LocalReply?.Invoke(ack);
                _conversation?.Append("user", text);
                _conversation?.Append("assistant", ack);
                _diag?.RecordTurn("remote", routed: true, null, null, null, watch.ElapsedMilliseconds, ok: true);
                return new RemoteResult(AppendProactive(ack), false, null);
            }

            var reply = await _brain.ConverseAsync(text);
            if (string.IsNullOrWhiteSpace(reply)) reply = "Got it."; // model ran a tool, no prose — don't send blank
            _brain.LastCommand = text;
            _conversation?.Append("user", text);
            _conversation?.Append("assistant", reply);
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
        catch (Exception ex)
        {
            // Never leak a raw 500 to the phone — fail gracefully with the reason. (Broadened from
            // AnthropicApiException so a local-brain/tool hiccup mid-task returns a message, not a crash page.)
            _diag?.RecordTurn("remote", routed: false, null, null, null, watch.ElapsedMilliseconds, ok: false);
            return new RemoteResult($"That one hit a snag: {ex.Message}", false, null);
        }
        finally
        {
            _turnGate.Release();
        }
    }

    // ---------- PTT path (TASK-30: key release is the utterance boundary) ----------

    public void BeginPushToTalk()
    {
        // BARGE-IN: pressing the talk key mid-reply cuts Marvin off (stops the TTS + cancels the turn),
        // then immediately starts listening — the natural "let me jump in" gesture.
        if (State is AssistantState.Speaking or AssistantState.Thinking or AssistantState.Transcribing)
            CancelAll(); // → Idle, synchronously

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
        // Suppression rules: a real fullscreen game, and the mid-capture/thinking states (so a half-heard
        // word can't restart a capture). Speaking is DELIBERATELY allowed now — saying the wake word while
        // Marvin is talking is BARGE-IN: it cuts the reply off and listens (handled in OnWakeDetected). The
        // wake phrase is specific enough that Marvin's own voice won't trip it.
        // NOTE: DND deliberately does NOT suppress the wake word. DND means "don't proactively
        // interrupt me" (it still mutes briefings, proactive recall, and follow-up auto-listen) —
        // it must NOT make you unable to summon Marvin. Otherwise a mode that flips DND on (e.g.
        // work mode) would silently kill the wake word, which is the one thing you use to talk to it.
        _wakeWord = new WakeWordSource(() =>
            (State is not AssistantState.Idle and not AssistantState.Speaking)
                || FullscreenDetector.IsFullscreenAppForeground(),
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
            Activation.WakeDiag.Log("wake listener stopped");
            _wakeWord.WakeDetected -= OnWakeDetected;
            _wakeWord.Dispose();
            _wakeWord = null;
        }
        if (State == AssistantState.Idle) _mic.Stop();
    }

    private void OnWakeDetected()
    {
        // BARGE-IN: the wake word firing WHILE Marvin is speaking cuts the reply off, then listens for the
        // new command. CancelAll stops the TTS + returns to Idle synchronously, so the block below proceeds.
        if (State == AssistantState.Speaking) CancelAll();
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

        // True voice barge-in: while Marvin is delivering a reply, watch for the user talking over it. Runs only
        // during a normal reply (not the startup offer) and only when the mic is live during Speaking (wake-word
        // mode). The detector rejects Marvin's own leaked voice via the live TTS amplitude; on a real barge-in we
        // cancel the reply and let the turn's finally start capturing the user's command (race-free).
        if (State == AssistantState.Speaking && VoiceBargeIn && _turnActive && !_bargeInPending)
        {
            double sum = 0;
            foreach (var s in frame) sum += s * s;
            var rms = (float)Math.Sqrt(sum / frame.Length);
            var dt = TimeSpan.FromSeconds(frame.Length / (double)Resampler.WhisperRate);
            if (_bargeIn.Feed(rms, _lastTtsAmplitude, Stopwatch.GetElapsedTime(_speakingSince), dt))
                TriggerVoiceBargeIn();
            return; // during Speaking the endpointer/Listening logic below doesn't apply
        }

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
            // Startup offer got no answer → leave it QUEUED (the App's card stays); just stop treating
            // the next utterance as the answer so a later unrelated command isn't misread.
            _startupOffer = false;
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

        var soft = _captureSoft;
        _captureSoft = false;
        if (soft && IsIdleChatter(text))
        {
            StatusLine?.Invoke($"heard \"{text.Trim()}\" — taking that as the end of the conversation");
            SetState(AssistantState.Idle);
            return;
        }

        NoteWakeOutcome(usable: true); // wake produced a real command
        Heard?.Invoke(text); // show what it THINKS you said before acting on it
        await RunTurnAsync(text, sttMs);
    }

    private async Task RunTurnAsync(string text, long? sttMs)
    {
        var userText = text; // the user's actual words, before any startup-offer rewrite — for the transcript
        // A spoken turn: gated actions ask out loud and take a spoken yes (VoiceApproval) instead of a screen card.
        using var voiceScope = sttMs is not null ? Confirm.VoiceTurn.Begin() : null;
        DeskUtterance?.Invoke(text);  // may be the "yes" to a question the gate just asked
        _screenSession?.End(); // a new turn ends any leftover autonomous screen task (re-approved tasks reopen)
        _turnCts = new CancellationTokenSource();
        var ct = _turnCts.Token;
        var gateHeld = false;
        var turnWatch = Stopwatch.StartNew();
        long firstAudioMs = -1;
        _pendingFollowUp = false;
        _bargeInPending = false;
        _turnActive = true; // this reply can be interrupted by voice barge-in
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

            // Startup-offer answer (boot): yes → run the saved 'startup' routine; no → leave it; any
            // other request → treat it as "something different" and just run it normally.
            if (_startupOffer)
            {
                _startupOffer = false;
                StartupAnswered?.Invoke(); // App hides the queued card — we're handling it now
                var a = text.Trim().TrimEnd('.', '!').ToLowerInvariant();
                var decline = a is "no" or "nope" or "nah" or "not now" or "nothing" or "no thanks"
                    or "leave it" or "leave it queued" or "ignore it" || a.StartsWith("no ") || a.StartsWith("nah ");
                if (decline)
                {
                    if (SpeakEnabled)
                    {
                        _tts.SpeakingStarted += OnSpeakingStarted;
                        try { await _tts.SpeakAsync(Single("Okay — I'll leave it."), ct); }
                        finally { _tts.SpeakingStarted -= OnSpeakingStarted; }
                    }
                    SetState(AssistantState.Idle);
                    return; // finally releases the gate
                }
                var accept = a is "yes" or "yeah" or "yep" or "sure" or "ok" or "okay" or "go ahead"
                    or "do it" or "please" or "open them" or "open it" or "open it up"
                    || a.StartsWith("yes") || a.Contains("usual") || a.Contains("regular") || a.Contains("normal");
                if (accept) text = "startup"; // run the saved routine via the router
                // else: fall through and process `text` as the requested alternative command.
            }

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
                // A router ack can be a question too (disambiguation) — arm the follow-up mic
                // the same way the brain path does, so it doesn't ask and then go deaf.
                ArmFollowUpIfQuestion(ack, voice: sttMs is not null);
                LastReply = ack;
                _conversation?.Append("user", userText);   // persist so Marvin remembers across restarts
                _conversation?.Append("assistant", ack);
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
                var thinkFilter = new ReasoningTagFilter(); // strip <thinking>… so it's neither shown nor spoken
                await foreach (var delta in _brain.ConverseStreamAsync(text, ct))
                {
                    var visible = thinkFilter.Push(delta);
                    if (visible.Length == 0) continue;
                    reply.Append(visible);
                    AssistantDelta?.Invoke(visible);
                    foreach (var sentence in chunker.Push(visible))
                        await sentences.Writer.WriteAsync(sentence, ct);
                }
                var tail = thinkFilter.Flush();
                if (tail.Length > 0)
                {
                    reply.Append(tail);
                    AssistantDelta?.Invoke(tail);
                    foreach (var sentence in chunker.Push(tail))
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

            // If the model just ran a tool and returned no prose (e.g. it silently saved a fact), don't
            // leave the chat blank — give a short acknowledgment.
            if (reply.Length == 0)
            {
                reply.Append("Got it.");
                AssistantDelta?.Invoke("Got it.");
                if (SpeakEnabled) { try { await _tts.SpeakAsync(Single("Got it."), ct); } catch { } }
            }

            _brain.LastCommand = text;
            var sttNote = sttMs is not null ? $"{sttMs}ms STT | " : "";
            var audioNote = firstAudioMs >= 0 ? $"{firstAudioMs}ms to audio | " : "";
            StatusLine?.Invoke(
                $"{sttNote}{audioNote}{turnWatch.ElapsedMilliseconds}ms total | " +
                $"turn ${_usage.LastTurnCost:0.######} | today ${_usage.CostToday():0.####}");
            _diag?.RecordTurn("desktop", routed: false, sttMs, brainWatch.ElapsedMilliseconds,
                firstAudioMs >= 0 ? firstAudioMs : null, turnWatch.ElapsedMilliseconds, ok: true);
            // TASK-F4: if Marvin just asked the user something (voice context), auto-listen for
            // the reply after it finishes speaking. Same rule as the router path above.
            ArmFollowUpIfQuestion(reply.ToString(), voice: sttMs is not null);
            LastReply = reply.ToString();
            _conversation?.Append("user", userText);       // persist the exchange (cross-restart memory)
            _conversation?.Append("assistant", reply.ToString());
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
            _turnActive = false;
            if (gateHeld) _turnGate.Release();
            SetState(AssistantState.Idle);
            if (_bargeInPending)
            {
                _bargeInPending = false;
                BeginBargeCapture(); // the user cut in — capture what they're saying now
            }
            else
            {
                MaybeBeginFollowUp(); // only acts when Marvin asked a question (and we're now Idle)
            }
        }
    }

    // The user talked over Marvin. Cut the reply (cancelling the turn token stops the TTS + the brain stream)
    // and flag that we should capture what they're saying. We deliberately DON'T start the capture here — we
    // let the cancelled turn unwind and start it from its finally, so the turn's own SetState(Idle) can't
    // stomp the fresh Listening state (the same reason follow-up capture waits for Idle).
    private void TriggerVoiceBargeIn()
    {
        _bargeInPending = true;
        _pendingFollowUp = false;
        StatusLine?.Invoke("go ahead —");
        _turnCts?.Cancel();
    }

    // After a barge-in, start listening for the command the user is now speaking — endpointer-terminated,
    // exactly like a wake-word capture. Runs from the cancelled turn's finally, on Idle.
    private void BeginBargeCapture()
    {
        lock (_stateLock)
        {
            if (State != AssistantState.Idle) return;
            _recording = [];
            _captureStartTimestamp = Stopwatch.GetTimestamp();
            _lastLoudTimestamp = _captureStartTimestamp;
            _endpointerActive = true;
            _hasSpoken = false;
            _captureFromWake = false;
            SetState(AssistantState.Listening);
        }
        if (!_mic.IsRunning) _mic.Start();
    }

    /// <summary>TASK-32 kill switch: stops TTS, cancels the in-flight API call, back to Idle.</summary>
    public void CancelAll()
    {
        _turnCts?.Cancel();
        _pendingFollowUp = false;
        _bargeInPending = false; // an explicit kill/PTT overrides a just-detected barge-in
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

    // TASK-F4: open the follow-up mic after Marvin asked a question and finished speaking.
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
            _speechGrace = _softFollowUp ? SoftFollowUpGrace : FollowUpGrace;
            _captureSoft = _softFollowUp;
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
        // Voice barge-in bookkeeping: re-arm the detector when a reply starts speaking; drop the echo signal
        // when it stops so a stale amplitude can't skew the next detection.
        if (state == AssistantState.Speaking)
        {
            _speakingSince = Stopwatch.GetTimestamp();
            _bargeIn.Reset();
        }
        else if (State == AssistantState.Speaking)
        {
            _lastTtsAmplitude = 0f;
        }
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
