using Aegis.Core;
using Aegis.Core.Api;
using Aegis.Core.Audio;
using Aegis.Core.Browser;
using Aegis.Core.Confirm;
using Aegis.Core.Diag;
using Aegis.Core.Memory;
using Aegis.Core.Routing;
using Aegis.Core.Secrets;
using Aegis.Core.Stt;
using Aegis.Core.Tools;
using Aegis.Core.Voice;

namespace Aegis.App;

/// <summary>Composition root — everything the windows, tray, and remote server need.</summary>
public sealed class AegisServices : IDisposable
{
    public UsageLogger Usage { get; }
    public SpendGuard Guard { get; }
    private readonly AnthropicClient _anthropic;
    public Aegis.Core.Api.SwitchableModelClient ModelClient { get; }
    public Aegis.Core.Screen.ScreenSession ScreenSession { get; } = new();
    public Brain Brain { get; }
    public LocalIntentRouter Router { get; }
    public AppResolver Resolver { get; }
    public SwitchableTts Tts { get; }
    public MicCapture Mic { get; }
    public ConversationController Controller { get; }
    public MemoryStore Memory { get; }
    public Aegis.Core.Memory.ConversationStore Conversation { get; private set; } = null!; // persisted chat transcript
    public BrowserBridge Browser { get; }
    public ProactiveRecall Proactive { get; }
    public Aegis.Core.Tasks.BackgroundTaskService BackgroundTasks { get; }
    public Aegis.Core.Tools.BedtimeSleep BedtimeSleep { get; }
    public StartupLearner StartupLearner { get; }
    public HardwareMonitor Hardware { get; } = new();
    public Aegis.Core.LocationService Location { get; } = new();   // cached "where is Zach" — pinned town or IP
    public Aegis.Core.Roku.RokuService Roku { get; } = new();      // Roku TV control over the LAN (ECP)
    public CockpitMetrics Cockpit { get; }
    public ConfirmationGate Confirm { get; }
    public Aegis.Core.Tools.WingetUpdates Winget { get; } = new(); // shared: update tools + the background UpdateWatcher
    public DiagnosticsStore Diagnostics { get; }
    public Aegis.Core.Reminders.ReminderStore Reminders { get; }
    public Aegis.Core.Timers.TimerStore Timers { get; }            // TASK-LIFE4 timers + alarms
    public Aegis.Core.FocusLens.FocusLensReader FocusLens { get; } = new(); // TASK-FL1 read-only bridge
    public Aegis.Core.Briefing.BriefingComposer Briefing { get; }              // TASK-R3 3-source briefing
    public FileIndex FileIndex { get; }                                        // TASK-SEARCH1 fuzzy file/folder index
    public ModeManager Modes { get; }                                          // TASK-MODE1/2 context modes
    public Theming.ThemeManager Theme { get; }                                 // TASK-THEME0 switchable themes

    /// <summary>Set by the App (which owns the cockpit window); the router calls it for voice toggles.</summary>
    public Action<bool>? CockpitToggleRequested { get; set; }

    /// <summary>Set by the App (owns the overlay surface); the router calls it for mode steps + voice.</summary>
    public Action<bool>? OverlayToggleRequested { get; set; }

    /// <summary>Set by the App; the router calls it for "switch to X theme" (returns null if not a theme).</summary>
    public Func<string, string?>? ThemeChangeRequested { get; set; }

