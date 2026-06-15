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
    public Brain Brain { get; }
    public LocalIntentRouter Router { get; }
    public AppResolver Resolver { get; }
    public SwitchableTts Tts { get; }
    public MicCapture Mic { get; }
    public ConversationController Controller { get; }
    public MemoryStore Memory { get; }
    public BrowserBridge Browser { get; }
    public ProactiveRecall Proactive { get; }
    public StartupLearner StartupLearner { get; }
    public HardwareMonitor Hardware { get; } = new();
    public CockpitMetrics Cockpit { get; }
    public ConfirmationGate Confirm { get; }
    public DiagnosticsStore Diagnostics { get; }

    /// <summary>Set by the App (which owns the cockpit window); the router calls it for voice toggles.</summary>
    public Action<bool>? CockpitToggleRequested { get; set; }

    /// <summary>Set by the App (owns the WPF card). TASK-43 desktop approve/cancel prompt.</summary>
    public Func<ActionPayload, CancellationToken, Task<ConfirmOutcome>>? DesktopConfirm { get; set; }

    private readonly WhisperStt _stt;

    public AegisServices(string apiKey, Settings settings)
    {
        Usage = new UsageLogger(AegisPaths.DataDir);
        Guard = new SpendGuard(Usage);
        var client = new AnthropicClient(apiKey, Usage);

        Memory = new MemoryStore();
        Memory.PruneActionLog(settings.MemoryRetentionDays);          // TASK-17b auto-prune
        Memory.LogAction("session.start", Environment.MachineName, true); // episodic fact
        Proactive = new ProactiveRecall(Memory) { Enabled = settings.ProactiveRecallEnabled };
        StartupLearner = new StartupLearner(Memory);

        Diagnostics = new DiagnosticsStore();                          // TASK-T1 self-telemetry
        Diagnostics.Prune(settings.MemoryRetentionDays);

        // TASK-43: one gate for every external side-effect. Desktop hook is set by the
        // App after construction; fails safe (deny) until then.
        Confirm = new ConfirmationGate(Memory, (p, ct) =>
            DesktopConfirm is { } prompt ? prompt(p, ct)
                                         : Task.FromResult(new ConfirmOutcome(ConfirmDecision.Cancelled, p)));

        Resolver = new AppResolver();
        var liveContext = new LiveContext();

        var launch = new LaunchAppTool(Resolver);
        var volume = new SetVolumeTool();
        var media = new MediaControlTool();
        var window = new WindowTool();
        var power = new PowerTool(Confirm);           // destructive → gated (desktop + remote)
        var openUrl = new OpenUrlTool(Memory);
        var winget = new WingetUpdates();
        var stats = new SystemStatsTool(Hardware);

        Browser = new BrowserBridge();

        // TASK-17: tool executor writes the action log automatically.
        var tools = new ToolRegistry(Memory);
        tools.Register(launch);
        tools.Register(volume);
        tools.Register(media);
        tools.Register(window);
        tools.Register(power);
        tools.Register(stats);
        tools.Register(new CloseAppTool(Confirm));     // force path → gated
        tools.Register(new RestartAppTool(Resolver));
        tools.Register(openUrl);
        tools.Register(new CheckUpdatesTool(winget));
        tools.Register(new ApplyUpdateTool(winget, Confirm)); // install → gated
        tools.Register(new InstallAppTool(winget, Confirm));  // TASK-T2 install new app → gated
        tools.Register(new SelfReportTool(Diagnostics, Memory, Usage)); // TASK-T1 "how are you running?"
        tools.Register(new Aegis.Core.Store.StoreReportTool()); // TASK-46 read-only analytics
        tools.Register(new RememberAliasTool(Memory));
        tools.Register(new RememberPreferenceTool(Memory));
        tools.Register(new SaveRoutineTool(Memory));
        tools.Register(new RecallTool(Memory));
        tools.Register(new RecentActionsTool(Memory));
        tools.Register(new ForgetTool(Memory));
        tools.Register(new SaveStartupRoutineTool(StartupLearner));
        tools.Register(new DismissStartupRoutineTool(StartupLearner));
        tools.Register(new ConfirmSelfTestTool(Confirm)); // TASK-43 spine diagnostic
        tools.Register(new BrowserListTabsTool(Browser));
        tools.Register(new BrowserSwitchTabTool(Browser));
        tools.Register(new BrowserCloseTabsTool(Browser));

        // DND has one source of truth (Controller.IsDnd); the router and the live
        // context reach it through closures resolved after construction.
        ConversationController? controllerRef = null;
        Router = new LocalIntentRouter(Resolver, volume, media, stats, Memory, window,
            setDnd: v => { if (controllerRef is not null) controllerRef.IsDnd = v; },
            openUrl: openUrl,
            setCockpit: v => CockpitToggleRequested?.Invoke(v));
        liveContext.IsDnd = () => controllerRef?.IsDnd ?? false;

        Cockpit = new CockpitMetrics(Hardware, Memory);

        Brain = new Brain(client, tools, Guard, Resolver, Memory, liveContext, Usage);

        // TASK-V1: start on the configured engine/voice (Windows default; ElevenLabs if chosen).
        Tts = new SwitchableTts(new WindowsTts(settings.WindowsVoiceName));
        if (settings.VoiceEngine == "ElevenLabs" || settings.UsePremiumVoice)
        {
            var elevenKey = SecretStore.Get("elevenlabs_api_key");
            if (!string.IsNullOrWhiteSpace(elevenKey))
                Tts.Use(new ElevenLabsTts(elevenKey, settings.ElevenLabsVoiceId));
        }

        Mic = new MicCapture();
        Mic.SetDevice(settings.MicDeviceId);
        _stt = new WhisperStt();

        Controller = new ConversationController(Mic, _stt, Brain, Router, Tts, Usage, Proactive, StartupLearner, Diagnostics);
        controllerRef = Controller;

        // TASK-L1/L2: apply the user's tuned wake sensitivity + listen window.
        Controller.WakeThreshold = (float)settings.WakeThreshold;
        Controller.SilenceTolerance = TimeSpan.FromMilliseconds(settings.ListenSilenceMs);
        Controller.MaxListen = TimeSpan.FromSeconds(settings.ListenMaxSeconds);

        Browser.Start();
        if (WhisperStt.ModelExists)
            _ = _stt.PrewarmAsync();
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
        Controller.Dispose();
        Browser.Dispose();
        Memory.Dispose();
        Diagnostics.MarkCleanExit();   // TASK-T1: a graceful shutdown isn't a crash
        Diagnostics.Dispose();
        Hardware.Dispose();
        (Tts as IDisposable)?.Dispose();
    }
}