    /// <summary>Set by the App; "show my schedule" pops the cockpit's Schedule tab.</summary>
    public Action? ShowScheduleRequested { get; set; }
    public Action? ShowStageRequested { get; set; }   // open the barehands Stage (hand-controlled glass board)
    public Action<bool>? HandModeRequested { get; set; } // hand mode on/off — barehands engine drives the OS cursor
    public Action? SummonPanelRequested { get; set; }    // summon a blank glass panel into the hand-mode overlay
    public Action<Aegis.Core.Panels.PanelSpec>? SummonPanelContentRequested { get; set; } // title + content (+ where/kind)
    public Action? ClearPanelsRequested { get; set; }    // dismiss all summoned panels
    public Action<string>? ContentPanelRequested { get; set; } // quick content panel by kind ("day", …)
    public Action<string>? WindowActionRequested { get; set; }  // "close/max/min this" — the window under the ring
    public Action<bool>? ShowHologramRequested { get; set; }    // Airglass: floating 3D hologram (true = on the wall)
    public Action<string, string, string?>? ShowHologramModelRequested { get; set; } // glb url, label, where ("wall"/null)
    public Action? ClearHologramRequested { get; set; }

    /// <summary>Set by the App; "open/show my grocery list" pops the cockpit's KNOWS tab (which lists live on).</summary>
    public Action? ShowKnowledgeRequested { get; set; }

    /// <summary>App.GetSettingsControls — Marvin's own switches, so it can work them itself (control_setting).</summary>
    public Func<IReadOnlyList<SettingsControl>>? SettingsControls { get; set; }

    // TASK-HAND1: phone hand-off. The last desk reply is queued for the phone (picked up on its next
    // /status poll, which it already does). PendingHandoff is surfaced via BuildStatus; RecordPhonePoll
    // is called each poll so the hand-off command can tell Zach whether the phone is actually connected.
    private DateTime _lastPhonePollUtc = DateTime.MinValue;
    public (long Id, string Text)? PendingHandoff { get; private set; }
    public void RecordPhonePoll() => _lastPhonePollUtc = DateTime.UtcNow;

    public string HandoffToPhone()
    {
        var reply = Controller?.LastReply;
        if (string.IsNullOrWhiteSpace(reply)) return "I don't have anything to send over yet.";
        // Unix-ms id: monotonic across app restarts, fits a JS number, so the phone shows each
        // hand-off once (it remembers the last id in localStorage) and never replays on refresh.
        PendingHandoff = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), reply!);
        var phoneActive = DateTime.UtcNow - _lastPhonePollUtc < TimeSpan.FromSeconds(60);
        return phoneActive
            ? "Sent to your phone — keep going there."
            : "Queued it for your phone — open the Marvin page on it and it'll be waiting. I'll stay here too.";
    }

    /// <summary>Set by the App (owns the WPF card). TASK-43 desktop approve/cancel prompt.</summary>
    public Func<ActionPayload, CancellationToken, Task<ConfirmOutcome>>? DesktopConfirm { get; set; }

    private readonly WhisperStt _stt;

    public AegisServices(string apiKey, Settings settings)
    {
        // The assistant's name (what it calls itself and answers to) — flows into the system prompt + vision prompt.
        Aegis.Core.Personality.Name = string.IsNullOrWhiteSpace(settings.AssistantName) ? "Marvin" : settings.AssistantName.Trim();
        Usage = new UsageLogger(AegisPaths.DataDir);
        Guard = new SpendGuard(Usage);
        _anthropic = new AnthropicClient(apiKey, Usage);
        // Brain = Claude, and only Claude. The local Ollama backend was removed — Claude is the sole brain
        // Marvin ever sees or operates from. (SwitchableModelClient is kept as the single seam the Brain holds.)
        ModelClient = new SwitchableModelClient(_anthropic);
        var client = ModelClient;

        Theme = new Theming.ThemeManager(settings.ThemeId); // applies the saved theme's palette before windows render

        Memory = new MemoryStore();
        // Restore the pinned weather town (if Zach set one) so ALL weather surfaces use it, not ISP geolocation.
        var savedTown = Memory.GetPreferenceValue("weather location");
        if (!string.IsNullOrWhiteSpace(savedTown))
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                var g = await new Aegis.Core.WeatherService().GeocodeAsync(savedTown!);
                if (g is { } gg) Aegis.Core.WeatherLocation.Pinned = gg;
                Location.WarmUp(); // refresh the cached location once the pinned town resolves
            });
        Location.WarmUp(); // warm the location cache at startup so the model always has it (pinned or IP)
        _ = Roku.LearnAsync(); // while the TV's reachable, remember its MAC so we can wake it from sleep later
        Memory.PruneActionLog(settings.MemoryRetentionDays);          // TASK-17b auto-prune
        Memory.PruneCaptures(settings.MemoryRetentionDays);           // TASK-CLIP1 auto-prune
        Memory.LogAction("session.start", Environment.MachineName, true); // episodic fact
        Proactive = new ProactiveRecall(Memory) { Enabled = settings.ProactiveRecallEnabled };
        StartupLearner = new StartupLearner(Memory);

        Diagnostics = new DiagnosticsStore();                          // TASK-T1 self-telemetry
        Reminders = new Aegis.Core.Reminders.ReminderStore();          // persistent reminders
        Timers = new Aegis.Core.Timers.TimerStore();                   // persistent timers + alarms
        Briefing = new Aegis.Core.Briefing.BriefingComposer(Hardware, Diagnostics, Memory, Usage, FocusLens);
        Diagnostics.Prune(settings.MemoryRetentionDays);

        // TASK-43: one gate for every external side-effect. Desktop hook is set by the
        // App after construction; fails safe (deny) until then.
        Confirm = new ConfirmationGate(Memory, (p, ct) =>
            DesktopConfirm is { } prompt ? prompt(p, ct)
                                         : Task.FromResult(new ConfirmOutcome(ConfirmDecision.Cancelled, p)));

        Resolver = new AppResolver();
        var liveContext = new LiveContext();

        // TASK-SEARCH1: name index over the user's common folders (or a "search roots" override),
        // built in the background and refreshed every 30 min.
        FileIndex = new FileIndex(() =>
        {
            var pref = Memory.GetPreferences().FirstOrDefault(p => p.Key == "search roots").Value;
            if (!string.IsNullOrWhiteSpace(pref))
                return pref.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return FileIndex.DefaultRoots();
        });
        FileIndex.StartAutoRefresh(TimeSpan.FromMinutes(30));

        // TASK-CLIP1: clipboard reads must happen on the STA UI thread.
        Func<string?> readClipboard = () =>
        {
            try
            {
                return System.Windows.Application.Current.Dispatcher.Invoke(() =>
                    System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null);
            }
            catch { return null; }
        };

        var launch = new LaunchAppTool(Resolver);
        var volume = new SetVolumeTool();
        var media = new MediaControlTool();
        var window = new WindowTool();
        var power = new PowerTool(Confirm);           // destructive → gated (desktop + remote)
        var openUrl = new OpenUrlTool(Memory);
        var winget = Winget;
        var stats = new SystemStatsTool(Hardware);

        Browser = new BrowserBridge();

        Conversation = new Aegis.Core.Memory.ConversationStore(); // persists chat across restarts — built BEFORE
                                                                  // tool registration so RecallConversationTool gets a real store

        // TASK-17: tool executor writes the action log automatically.
        var tools = new ToolRegistry(Memory);
        tools.Register(launch);
        tools.Register(volume);
        tools.Register(media);
        tools.Register(window);
        tools.Register(power);
        tools.Register(stats);
        tools.Register(new Aegis.Core.Schedule.ImportItineraryTool(ActiveVision, Memory, Confirm)); // a picture of a rota/itinerary → schedule (gated)
        tools.Register(new DiskUsageTool());           // "what's eating my disk" → largest folders, not just % free
        tools.Register(new CloseAppTool(Confirm));     // force path → gated
        tools.Register(new RestartAppTool(Resolver));
        tools.Register(openUrl);
        tools.Register(new CheckUpdatesTool(winget));
        tools.Register(new ApplyUpdateTool(winget, Confirm)); // install → gated
        tools.Register(new InstallAppTool(winget, Confirm));  // TASK-T2 install new app → gated
        tools.Register(new UninstallAppTool(winget, Confirm)); // remove an installed app → gated
        tools.Register(new ReadFileTool());                   // SEC4 read broadly (safe, content wrapped)
        tools.Register(new ListDirectoryTool());              // SEC4 (safe)
        tools.Register(new WriteFileTool(Confirm));            // SEC3 write → gated + deny-list
        tools.Register(new DeleteFileTool(Confirm));           // SEC3 delete → gated, Recycle Bin
        tools.Register(new Aegis.Core.Reminders.SetReminderTool(Reminders));   // real reminders (persist + fire)
        tools.Register(new Aegis.Core.Reminders.ListRemindersTool(Reminders));
        tools.Register(new Aegis.Core.Reminders.CancelReminderTool(Reminders));
        tools.Register(new Aegis.Core.Timers.SetTimerTool(Timers));            // TASK-LIFE4 timers + alarms
        tools.Register(new Aegis.Core.Timers.TimerStatusTool(Timers));
        tools.Register(new Aegis.Core.Timers.CancelTimerTool(Timers));
        tools.Register(new Aegis.Core.FocusLens.FocusLensReportTool(FocusLens)); // TASK-FL1 read-only FocusLens report
        tools.Register(new Aegis.Core.Briefing.DailyBriefingTool(Briefing, Reminders, Memory)); // TASK-R3/LIFE6 on-demand briefing + day
        tools.Register(new SelfReportTool(Diagnostics, Memory, Usage)); // TASK-T1 "how are you running?"
        tools.Register(new Aegis.Core.Store.StoreReportTool()); // TASK-46 read-only analytics
        tools.Register(new ListsTool(Memory, () => ShowKnowledgeRequested?.Invoke())); // named lists; "show" pops the KNOWS tab
        tools.Register(new WeatherTool(new Aegis.Core.WeatherService(), Memory)); // weather (pinned town or auto-located)
        tools.Register(new LocationTool(Location));              // "where am I" — pinned town or IP, never asks
        tools.Register(new Aegis.Core.Notify.NotifyPhoneTool(Reminders)); // phone push (Pushover) — ad-hoc, test, AND scheduled
        tools.Register(new AnnounceTool(msg => Tts!.SpeakAsync(Speak(msg), CancellationToken.None))); // say it OUT LOUD on the PC (intercom) — Tts is set by call time
        tools.Register(new TvControlTool(Roku));                 // turn on / control the Roku TV over the LAN
        tools.Register(new Aegis.Core.Schedule.ScheduleTool(Memory, () => ShowScheduleRequested?.Invoke())); // weekly schedule + visual tab
        tools.Register(new Aegis.Core.Household.AnnaHomeTool(Memory));   // TASK-ANNA1 manual arrival trigger
        tools.Register(new Aegis.Core.Household.AnnaUpdateTool(Memory)); // TASK-ANNA2/3/4 messages/medicine/schedule
        tools.Register(new RememberAliasTool(Memory));
        tools.Register(new RememberPreferenceTool(Memory));
        tools.Register(new SaveRoutineTool(Memory));
        tools.Register(new RecallTool(Memory));
        tools.Register(new Aegis.Core.Memory.RecallConversationTool(Conversation)); // search past chats
        tools.Register(new RecentActionsTool(Memory));
        tools.Register(new ForgetTool(Memory));
        tools.Register(new UndoLastTool(Memory));               // "undo that" — revert the last saved change
        tools.Register(new SaveStartupRoutineTool(StartupLearner));
        tools.Register(new DismissStartupRoutineTool(StartupLearner));
        tools.Register(new ConfirmSelfTestTool(Confirm)); // TASK-43 spine diagnostic
        tools.Register(new BrowserListTabsTool(Browser));
        tools.Register(new BrowserSwitchTabTool(Browser));
        tools.Register(new BrowserCloseTabsTool(Browser));
        tools.Register(new QueryHistoryTool(Memory, FocusLens)); // TASK-INT1 read-only "ask about my past"
        tools.Register(new DevTool(Confirm));                   // TASK-INT4 dev shortcuts (read free, build/test gated)
        tools.Register(new Aegis.Core.Dev.CodeTool(Confirm));   // coding agent: overview/search free, build/test gated, versatile
        tools.Register(new EditFileTool(Confirm));              // surgical code edits → gated
        tools.Register(new EnterGameModeTool(Resolver));        // game mode: launch CAT + Apple Music, then ask
        // Vision is Claude's eyes — the only brain now, so look_at_screen always goes through Claude.
        Aegis.Core.Api.IVisionClient ActiveVision() => _anthropic;
        tools.Register(new LookAtScreenTool(
            ActiveVision, Diagnostics, ScreenCapture.Capture, () => settings.ScreenReadDailyCap, ScreenSession));
        tools.Register(new Aegis.Core.Tools.ActOnScreenTool(     // screen acting: one-off gated OR autonomous in a task
            new ScreenActor(), Confirm, Diagnostics, () => settings.ScreenReadDailyCap, ScreenSession)); // screen=untrusted, irreversible always gated
        tools.Register(new StartScreenTaskTool(ScreenSession, Confirm)); // step 4: task-approve then autonomous
        tools.Register(new PlayMediaTool(ScreenSession)); // music playback → benign, NO approval (bounded autonomous session)
        tools.Register(new OpenStageTool(() => ShowStageRequested?.Invoke())); // "open barehands" → the Stage window
        tools.Register(new SummonPanelTool(spec => SummonPanelContentRequested?.Invoke(spec))); // put info on a glass panel
        tools.Register(new ClearPanelsTool(() => ClearPanelsRequested?.Invoke())); // "clear the panels" → dismiss them all
        tools.Register(new HologramTool((glbUrl, label, where) => ShowHologramModelRequested?.Invoke(glbUrl, label, where))); // "hologram of a dinosaur" → real 3D model
        tools.Register(new DismissHologramTool(() => ClearHologramRequested?.Invoke())); // "close the hologram" → dismiss it
        tools.Register(new FindFileTool(FileIndex));            // TASK-SEARCH1 (safe — open, non-destructive)
        tools.Register(new LocateFileTool(FileIndex));          // resolve a file's PATH for read/edit (safe, read-only)
        tools.Register(new SettingsTool(() => SettingsControls?.Invoke() ?? [], Confirm)); // work its own switches by voice
        tools.Register(new MoveWindowTool());                   // TASK-WIN1 (safe — reposition, non-destructive)
        tools.Register(new ScreenshotTool());                   // "take a screenshot" → saves a PNG (benign)
        tools.Register(new CaptureClipboardTool(Memory, readClipboard)); // TASK-CLIP1 (additive)
        tools.Register(new ListCapturesTool(Memory));           // TASK-CLIP1 (read-only)
        tools.Register(new Aegis.Core.Backup.BackupTool());      // export/list local backups (restore is tray-only)
        // Life-assistant suite (all local): notes/decisions, contacts, habits, finances, trips, documents.
        tools.Register(new RememberSkillTool(Memory));           // learning: record HOW it did a reusable task
        tools.Register(new RecallSkillTool(Memory));             // learning: recall a procedure before doing it
        tools.Register(new RecordCorrectionTool(Memory));        // correction loop: learn from a mistake, don't repeat it
        tools.Register(new RecordTool(Memory));                  // notes / decisions / ideas
        tools.Register(new ContactTool(Memory));                 // people & businesses
        tools.Register(new HabitTool(Memory));                   // wellness check-ins (tracker only)
        tools.Register(new FinanceTool(Memory));                 // bills/subscriptions/spending (no banking)
        tools.Register(new TravelTool(Memory));                  // trips + packing lists
        tools.Register(new Aegis.Core.Documents.DocumentTool()); // read local docs (txt/csv/json/docx/xlsx)
        tools.Register(new Aegis.Core.Documents.WriteDocumentTool(Confirm, Memory)); // WRITE any doc (gated); opens it + logs it for the KNOWS tab

        // Bedtime auto-sleep ("I'm going to bed" → TV on → PC sleeps on a voice-cancellable countdown). The
        // actual sleep is done HERE in the trusted host (App), not in Core — a raw suspend call, invoked only
        // when the countdown elapses with no "cancel". Reversible + scoped to the bedtime flow.
        BedtimeSleep = new Aegis.Core.Tools.BedtimeSleep(() =>
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0") { UseShellExecute = false, CreateNoWindow = true });
            }
            catch { /* best-effort */ }
            return System.Threading.Tasks.Task.CompletedTask;
        });
        tools.Register(new Aegis.Core.Tools.GoodnightTool(BedtimeSleep));

        // DND has one source of truth (Controller.IsDnd); the router and the live
        // context reach it through closures resolved after construction.
        ConversationController? controllerRef = null;
        ModeManager? modeRef = null;
        Router = new LocalIntentRouter(Resolver, volume, media, stats, Memory, window,
            setDnd: v => { if (controllerRef is not null) controllerRef.IsDnd = v; },
            openUrl: openUrl,
            setCockpit: v => CockpitToggleRequested?.Invoke(v),
            setOverlay: v => OverlayToggleRequested?.Invoke(v),
            exitMode: m => modeRef?.Exit(m) ?? "Modes aren't ready yet.",
            handoffToPhone: HandoffToPhone,
            setTheme: name => ThemeChangeRequested?.Invoke(name),
            showSchedule: () => ShowScheduleRequested?.Invoke(),
            showKnowledge: () => ShowKnowledgeRequested?.Invoke(),
            reminders: Reminders,
            bedtime: BedtimeSleep,
            showStage: () => ShowStageRequested?.Invoke(),
            handMode: on => HandModeRequested?.Invoke(on),
            summonPanel: () => SummonPanelRequested?.Invoke(),
            clearPanels: () => ClearPanelsRequested?.Invoke(),
            contentPanel: kind => ContentPanelRequested?.Invoke(kind),
            windowAction: a => WindowActionRequested?.Invoke(a),
            showHologram: onWall => ShowHologramRequested?.Invoke(onWall),
            clearHologram: () => ClearHologramRequested?.Invoke());
        liveContext.IsDnd = () => controllerRef?.IsDnd ?? false;
        liveContext.Location = () => Location.Label; // ambient: the model always knows where Zach is
        // TASK-INT2: feed context-adaptation inputs (toggle + today's focus score).
        liveContext.ContextAdaptEnabled = () => settings.ContextAdaptationEnabled;
        liveContext.FocusScoreToday = () => FocusLens.Day(DateOnly.FromDateTime(DateTime.Now))?.FocusScore;

        // TASK-MODE1/2: modes ride the router (steps run through it); seed school/work/gaming.
        Modes = new ModeManager(Memory, cmd => { var ok = Router.TryMatch(cmd, out var r); return (ok, r); });
        modeRef = Modes;
        tools.Register(new ManageModesTool(Modes));

        Cockpit = new CockpitMetrics(Hardware, Memory);

        // Claude gets the full toolset directly (no local RAG router needed — that was only to keep a small
        // local model focused). The rescue-brain slot is left null: with Claude as the only brain there's
        // nothing to rescue from.
        Brain = new Brain(client, tools, Guard, Resolver, Memory, liveContext, Usage, Conversation, ScreenSession);

        // Background jobs ("keep working, ping me when done"). Each job runs on its OWN fresh Brain (isolated
        // history, no persisted-conversation seeding, no screen session) so it can run concurrently with the
        // live turn without corrupting its history. Tools + model client + memory are shared. Registered into
        // the same ToolRegistry (Brain reads it lazily each turn, so post-construction registration is fine).
        BackgroundTasks = new Aegis.Core.Tasks.BackgroundTaskService(Memory, (goal, ct) =>
            new Brain(client, tools, Guard, Resolver, Memory, liveContext, Usage, conversation: null, screenSession: null)
                .ConverseAsync(goal, ct));
        tools.Register(new Aegis.Core.Tasks.RunInBackgroundTool(BackgroundTasks));
        tools.Register(new Aegis.Core.Tasks.CheckTasksTool(Memory));

        // Start on the configured engine/voice. Never blocks startup on a download or a missing
        // engine — falls back to a Windows voice (WinRT, so the better voices are available too).
        Tts = new SwitchableTts(BuildStartupTts(settings));

        Mic = new MicCapture();
        Mic.SetDevice(settings.MicDeviceId);
        _stt = new WhisperStt();

        Controller = new ConversationController(Mic, _stt, Brain, Router, Tts, Usage, Proactive, StartupLearner, Diagnostics, Conversation, ScreenSession);
        controllerRef = Controller;

        // TASK-L1/L2: apply the user's tuned wake sensitivity + listen window.
        Controller.WakeThreshold = (float)settings.WakeThreshold;
        Controller.SilenceTolerance = TimeSpan.FromMilliseconds(settings.ListenSilenceMs);
        Controller.MaxListen = TimeSpan.FromSeconds(settings.ListenMaxSeconds);
        Controller.VoiceBargeIn = settings.VoiceBargeIn;

        Browser.Start();
        if (WhisperStt.ModelExists)
            _ = _stt.PrewarmAsync();
    }

    // A one-line async stream for speaking a single message aloud (the announce/intercom tool).
    private static async IAsyncEnumerable<string> Speak(string s) { yield return s; await Task.CompletedTask; }

    // Pick the engine to start on. Never throws / never blocks on a download.
    private static Aegis.Core.Voice.ITtsEngine BuildStartupTts(Settings s)
    {
        try
        {
            if (s.VoiceEngine == "Piper" && Aegis.Core.Voice.PiperModels.BinaryInstalled
                && Aegis.Core.Voice.PiperModels.VoiceInstalled(s.PiperVoiceId))
                return new Aegis.Core.Voice.PiperTts(
                    Aegis.Core.Voice.PiperModels.ExePath,
                    Aegis.Core.Voice.PiperModels.ModelPath(s.PiperVoiceId),
                    Aegis.Core.Voice.PiperModels.SampleRate(s.PiperVoiceId));

            if (s.VoiceEngine == "ElevenLabs" || s.UsePremiumVoice)
            {
                var key = SecretStore.Get("elevenlabs_api_key");
                if (!string.IsNullOrWhiteSpace(key)) return new ElevenLabsTts(key, s.ElevenLabsVoiceId);
            }
            return new WinRtTts(s.WindowsVoiceName); // VOICE-B: WinRT exposes all installed voices
        }
        catch { return new WindowsTts(s.WindowsVoiceName); } // last-ditch legacy SAPI always works
    }

    /// <summary>TASK-29: swap the voice engine live. Caller supplies the key when turning on.</summary>
    public void SetPremiumVoice(bool on, string? apiKey, string voiceId)
    {
        if (on && !string.IsNullOrWhiteSpace(apiKey))
            Tts.Use(new ElevenLabsTts(apiKey, voiceId));
        else
            Tts.Use(new WindowsTts());
    }

    public void Dispose()
    {
        BackgroundTasks.Dispose();
        Controller.Dispose();
        Browser.Dispose();
        FileIndex.Dispose();
        Memory.Dispose();
        Diagnostics.MarkCleanExit();   // TASK-T1: a graceful shutdown isn't a crash
        Diagnostics.Dispose();
        Reminders.Dispose();
        Timers.Dispose();
        Hardware.Dispose();
        (Tts as IDisposable)?.Dispose();
    }
}
