using System.Diagnostics;
using System.IO;
using System.Windows;
using Aegis.Core.Audio;
using Aegis.Core.Secrets;
using Aegis.Core.Stt;
using Hardcodet.Wpf.TaskbarNotification;
using WpfMenuItem = System.Windows.Controls.MenuItem;
using WpfSeparator = System.Windows.Controls.Separator;

namespace Aegis.App;

public partial class App : Application
{
    private const string MutexName = "AegisSingleInstance";
    private const string ShowSignalName = "AegisShowSignal";

    private Mutex? _mutex;
    private EventWaitHandle? _showSignal;
    private TaskbarIcon? _trayIcon;
    private AegisServices? _services;
    private HudWindow? _hudWindow;
    private StatusOverlayWindow? _statusOverlay;
    private CockpitWindow? _cockpitWindow;
    private GestureCaptureWindow? _gestureWindow; // Wave B hand control (camera → cursor); off by default
    private WallModeWindow? _wallWindow;          // Wave B wall mode: ambient HUD fullscreen on the projector
    private ControlsWindow? _controls;            // one-click quick-controls flyout (tray left-click)
    private HotkeyManager? _hotkeys;
    private RemoteServer? _remoteServer;
    private BootObserver? _bootObserver;
    private ReminderService? _reminderService;
    private TimerService? _timerService;
    private BriefingScheduler? _briefingScheduler;
    private UpdateWatcher? _updateWatcher;
    private StageWindow? _stageWindow;
    private bool _stageDrive;
    private Airglass? _airglass;
    private Airglass Air => _airglass ??= new Airglass(() => _stageWindow?.PanelOverlay, () => _stageWindow);
    private ProactiveWatcher? _proactiveWatcher;
    private DayRhythm? _dayRhythm;
    private string? _remoteToken;
    private Settings _settings = new();

    public bool IsExiting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // ROOT-CAUSE INSTRUMENTATION + FIX ("data rolled back after reboot"): at early logon the user profile /
        // %APPDATA% can be momentarily unresolved, which used to send Marvin's data dir to a RELATIVE path → an
        // EMPTY memory.db/secrets.dat (data looked wiped, phone token 401'd) while the real data sat untouched.
        // Capture the raw environment to an ABSOLUTE log next to the exe (which cannot itself fall victim to the
        // bug), then WAIT for the real AppData path to resolve BEFORE any store opens.
        BootDiag($"OnStartup pid={Environment.ProcessId} args=[{string.Join(' ', e.Args)}]");
        BootDiag($"  ApplicationData='{Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)}'"
            + $" APPDATA='{Environment.GetEnvironmentVariable("APPDATA")}' USERPROFILE='{Environment.GetEnvironmentVariable("USERPROFILE")}' CWD='{Environment.CurrentDirectory}'");
        var resolvedDataDir = WaitForProfileDataDir();
        BootDiag($"  resolved DataDir='{resolvedDataDir ?? "(NULL — profile never resolved; stores may open empty)"}'");
        // One-time move to the fixed, non-redirected data dir (see AegisPaths): copies the legacy %APPDATA%\Aegis
        // store over on first run so nothing is lost, then every future launch (sandboxed or not) shares it.
        var migrated = Aegis.Core.AegisPaths.MigrateFromLegacyIfNeeded();
        BootDiag($"  legacy migration: {(migrated ? "COPIED %APPDATA%\\Aegis -> AegisData" : "not needed (already migrated or nothing to migrate)")}");

        // Catch UI-thread exceptions that would otherwise flash a crash dialog and vanish — LOG them to a
        // file so a "an error popped up and closed too fast to read" report is actually diagnosable, and
        // keep the app alive instead of dying.
        DispatcherUnhandledException += (_, ex) =>
        {
            try
            {
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(Aegis.Core.AegisPaths.DataDir, "error.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {ex.Exception}{Environment.NewLine}{Environment.NewLine}");
            }
            catch { }
            ex.Handled = true; // don't take the whole app down over one handler blowing up
        };

        // Launch marker: stamp every process start (time + args) FIRST, before anything that
        // could throw — so an autostart launch is provable after a reboot (compare to boot
        // time) even if startup later crashes. Best-effort; never blocks startup.
        try
        {
            System.IO.File.WriteAllText(
                System.IO.Path.Combine(Aegis.Core.AegisPaths.DataDir, "last_launch.txt"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  args=[{string.Join(' ', e.Args)}]  pid={Environment.ProcessId}");
        }
        catch { /* marker is diagnostics-only */ }

        // TASK-H1: surface secret-store faults visibly (balloon once the tray exists,
        // a modal box before then). Set before the first secret read below.
        SecretStore.Warn = msg => Dispatcher.Invoke(() => ShowSecretWarning(msg));

        // TASK-23: single instance — second launch pokes the first and exits.
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            // REQ-1: an ensure-launch (login autostart / wake-from-sleep resume task — both
            // pass --minimized) must be QUIET when Marvin is already up: just exit, no re-pop.
            // Only a manual re-launch (no --minimized) raises the existing window.
            if (!e.Args.Contains("--minimized"))
            {
                try { EventWaitHandle.OpenExisting(ShowSignalName).Set(); }
                catch (WaitHandleCannotBeOpenedException) { }
            }
            Shutdown();
            return;
        }

        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);
        var signalThread = new Thread(() =>
        {
            while (_showSignal.WaitOne())
                Dispatcher.Invoke(ShowMainWindow);
        }) { IsBackground = true };
        signalThread.Start();

        var apiKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")
                     ?? SecretStore.Get("anthropic_api_key");
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            var dialog = new KeyWindow();
            if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.ApiKey))
            {
                Shutdown();
                return;
            }
            apiKey = dialog.ApiKey;
            SecretStore.Set("anthropic_api_key", apiKey);
        }

        // Reliability: if a restore was staged from the tray, apply it NOW — before any store or the
        // settings file is opened, so we're never fighting a live SQLite/file lock. Best-effort; a failure
        // leaves the staging in place to retry next launch rather than half-applying.
        try
        {
            var applied = new Aegis.Core.Backup.BackupService().ApplyPendingRestore();
            if (applied.Count > 0)
                Log($"restore applied {applied.Count} file(s): {string.Join(", ", applied)}");
        }
        catch (Exception ex) { Log("restore-apply failed: " + ex); }

        _settings = Settings.Load();
        Aegis.Core.Audio.AudioOutput.DeviceId = _settings.OutputDeviceId; // speaker Marvin talks through

        // One-time switch to the green Command Deck theme so the cockpit sub-views + phone match the home
        // deck. A different theme can still be chosen afterwards in Settings (this only runs once).
        if (!_settings.DeckThemeMigrated)
        {
            _settings.ThemeId = "commanddeck";
            _settings.DeckThemeMigrated = true;
            _settings.Save();
        }

        // Local brain needs its Ollama server up. Start it (best-effort, non-blocking) BEFORE services so the
        // first turn — and the tool picker's one-time embed — don't race a cold server.
        var ollamaUp = _settings.Brain != "claude"
            ? System.Threading.Tasks.Task.Run(() => EnsureOllamaRunning(_settings.OllamaUrl))
            : null;

        _services = new AegisServices(apiKey, _settings);

        // Once the server is up, load the model + tool embeddings in the background so the first command after a
        // boot answers in ~2s instead of paying a ~40s cold model load.
        ollamaUp?.ContinueWith(_ => _services.WarmUpLocalBrain(), System.Threading.Tasks.TaskScheduler.Default);

        // TASK-34/36: HUD is a SEPARATE overlay surface (floats over games), not part of the
        // home base. SyncOverlay() shows it only when the cockpit is minimized/hidden.
        _hudWindow = new HudWindow(_services.Controller, _settings.HudCorner);
        _hudWindow.ApplyTheme(_services.Theme.Active);          // TASK-THEME0 overlay matches the theme
        _hudWindow.SetAnimation(_settings.OverlayAnimation);
        _services.Theme.Changed += t => Dispatcher.Invoke(() => _hudWindow?.ApplyTheme(t)); // live reskin

        // Always-on status pill: a tiny "is it listening / talking" badge you can keep over any screen
        // WITHOUT the cockpit. Independent of the game overlay above and of SyncOverlay's game gating.
        _statusOverlay = new StatusOverlayWindow(_services.Controller, _settings, () => _settings.Save(),
            () => SetStatusOverlayEnabled(false));
        _statusOverlay.ApplyTheme(_services.Theme.Active);
        _services.Theme.Changed += t => Dispatcher.Invoke(() => _statusOverlay?.ApplyTheme(t));
        if (_settings.StatusOverlayVisible)
        {
            _statusOverlay.Show();
            // Safety net: a rare startup hiccup can leave the pill constructed-but-hidden (observed once, at
            // rect 0,0 / not visible). Re-assert it once the UI settles so it never silently vanishes — Show()
            // is idempotent, and this also re-runs RestorePosition to place it back on-screen.
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                try { if (_settings.StatusOverlayVisible && _statusOverlay is { IsVisible: false }) _statusOverlay.Show(); }
                catch { /* best-effort */ }
            }));
        }

        // "Watch it work": the screen agent streams each step (start/look/act/gate/done); show it live on the
        // always-on-top pill so Zach can watch the autonomous task progress in real time (events arrive on a
        // tool thread — marshal to the UI).
        _services.ScreenSession.Activity += a =>
            _statusOverlay?.Dispatcher.InvokeAsync(() => _statusOverlay!.ShowScreenActivity(a));

        // TASK-C1: the cockpit is the home base — radial dashboard + Chat/Diagnostics/Voice.
        _cockpitWindow = new CockpitWindow(_services, this, _settings, () => _settings.Save());
        MainWindow = _cockpitWindow;
        _cockpitWindow.StateChanged += (_, _) => SyncOverlay();
        _cockpitWindow.IsVisibleChanged += (_, _) => SyncOverlay();
        _services.CockpitToggleRequested += on => Dispatcher.Invoke(() =>
        {
            if (on) ShowMainWindow(); else _cockpitWindow.WindowState = WindowState.Minimized;
        });
        // TASK-MODE1: mode steps + voice ("overlay off") drive the same overlay toggle as the tray/hotkey.
        _services.OverlayToggleRequested += on => Dispatcher.Invoke(() => SetOverlayEnabled(on));
        // "wall mode on/off" by voice — on the UI thread (creates the projector window); returns whether a wall
        // window actually came up, so the router's ack reflects reality instead of claiming success blindly.
        _services.WallToggleRequested = on => Dispatcher.Invoke(() => { SetWallMode(on); return _wallWindow is not null; });
        // TASK-THEME0: "switch to <theme> theme" by voice.
        _services.ThemeChangeRequested = SetThemeByName;
        // "show my schedule" — bring the cockpit up on its Schedule tab.
        _services.ShowStageRequested = () => Dispatcher.Invoke(() => ShowStage(true));
        _services.HandModeRequested = on => Dispatcher.Invoke(() => HandMode(on));
        _services.SummonPanelRequested = () => Dispatcher.Invoke(() => SummonPanel());
        _services.SummonPanelContentRequested = spec => Dispatcher.Invoke(() => SummonPanel(spec.Title, spec.Content, spec.Where, spec.Kind));
        _services.ClearPanelsRequested = () => Dispatcher.Invoke(ClearPanels);
        _services.ContentPanelRequested = kind => Dispatcher.Invoke(() => ContentPanel(kind));
        _services.WindowActionRequested = a => Dispatcher.Invoke(() => WindowActionUnderRing(a));
        _services.ShowHologramRequested = onWall => Dispatcher.Invoke(() => { System.Threading.Interlocked.Increment(ref _holoGen); ShowHologram(where: onWall ? "wall" : null); });
        _services.ShowHologramModelRequested = (glbUrl, label, where) => Dispatcher.Invoke(() => ShowHologramModel(glbUrl, label, where));
        _services.ClearHologramRequested = () => Dispatcher.Invoke(CloseHologram);
        _services.ShowScheduleRequested = () => Dispatcher.Invoke(() =>
        {
            ShowMainWindow();
            _cockpitWindow?.ShowSchedule();
        });
        // "open/show my grocery list" — bring the cockpit up on its KNOWS tab (where lists are shown).
        _services.ShowKnowledgeRequested = () => Dispatcher.Invoke(() =>
        {
            ShowMainWindow();
            _cockpitWindow?.ShowKnowledge();
        });

        _services.SettingsControls = GetSettingsControls; // so "turn on hand control" works by voice, not just in Settings
        _services.Cockpit.Start(); // TASK-M1: keep vitals live for the dashboard AND the phone /status

        // Wave B wall mode: bring the projector HUD back if it was on. (Metrics are live from Cockpit.Start above.)
        _wallMonitorOverride = _settings.WallMonitor;
        _wallMonitorId = _settings.WallMonitorId;
        // The projector often wakes up AFTER Marvin does (or gets switched off later): re-place the wall window
        // whenever the desktop's displays change, so it lands on the projector instead of sitting on a monitor.
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (_wallWindow is not null) { Monitors.FillWindow(_wallWindow, ResolveWallMonitor()); _wallWindows?.YieldToThrown(); }
        });
        if (_settings.WallModeEnabled) ShowWall();
        WireWall();

        // TASK-43: desktop confirmation card, owned by the cockpit when it's up.
        _services.DesktopConfirm = (payload, _) => Dispatcher.InvokeAsync(() =>
        {
            var dialog = new ConfirmWindow(payload)
            { Owner = _cockpitWindow is { IsVisible: true } ? _cockpitWindow : null };
            dialog.ShowDialog();
            return dialog.Outcome;
        }).Task;

        // TASK-30/32: global PTT + kill + cockpit hotkeys.
        _hotkeys = new HotkeyManager();
        _hotkeys.PttPressed += () => _services.Controller.BeginPushToTalk();
        _hotkeys.PttReleased += () => _services.Controller.EndPushToTalk();
        _hotkeys.KillPressed += () => { _services.Controller.CancelAll(); Dispatcher.Invoke(KillOverlays); };
        _hotkeys.PanicClearPressed += () => Dispatcher.Invoke(KillOverlays);
        _hotkeys.CockpitPressed += () => Dispatcher.Invoke(ToggleHomeBase);
        _hotkeys.OverlayPressed += () => Dispatcher.Invoke(() => SetOverlayEnabled(!_settings.HudVisible));

        // RestoreWakeWord BEFORE CreateTrayIcon so the tray "Wake word" checkbox reflects the
        // real enabled state (it reads Controller.WakeWordEnabled) — otherwise it shows
        // unchecked even when the wake word is actually on, which reads as "not enabled".
        RestoreWakeWord();
        CreateTrayIcon();
        EnsureWhisperModel();
        StartRemoteServer();
        TryRegisterBrowserHost();
        EnsureResumeTask();
        EnsureAutostart();

        // Real reminders: poll + announce when due (tray balloon + speak if idle).
        _reminderService = new ReminderService(_services.Reminders, FireReminder);
        _reminderService.Start();
        _timerService = new TimerService(_services.Timers, FireTimer); // TASK-LIFE4
        _timerService.Start();

        // TASK-R1: 3x-daily briefing. Starts after the tray + cockpit exist (delivery needs both).
        LoadLastBriefing(); // re-show the most recent summary so a restart doesn't lose it
        _briefingScheduler = new BriefingScheduler(
            _settings, _settings.Save, slot => DeliverBriefing(_services.Briefing.Compose(slot)));
        _briefingScheduler.Start();

        // TASK-INT3: proactive alerts (opt-in per category; DND/idle-aware; cooled down).
        _proactiveWatcher = new ProactiveWatcher(_settings, _services, FreeToSpeak,
            m => _ = _services.Tts.SpeakAsync(OneLine(m), System.Threading.CancellationToken.None),
            (title, msg) => { _trayIcon?.ShowBalloonTip(title, msg, BalloonIcon.Info); PushToPhone(msg, title); });
        _proactiveWatcher.Start();

        // Watch for app + Windows updates → phone push + a subtle desktop popup that asks if/when to install.
        _updateWatcher = new UpdateWatcher(_services, _settings, _settings.Save, Dispatcher);
        _updateWatcher.Start();

        // API account failover: tell Zach once, on the tray + phone, so a drained account doesn't go unnoticed.
        _services.KeyPool.Switched += (from, to) => Dispatcher.Invoke(() =>
        {
            var msg = $"Account {from} is out of API credits — switched to account {to}. Top up account {from} when you can.";
            Log("api-keys: " + msg);
            _trayIcon?.ShowBalloonTip("Marvin — API credits", msg, BalloonIcon.Warning);
            PushToPhone(msg, "Marvin — API credits");
        });

        // Background jobs: when one finishes, ping Zach — tray card + phone push, and speak it if he's free.
        _services.BackgroundTasks.Completed += job => Dispatcher.Invoke(() =>
        {
            var title = job.Status == "done" ? "Marvin — task done" : $"Marvin — task {job.Status}";
            var msg = job.Result.Length > 0 ? $"{job.Goal} — {job.Result}" : job.Goal;
            _trayIcon?.ShowBalloonTip(title, msg, BalloonIcon.Info);
            PushToPhone(msg, title);
            if (job.Status == "done" && FreeToSpeak())
                _ = _services!.Tts.SpeakAsync(OneLine($"Finished: {job.Goal}. {job.Result}"), System.Threading.CancellationToken.None);
        });

        // Proactive daily rhythm: morning brief + event heads-ups + evening recap, pushed to the phone
        // (and spoken/ballooned at the desk). Reaches out on its own; PC must be on to send.
        _dayRhythm = new DayRhythm(_settings, _services.Memory, _services.Reminders,
            (m, t) => PushToPhone(m, t),
            (title, msg) => _trayIcon?.ShowBalloonTip(title, msg, BalloonIcon.Info),
            text => _services.Tts.SpeakAsync(OneLine(text), System.Threading.CancellationToken.None),
            FreeToSpeak,
            () => _settings.Save());
        _dayRhythm.Start();

        // Reliability: a silent rolling backup of everything Marvin holds (schedule, reminders, memory,
        // conversation, settings). Runs off-thread so it never delays boot; skips if a backup was already
        // made in the last 6h so frequent restarts don't churn; keeps the last 10. This is the real safety
        // net — the data has no other copy.
        Task.Run(() =>
        {
            try
            {
                var backup = new Aegis.Core.Backup.BackupService();
                if (backup.NewestBackupAge() is { } age && age < TimeSpan.FromHours(6)) return;
                var r = backup.Create();
                backup.Rotate(10);
                Log($"auto-backup ok: {r.Files.Count} files, {r.Bytes} bytes → {r.Path}");
            }
            catch (Exception ex) { Log("auto-backup failed: " + ex.Message); }
        });

        // TASK-38: observe the boot-window app cluster so Marvin keeps learning the startup routine. We tag
        // logon launches with --autostart (Startup shortcut) / --minimized (resume task); either means
        // "started at logon" → record, regardless of the (Fast-Startup-unreliable) uptime clock.
        var launchedAtLogon = e.Args.Contains("--autostart") || e.Args.Contains("--minimized");
        // Upgrade an already-installed Startup shortcut so it carries --autostart from now on (idempotent).
        if (StartupManager.IsEnabled) StartupManager.SetEnabled(true, _settings.StartMinimized);
        _bootObserver = new BootObserver(_services.StartupLearner, TimeSpan.FromMinutes(15));
        _bootObserver.Start(launchedAtLogon);

        // TASK-C2: boot to the cockpit unless asked to stay in the tray (autostart/resume
        // ensure-launch, or the "start minimized" option).
        var startHidden = e.Args.Contains("--minimized") || _settings.StartMinimized;
        if (!startHidden)
            ShowCockpit();
        // TASK-MORN1: the warm morning sequence (greeting + weather + yesterday's notes + the launch offer)
        // fires once per day on the first boot. It must run REGARDLESS of whether the cockpit is shown — at a
        // real PC boot Marvin is launched minimized — so it doesn't need a visible cockpit.
        MaybeRunMorningSequence();
        SyncOverlay();
    }

    private void StartRemoteServer()
    {
        // ROOT-CAUSE FIX ("phone/tablet token dead after some restarts"): the server is now brought up AND kept
        // healed entirely on a BACKGROUND thread (StartTokenReconciler), never on the WPF dispatcher. The old
        // design started the listener from a UI-thread Task.Run→Dispatcher.Invoke and healed via a DispatcherTimer
        // — so when a startup wedged the UI thread (observed live: server up on the WRONG token, nothing logged to
        // token.log, the reconciler never ticked), the paired phone token 401'd forever and a manual relaunch was
        // the only fix. A background self-healer reads the file token, binds the server to it, and re-verifies
        // over loopback every few seconds — correcting ANY bad start within seconds regardless of the UI thread.
        BootDiag("StartRemoteServer: server bring-up + heal now run off-UI-thread (background reconciler)");
        StartTokenReconciler();
    }

    // The secrets.dat token is the SOURCE OF TRUTH. This poller continuously makes the running server
    // match it: if the file yields a token that differs from what the server is running (or the server
    // isn't up yet), rebind to the file's token. It NEVER mints — so the phone's paired token can't be
    // clobbered, and a server that somehow came up on a stale/wrong token self-corrects within ~15s
    // (no re-scan). This is the backstop for the cold-boot "token changed" bug.
    private System.Threading.Timer? _tokenReconciler;
    private int _reconciling; // reentrancy guard — ticks run on the threadpool, must not overlap a rebind
    private void StartTokenReconciler()
    {
        if (_tokenReconciler is not null) return;
        // BACKGROUND timer (NOT a DispatcherTimer): the heal must run even when the UI thread is wedged at
        // startup — that wedge is exactly what left the server on the wrong token before. First check fast so the
        // server comes up promptly, then every 5s.
        _tokenReconciler = new System.Threading.Timer(_ => ReconcileToken(), null,
            TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(5));
    }

    // Reads the file token (SOURCE OF TRUTH) and makes the live server actually serve it — bringing the server up
    // if it isn't, or rebinding if it's stranded on a stale/empty token. NEVER mints (the paired phone token is
    // never clobbered). Runs on the threadpool, so it's immune to a blocked UI thread.
    private async void ReconcileToken()
    {
        if (System.Threading.Interlocked.Exchange(ref _reconciling, 1) == 1) return; // a prior tick is still working
        try
        {
            if (_services is null || _settings is null) return; // composition not ready yet — retry next tick
            var fileTok = SecretStore.Get("remote_token");
            if (string.IsNullOrWhiteSpace(fileTok)) return;      // store not readable yet — never mint, just wait

            // Ground truth: ask our own server over loopback whether it accepts the PAIRED token. 200 = the phone
            // can connect, leave it. Anything else = rebind to the file token.
            if (_remoteServer is not null && fileTok == _remoteToken
                && await LoopbackAcceptsAsync(_settings.RemotePort, fileTok)) return;

            TokenLog($"reconcile: server not serving file token {Tok(fileTok)} (had {Tok(_remoteToken)}) — rebinding");
            BootDiag($"reconcile(bg): rebinding to {Tok(fileTok)} (had {Tok(_remoteToken)}, serverWasNull={_remoteServer is null})");
            var old = _remoteServer;
            _remoteServer = null;
            if (old is not null) { try { await old.DisposeAsync(); } catch { } }
            _remoteToken = fileTok;
            StartListener();
        }
        catch (Exception ex) { TokenLog("reconcile tick failed (will retry): " + ex.Message); BootDiag("reconcile(bg) failed: " + ex.Message); }
        finally { System.Threading.Interlocked.Exchange(ref _reconciling, 0); }
    }

    // Does our OWN running server actually accept this token? A loopback GET /status with the bearer is
    // the ground truth ("can the phone connect with this token?"). 200 = yes. Anything else (wrong token
    // 401, no listener, etc.) = the server is NOT correctly serving the paired token and must be rebound.
    // 429 (lockout) is treated as "needs rebind" too: a fresh RemoteServer instance starts with an empty
    // lockout table, so rebinding also clears any self-inflicted loopback lockout.
    private static async Task<bool> LoopbackAcceptsAsync(int port, string token)
    {
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            using var req = new System.Net.Http.HttpRequestMessage(
                System.Net.Http.HttpMethod.Get, $"http://127.0.0.1:{port}/status");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            using var resp = await http.SendAsync(req);
            return resp.StatusCode == System.Net.HttpStatusCode.OK;
        }
        catch { return false; } // no listener / refused → not serving → rebind
    }

    // NOTE: token bring-up at boot is no longer a one-shot load — the background ReconcileToken() reads the file
    // token every few seconds, never mints (a true first run mints on demand when you open the QR), and binds the
    // server to it. That subsumed the old LoadRemoteTokenResilient boot-load helper (removed 2026-09-23).

    // ABSOLUTE-path boot trail next to the exe (AppContext.BaseDirectory) — deliberately NOT in DataDir, so it
    // still records even when the DataDir bug is what we're diagnosing. Captures the cold-boot environment.
    private static void BootDiag(string msg)
    {
        try
        {
            System.IO.File.AppendAllText(
                Path.Combine(AppContext.BaseDirectory, "boot-diag.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {msg}{Environment.NewLine}");
        }
        catch { /* diagnostics must never break startup */ }
    }

    // Wait (bounded, ~30s) for the user profile so %APPDATA% resolves to the REAL dir before opening any store —
    // the fix for the empty-DB-at-cold-boot data-loss window. Instant when the profile is already up (the normal
    // case); only actually waits at a slow cold boot. Returns the resolved dir, or null if it never resolved.
    private static string? WaitForProfileDataDir()
    {
        for (var i = 0; i < 60; i++)
        {
            var d = Aegis.Core.AegisPaths.TryDataDir();
            if (d is not null) { if (i > 0) BootDiag($"  profile ready after ~{i * 500}ms"); return d; }
            System.Threading.Thread.Sleep(500);
        }
        return null;
    }

    // General append-only trail (%APPDATA%\Aegis\error.log) for boot-time events worth keeping — restore
    // applies, backup failures, and the like. Best-effort; never throws into startup.
    // Bring the Ollama SERVER up if the endpoint isn't reachable (the local brain needs it on boot). Verified on a
    // reboot-simulation: launching the tray GUI ("ollama app.exe") does NOT reliably bind port 11434 when started
    // programmatically, so we run `ollama.exe serve` directly (the CLI server, which binds), then POLL until it's
    // actually up — so the first turn + the tool-picker's one-time embed don't race a cold server. Best-effort:
    // if it never comes up, the first local turn reports "Ollama isn't reachable", which is honest.
    internal static bool EnsureOllamaRunning(string baseUrl)
    {
        if (OllamaReachable(baseUrl, TimeSpan.FromSeconds(2))) return true;

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var serve = Path.Combine(local, "Programs", "Ollama", "ollama.exe");           // CLI — binds the port
        var gui = Path.Combine(local, "Programs", "Ollama", "ollama app.exe");          // GUI — fallback only
        var started = false;
        try
        {
            if (System.IO.File.Exists(serve))
            // ShellExecute, NOT UseShellExecute=false: the latter makes the server inherit Marvin's std handles; when
            // those are a pipe nobody reads, Ollama's startup logging fills it and the server stalls for minutes.
            { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(serve, "serve") { UseShellExecute = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden }); started = true; Log("starting Ollama: ollama.exe serve"); }
            else if (System.IO.File.Exists(gui))
            { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(gui) { UseShellExecute = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden }); started = true; Log("starting Ollama: ollama app.exe (fallback)"); }
            else { Log("Ollama not found under " + Path.Combine(local, "Programs", "Ollama")); return false; }
        }
        catch (Exception ex) { Log("Ollama start failed: " + ex.Message); return false; }

        // Poll up to ~90s for the server to bind (cold GPU start; a just-killed server can leave the port briefly busy).
        for (var i = 0; i < 90 && started; i++)
        {
            if (OllamaReachable(baseUrl, TimeSpan.FromSeconds(1))) { Log("Ollama is up"); return true; }
            System.Threading.Thread.Sleep(1000);
        }
        Log("Ollama did not become reachable in time");
        return false;
    }

    private static bool OllamaReachable(string baseUrl, TimeSpan timeout)
    {
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = timeout };
            var resp = http.GetAsync(new Uri(new Uri(Aegis.Core.Api.OllamaUrl.Normalize(baseUrl)), "/api/tags")).GetAwaiter().GetResult();
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    private static void Log(string msg)
    {
        try
        {
            System.IO.File.AppendAllText(
                Path.Combine(Aegis.Core.AegisPaths.DataDir, "error.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}{Environment.NewLine}");
        }
        catch { /* logging must never break startup */ }
    }

    // Append-only token-decision trail (in %APPDATA%\Aegis\token.log) so a reboot that still misbehaves
    // leaves EVIDENCE of exactly what happened to the token — load / reconcile / mint — instead of guesswork.
    private static void TokenLog(string msg)
    {
        try
        {
            var path = Path.Combine(Aegis.Core.AegisPaths.DataDir, "token.log");
            // keep it from growing forever: trim to the last ~80 lines occasionally
            if (File.Exists(path) && new FileInfo(path).Length > 16_000)
            {
                var keep = File.ReadAllLines(path);
                File.WriteAllLines(path, keep[^Math.Min(80, keep.Length)..]);
            }
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}{Environment.NewLine}");
        }
        catch { /* logging must never break startup */ }
    }

    private static string Tok(string? t) => string.IsNullOrEmpty(t) ? "(none)" : (t.Length <= 6 ? t : t[..6] + "…");

    // The phone-facing access token. Generated once, persisted in the secret store, and
    // re-minted only on explicit user request (TASK-H2). NOT auto-expiring.
    private static string NewRemoteToken() =>
        Convert.ToBase64String(Guid.NewGuid().ToByteArray())
            .Replace("/", "_").Replace("+", "-").TrimEnd('=');

    private string? _boundTailnetIp;
    private System.Windows.Threading.DispatcherTimer? _tailnetWatch;

    private void StartListener()
    {
        // SEC5: bind to loopback + the Tailscale IP only (TailnetHost returns the 100.x address
        // when Tailscale is up; the server ignores the machine-name fallback for binding).
        var host = TailnetHost();
        _boundTailnetIp = host;
        _remoteServer = new RemoteServer(_services!.Controller, _remoteToken!, _settings.RemotePort, BuildStatus, host, _settings.AllowLanAccess);
        BootDiag($"StartListener: binding {host}:{_settings.RemotePort} token={Tok(_remoteToken)}");
        _ = Task.Run(async () =>
        {
            try { await _remoteServer.StartAsync(); }
            catch (Exception ex)
            {
                BootDiag("StartListener: StartAsync failed: " + ex.Message);
                Dispatcher.BeginInvoke(() => MessageBox.Show(
                    $"Remote server failed to start on port {_settings.RemotePort}: {ex.Message}",
                    "Marvin", MessageBoxButton.OK, MessageBoxImage.Warning));
            }
        });
        // StartListener now runs on the reconciler's BACKGROUND thread; EnsureTailnetWatch spins a DispatcherTimer,
        // which must be created on the UI dispatcher — marshal it there (best-effort; loopback/LAN already work).
        Dispatcher.BeginInvoke(new Action(EnsureTailnetWatch));
    }

    // BOOT RACE FIX: at logon Marvin often starts BEFORE Tailscale connects, so the phone door binds
    // loopback-only (machine-name fallback) and the phone can't reach it → the "re-scan every startup"
    // pain. Poll until the 100.x address appears, then rebind the listener to it — the paired phone
    // reconnects on its own (token unchanged), no re-scan. (Same door the voice hand-off uses.)
    private void EnsureTailnetWatch()
    {
        if (_boundTailnetIp is not null && _boundTailnetIp.StartsWith("100.", StringComparison.Ordinal)) return;
        if (_tailnetWatch is not null) return;
        _tailnetWatch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
        _tailnetWatch.Tick += async (_, _) =>
        {
            _tailnetHost = null; // force re-resolve
            var host = TailnetHost();
            if (!host.StartsWith("100.", StringComparison.Ordinal)) return; // Tailscale still not up — keep waiting
            _tailnetWatch!.Stop();
            _tailnetWatch = null;
            if (host == _boundTailnetIp) return;
            if (_remoteServer is not null) { try { await _remoteServer.DisposeAsync(); } catch { } _remoteServer = null; }
            StartListener(); // rebinds with the 100.x now that the tailnet is up
        };
        _tailnetWatch.Start();
    }

    // TASK-H2: revoke a leaked QR/link. Mints a fresh token, restarts the listener so every
    // old bearer 401s immediately, then pops a new QR. No auto-expiry (that would strand the
    // phone with no warning); revocation is deliberate and user-initiated.
    private async void RegeneratePhoneToken()
    {
        if (_services is null) return;

        var fresh = NewRemoteToken();
        if (!SecretStore.Set("remote_token", fresh))
        {
            // H1 guard: store unreadable — old token still works, nothing was clobbered.
            ShowSecretWarning("Couldn't regenerate the phone token — the secret store isn't readable. Your existing token is unchanged.");
            return;
        }
        _remoteToken = fresh;
        _tailnetHost = null; // re-resolve in case Tailscale came up since launch

        // Bounce the listener so connections carrying the old token are rejected at once.
        if (_remoteServer is not null)
        {
            try { await _remoteServer.DisposeAsync(); } catch { /* already down */ }
            _remoteServer = null;
        }
        StartListener();

        ShowQrWindow(); // fresh QR for re-pairing (server already aligned to the new token above)
    }

    // A due reminder: always a tray balloon; speak it too if Marvin is idle and voice is on
    // (so it never talks over an in-flight turn).
    private void FireReminder(string text)
    {
        _trayIcon?.ShowBalloonTip("Marvin — reminder", text, BalloonIcon.Info);
        PushToPhone($"⏰ {text}", "Marvin — reminder");
        var c = _services?.Controller;
        if (c is { SpeakEnabled: true, State: Aegis.Core.AssistantState.Idle })
            _ = _services!.Tts.SpeakAsync(OneLine($"Reminder: {text}"), System.Threading.CancellationToken.None);
    }

    // Real phone push (Pushover) so a reminder/alert reaches the phone even with the Marvin page closed.
    // Best-effort + opt-in: no-op unless the user enabled it AND saved their keys. PC must be on to send.
    private void PushToPhone(string message, string? title = null)
    {
        if (_settings.PhonePushEnabled && Aegis.Core.Notify.PhonePush.Configured)
            _ = Aegis.Core.Notify.PhonePush.SendAsync(message, title);
    }

    // TASK-LIFE4: a timer/alarm fired. Tray balloon ALWAYS (shows even over a game — it's expected, you
    // set it), spoken when free to speak. Respects DND for the voice, but the visual still surfaces.
    private void FireTimer(Aegis.Core.Timers.CountdownTimer t)
    {
        var isAlarm = t.Kind == "alarm";
        var named = t.Label.Length > 0 ? t.Label : (isAlarm ? "Alarm" : "Timer");
        var balloon = isAlarm
            ? $"{named} — {Aegis.Core.Reminders.SetReminderTool.FormatWhen(t.DueUtc.ToLocalTime())}"
            : (t.Label.Length > 0 ? $"\"{t.Label}\" timer is up." : "Timer's up.");
        _trayIcon?.ShowBalloonTip(isAlarm ? "Marvin — alarm ⏰" : "Marvin — timer ⏲", balloon, BalloonIcon.Info);
        PushToPhone((isAlarm ? "⏰ " : "⏲ ") + balloon, isAlarm ? "Marvin — alarm" : "Marvin — timer");

        var c = _services?.Controller;
        if (c is { SpeakEnabled: true } && !c.IsDnd)
        {
            var spoken = isAlarm
                ? (t.Label.Length > 0 ? $"{t.Label}. " : "") + $"It's {t.DueUtc.ToLocalTime():h:mm tt}."
                : (t.Label.Length > 0 ? $"Your {t.Label} timer is up." : "Time's up.");
            _ = _services!.Tts.SpeakAsync(OneLine(spoken), System.Threading.CancellationToken.None);
        }
    }

    private static async IAsyncEnumerable<string> OneLine(string s) { yield return s; await Task.CompletedTask; }

    // TASK-R2: ALWAYS drop the cockpit card (source of truth) + a subtle tray ping; speak ONLY if
    // Zach is free — not gaming, not DND, Marvin idle, and actually at the desk. Never interrupt.
    private Aegis.Core.Briefing.Briefing? _lastBriefing;
    private static string LastBriefingPath => System.IO.Path.Combine(Aegis.Core.AegisPaths.DataDir, "last_briefing.json");

    private void DeliverBriefing(Aegis.Core.Briefing.Briefing b)
    {
        _lastBriefing = b;
        // Persist so the summary survives a restart (and can be re-shown) instead of vanishing.
        try { System.IO.File.WriteAllText(LastBriefingPath, System.Text.Json.JsonSerializer.Serialize(b)); } catch { }
        // Don't auto-pop the briefing card over the cockpit (it was in the way) — it's still spoken, shown as a
        // tray notification, and available on demand via tray → "Show last briefing".
        _trayIcon?.ShowBalloonTip($"Marvin · {b.Slot} briefing", b.Spoken, BalloonIcon.Info);
        if (FreeToSpeak())
            _ = _services!.Tts.SpeakAsync(OneLine(b.Spoken), System.Threading.CancellationToken.None);
    }

    // Re-show the most recent saved briefing on startup so it's waiting on the cockpit, not gone.
    private void LoadLastBriefing()
    {
        try
        {
            if (!System.IO.File.Exists(LastBriefingPath)) return;
            var b = System.Text.Json.JsonSerializer.Deserialize<Aegis.Core.Briefing.Briefing>(
                System.IO.File.ReadAllText(LastBriefingPath));
            if (b is not null) _lastBriefing = b; // remembered for "Show last briefing"; not auto-popped on the cockpit
        }
        catch { /* a bad/old file just means no carried-over summary */ }
    }

    // Tray "Show last briefing": bring the cockpit up and re-show the summary (or compose a fresh
    // one if none has fired yet this install).
    private void ShowLastBriefing()
    {
        ShowMainWindow();
        if (_lastBriefing is { } b) _cockpitWindow?.ShowBriefing(b);
        else DeliverBriefing(_services!.Briefing.Compose("now"));
    }

    private bool FreeToSpeak() =>
        _services is { } s
        && s.Controller is { IsDnd: false, State: Aegis.Core.AssistantState.Idle }
        && !Aegis.Core.FullscreenDetector.IsFullscreenAppForeground()   // not mid-game
        && UserActivity.IdleTime() < TimeSpan.FromMinutes(10);          // at the desk, not AFK

    // TASK-THEME0: overlay animation level (full/reduced/off) — persisted + applied live.
    private void SetOverlayAnimation(string level)
    {
        _settings.OverlayAnimation = level;
        _settings.Save();
        _hudWindow?.SetAnimation(level);
    }

    // TASK-THEME0: switch the active theme, persist it (so it survives restarts), and apply it live.
    // Marshalled to the UI thread because it mutates WPF brushes — safe from the picker OR a voice route.
    public void SetTheme(string id) => Dispatcher.Invoke(() =>
    {
        _settings.ThemeId = id;
        _settings.Save();
        _services?.Theme.SetActive(id); // mutates shared brushes + raises Changed → cockpit/overlay retint
    });

    // Voice/remote: resolve a spoken theme name → id, switch, and acknowledge. null = not a theme phrase.
    public string? SetThemeByName(string spoken)
    {
        var s = spoken.Trim().ToLowerInvariant();
        var match = Theming.Themes.All.FirstOrDefault(t =>
            s.Contains(t.Name.ToLowerInvariant()) || s.Contains(t.Id));
        match ??= s.Contains("arcane") ? Theming.Themes.ById("arcanestudy")
                : s.Contains("candlelit") || s.Contains("library") ? Theming.Themes.ById("library")
                : s.Contains("forest") || s.Contains("wild") ? Theming.Themes.ById("deepwild")
                : null;
        if (match is null) return null;
        SetTheme(match.Id);
        return $"{match.Name} theme on. {match.Status}";
    }

    private void ShowSecretWarning(string message)
    {
        if (_trayIcon is not null)
            _trayIcon.ShowBalloonTip("Marvin — secret store", message, BalloonIcon.Warning);
        else
            MessageBox.Show(message, "Marvin — secret store", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void ShowDiagnostics()
    {
        if (_services is not { } s) return;
        new DiagnosticsWindow(() => Aegis.Core.Diag.DiagnosticsReport.Build(s.Diagnostics, s.Memory, s.Usage)).Show();
    }

    // Reliability: open the cockpit to the "what Marvin knows about you" tab.
    private void ShowKnowledge()
    {
        ShowMainWindow();
        _cockpitWindow?.ShowKnowledge();
    }

    // Reliability: undo the last saved change (fact/alias/routine/schedule/list), with a peek + confirm.
    private void UndoLastChange()
    {
        if (_services is not { } s) return;
        var next = s.Memory.PeekUndo();
        if (next is not { } n)
        {
            MessageBox.Show("There's nothing to undo — no reversible change has been saved.",
                "Marvin — undo", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var ok = MessageBox.Show($"Undo the last change?\n\nI {n.Label}.\n\nThis restores the previous state.",
            "Marvin — undo", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (ok != MessageBoxResult.Yes) return;
        var label = s.Memory.UndoLast();
        _cockpitWindow?.RefreshKnowledgeIfVisible();
        MessageBox.Show(label is null ? "Nothing to undo." : $"Undone: {label}.",
            "Marvin — undo", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void TryRegisterBrowserHost()
    {
        try { NativeHostInstaller.EnsureRegistered(); }
        catch { /* browser hands are optional; degrade silently */ }
    }

    // TASK-M1: the phone /status payload — live vitals + voice state, read-only. Reads the
    // cockpit's cached snapshot (immutable record) so it's safe off the request thread.
    private object BuildStatus()
    {
        _services?.RecordPhonePoll(); // HAND1: a /status poll = the phone app is alive right now
        var state = (_services?.Controller.State ?? Aegis.Core.AssistantState.Idle).ToString().ToLowerInvariant();
        // HAND1: a queued hand-off the phone hasn't shown yet (picked up by id on its poll).
        object? handoff = _services?.PendingHandoff is { } h ? new { id = h.Id, text = h.Text } : null;
        // TASK-THEME0: the active theme's colours so the phone page recolours to match.
        var theme = ThemePayload();
        var s = _services?.Cockpit.Last;
        if (s is null) return new { state, machine = Environment.MachineName, handoff, theme };
        double? weatherF = s.WeatherTempC is { } c ? Math.Round(c * 9 / 5 + 32) : null;
        return new
        {
            state,
            clock = s.Now.ToString("HH:mm:ss"),
            machine = Environment.MachineName,
            cpu = new { load = s.CpuLoad, temp = s.CpuTempC },
            gpu = new { load = s.GpuLoad, temp = s.GpuTempC, name = s.GpuName, vramUsed = s.VramUsedGb, vramTotal = s.VramTotalGb },
            ram = new { usedGb = s.RamUsedGb, load = s.RamLoad },
            disk = new { freePct = Math.Round(s.DiskFreePct), label = s.DiskLabel },
            weatherF,
            weatherDesc = s.WeatherDesc,
            nowPlaying = s.NowPlaying,
            feed = s.ActionFeed,
            handoff,
            theme,
        };
    }

    // TASK-THEME0: active theme colours for the phone page (hex strings; crit mirrors the cockpit —
    // red only on cyberpunk, the theme's warm warning otherwise).
    private object? ThemePayload()
    {
        if (_services is not { } sv) return null;
        var t = sv.Theme.Active;
        string Hex(System.Windows.Media.Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        return new
        {
            name = t.Name,
            accent = Hex(t.AccentPrimary),
            glow = Hex(t.Glow),
            warn = Hex(t.Warning),
            crit = t.Id == "cyberpunk" ? "#FF4757" : Hex(t.Warning),
            bg = Hex(t.BgBase),
            surface = Hex(t.BgSurface),
            text = Hex(t.TextBright),
            dim = Hex(t.TextDim),
        };
    }

    // REQ-1: if autostart is on, make sure the wake-from-sleep task exists (self-heal —
    // e.g. it was added in this version, or a cleanup removed it). Quiet and idempotent.
    private void EnsureResumeTask()
    {
        try { if (StartupManager.IsEnabled && !ResumeTask.Exists()) ResumeTask.Register(); }
        catch { /* scheduler is best-effort; the Run key still covers login */ }
    }

    // Self-heal the autostart entry every startup: re-point it at THIS exe with the correct minimized flag, so a
    // rebuild to a new output path (or a changed StartMinimized) never leaves a stale/wrong-mode launcher (the
    // "it launched the OLD Marvin / stayed hidden" bug). SetEnabled writes BOTH the Startup-folder shortcut and
    // the HKCU Run key — two independent non-admin logon mechanisms, so a login where one doesn't fire (a
    // Startup item disabled in Task Manager, a folder-item hiccup) is covered by the other. The single-instance
    // mutex makes a double-launch a silent no-op.
    private void EnsureAutostart()
    {
        try { if (StartupManager.IsEnabled) StartupManager.SetEnabled(true, _settings.StartMinimized); }
        catch { /* best-effort */ }
    }

    // The ?v= cache-buster makes a fresh scan fetch the CURRENT page even if the phone cached an
    // older one (bump it when the page changes). The token still rides the # fragment; /status and
    // /command are relative so the query doesn't affect them.
    private const string PageVersion = "7"; // + phone Stop button (barge-in)
    private string RemoteUrl =>
        $"http://{RemoteHost()}:{_settings.RemotePort}/?v={PageVersion}#{_remoteToken}";

    // With home-network access on, pair new devices over the LAN (a Fire tablet can't reach the tailnet IP);
    // otherwise use the tailnet host. The phone that's already paired keeps its stored token either way.
    private string RemoteHost() =>
        _settings.AllowLanAccess && LocalLanIp() is { } lan ? lan : TailnetHost();

    // TASK-19R: the QR host must be reachable from the phone over the tunnel. The bare
    // Windows machine name does NOT resolve on cellular — use the Tailscale 100.x address
    // (querying the CLI once, cached). Fall back to the machine name only if Tailscale
    // isn't up, in which case same-LAN still works and the QR window warns about it.
    private string? _tailnetHost;
    private string TailnetHost()
    {
        if (_tailnetHost is not null) return _tailnetHost;
        try
        {
            var psi = new ProcessStartInfo("tailscale", "ip -4")
            {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p is not null)
            {
                var ip = p.StandardOutput.ReadLine()?.Trim();
                p.WaitForExit(3000);
                // CRITICAL: `tailscale ip` reports the assigned 100.x EVEN WHEN Tailscale is STOPPED, but
                // that address is then NOT on any interface — binding a server to it throws "requested
                // address is not valid in its context" (WSAEADDRNOTAVAIL) and kills the whole remote server.
                // So only accept the 100.x if it's ACTUALLY bound to a live local interface right now.
                if (!string.IsNullOrWhiteSpace(ip) && ip.StartsWith("100.", StringComparison.Ordinal) && IsLocalAddress(ip))
                    return _tailnetHost = ip;
            }
        }
        catch { /* Tailscale not installed / not on PATH — fall through */ }
        // Do NOT cache the fallback — Tailscale may simply not be up YET at boot. Returning it
        // uncached lets the next call (and the tailnet watcher) re-resolve once the tunnel connects.
        return Environment.MachineName;
    }

    // Is this IP actually assigned to a live network interface on THIS machine right now? (A stopped
    // Tailscale still advertises its 100.x via the CLI, but the address isn't bindable until it's up.)
    private static bool IsLocalAddress(string ip)
    {
        try
        {
            if (!System.Net.IPAddress.TryParse(ip, out var target)) return false;
            return System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(ni => ni.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
                .SelectMany(ni => ni.GetIPProperties().UnicastAddresses)
                .Any(a => a.Address.Equals(target));
        }
        catch { return false; }
    }

    private void EnsureWhisperModel()
    {
        if (WhisperStt.ModelExists) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await WhisperStt.DownloadModelAsync();
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() => MessageBox.Show(
                    $"Whisper model download failed: {ex.Message}\nVoice input won't work until it succeeds (restart to retry).",
                    "Marvin", MessageBoxButton.OK, MessageBoxImage.Warning));
            }
        });
    }

    private void RestoreWakeWord()
    {
        if (!_settings.WakeWordEnabled) return;
        if (!Aegis.Core.Activation.OpenWakeWordModels.Exist) return; // download happens on manual toggle
        // Not surfaced as a popup at boot, but never swallowed silently: a failed mic open here left the wake word
        // deaf with nothing in the log. MicCapture's watchdog keeps retrying the open on its own.
        try { _services!.Controller.EnableWakeWord(); }
        catch (Exception ex) { Aegis.Core.Activation.WakeDiag.Log($"wake word enable failed at startup: {ex.GetBaseException().Message}"); }
    }

    private void CreateTrayIcon()
    {
        var menu = new System.Windows.Controls.ContextMenu();

        // Everything Marvin can be told to do now lives in the cockpit's SETTINGS tab (rendered from
        // GetSettingsControls()), and the most-used toggles are one left-click away in the quick-controls
        // flyout — so the tray menu is just the two things that have to exist outside the app: open it, quit it.
        var show = new WpfMenuItem { Header = "Show Marvin" };
        show.Click += (_, _) => ShowMainWindow();

        var settings = new WpfMenuItem { Header = "Settings…" };
        settings.Click += (_, _) => { ShowMainWindow(); _cockpitWindow?.ShowSettings(); };

        var exit = new WpfMenuItem { Header = "Exit" };
        exit.Click += (_, _) => ExitApplication();

        menu.Items.Add(show);
        menu.Items.Add(settings);
        menu.Items.Add(new WpfSeparator());
        menu.Items.Add(exit);

        menu.Opened += (_, _) =>
        {
            var usage = _services!.Usage;
            if (_trayIcon is not null) _trayIcon.ToolTipText = $"Marvin — ${usage.CostToday():0.####} today / ${usage.CostThisMonth():0.##} this month";
        };

        _trayIcon = new TaskbarIcon
        {
            ToolTipText = "Marvin",
            IconSource = new System.Windows.Media.Imaging.BitmapImage(
                new Uri("pack://application:,,,/Assets/aegis.ico")),
            ContextMenu = menu,
        };
        _trayIcon.TrayMouseDoubleClick += (_, _) => ShowMainWindow();
        _trayIcon.TrayLeftMouseUp += (_, _) => ShowControls(); // single click → quick controls, no menu digging
    }

    // One-click quick-controls flyout: the most-used toggles without the right-click menu. Mirrors + drives the
    // same tray menu items so state stays consistent everywhere.
    // Open the Stage. drive=false → the barehands demo board; drive=true → HAND MODE (corner hand-pad that
    // moves the real OS cursor). One camera window at a time; reopen if the mode changes.
    private void ShowStage(bool drive)
    {
        if (_stageWindow is { IsVisible: true } && _stageDrive == drive) { try { _stageWindow.Activate(); } catch { } return; }
        _stageWindow?.Close();
        _stageDrive = drive;
        _stageWindow = new StageWindow(drive);
        // Hand controls for the floating hologram: grab it to orbit, two fists to scale. They ask Airglass, which
        // reads the live projection — so they work whenever one is up (and no-op when it isn't).
        _stageWindow.IsOverHologram = (px, py) => Air.OnHologram(px, py);
        _stageWindow.HoloGrab = on => Air.Hologram?.SetGrab(on);
        _stageWindow.HoloRotate = (yaw, pitch) => Air.Hologram?.Rotate(yaw, pitch);
        _stageWindow.HoloScaleTo = m => Air.Hologram?.ScaleTo(m);
        _stageWindow.FlingToWall = FlingToWall;   // fling a grabbed window toward the projector → it goes up there
        _stageWindow.WallSide = WallSide;
        // Only clear the field if IT is still the current window — closing an OLD stage (e.g. when restarting
        // hand mode) must not null out the reference to the NEW one and orphan it (orphan = phantom claps nobody
        // can stop via the toggle).
        var stage = _stageWindow;
        stage.Closed += (_, _) => { if (ReferenceEquals(_stageWindow, stage)) _stageWindow = null; _services?.Wall.Touch(); };
        _services?.Wall.Touch(); // the wall lets go of the webcam while hand mode has it (and takes it back after)
        stage.Show();
        if (!drive) { try { _stageWindow.Activate(); } catch { } } // hand-pad stays non-activating so clicks land elsewhere
    }

    // "activate hand mode" → open barehands full-screen. Hand mode and barehands are one and the same now: the
    // full glass interface (grab/throw/stretch/clap the panels), NOT an OS-cursor driver — so it never injects
    // stray clicks on the real desktop (a passer-by can at most nudge a glass panel).
    private void HandMode(bool on)
    {
        if (on) ShowStage(drive: true); // barehands controlling your real windows (grab + move via SetWindowPos)
        else
        {
            // Close EVERY stage window, not just the tracked one: if a reference was ever lost, an orphaned stage
            // keeps firing gestures (phantom claps = show desktop) and the toggle could never actually stop it.
            foreach (var w in Application.Current.Windows.OfType<StageWindow>().ToList())
                try { w.Close(); } catch { }
            _stageWindow = null;
        }
    }

    // Summon a glass panel into the hand-mode overlay (turning hand mode on first if needed). Summon-only:
    // nothing shows until this is called; ClearPanels dismisses them.
    private void SummonPanel(string title = "New panel", string? body = null, string? where = null, string? kind = null)
    {
        // On the wall the panels get their own overlay filling the projector — the hand-mode overlay has to stay
        // on the main screen, since the tracker maps the hand into THAT screen's coordinates.
        var spec = new Core.Panels.PanelSpec(title, body ?? "", where, kind);
        // With the wall up, a wall panel IS a wall card — one canvas, numbered, read from the couch.
        if (_wallWindow is not null && string.Equals(where, "wall", StringComparison.OrdinalIgnoreCase))
        {
            _services!.Wall.ShowCard(Core.Wall.WallCard.From(title, kind ?? "text", body));
            return;
        }
        if (Air.SummonOnWall(spec, ResolveWallMonitor())) return;
        if (_stageWindow is not null && _stageDrive) { _stageWindow.SummonPanel(title, body, kind); Air.Restack(); return; }
        HandMode(true);
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        t.Tick += (_, _) => { t.Stop(); _stageWindow?.SummonPanel(title, body, kind); }; // let the overlay come up first
        t.Start();
    }

    private void ClearPanels() => Air.ClearPanels();

    // Point + voice: act on the window the ring is over ("close/maximize/minimize this"). Only in hand mode.
    private void WindowActionUnderRing(string action)
    {
        if (_stageWindow is not null && _stageDrive) _stageWindow.ActOnWindowUnderRing(action);
    }

    /// <summary>Which display a hologram/panel lands on. "wall" = the projector (wall mode's display), anything
    /// else = the main screen. Explicit, not implied by wall mode being on, so "show me a hologram" at the desk
    /// still appears in front of you.</summary>
    private static Monitors.Info TargetScreen(string? where) =>
        string.Equals(where, "wall", StringComparison.OrdinalIgnoreCase) ? ResolveWallMonitor()
            : Monitors.All().FirstOrDefault(m => m.IsPrimary) ?? Monitors.All()[0];

    // Airglass: a floating hologram over the desktop — the geodesic core, or a real 3D model (glb) of a subject.
    private void ShowHologram(string? modelPath = null, string? label = null, string? where = null) =>
        Air.ShowHologram(modelPath, label, TargetScreen(where));

    // Bumped by every show AND every close. A model download that finishes after a newer request (or after a
    // dismiss) must NOT appear — live bug 2026-10-26: "dismiss the hologram" landed mid-download, reported
    // "dismissed", then the earth popped up anyway and stuck.
    private int _holoGen;

    // Download a glb model (from Poly Pizza) into the stage assets so it loads same-origin, then show it.
    private async void ShowHologramModel(string glbUrl, string label, string? where = null)
    {
        var gen = System.Threading.Interlocked.Increment(ref _holoGen);
        try
        {
            var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "stage", "holo");
            System.IO.Directory.CreateDirectory(dir);
            foreach (var f in System.IO.Directory.GetFiles(dir)) try { System.IO.File.Delete(f); } catch { }
            var name = "m" + Guid.NewGuid().ToString("N") + ".glb";
            using (var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(30) })
            {
                var bytes = await http.GetByteArrayAsync(glbUrl);
                await System.IO.File.WriteAllBytesAsync(System.IO.Path.Combine(dir, name), bytes);
            }
            Dispatcher.Invoke(() => { if (gen == _holoGen) ShowHologram("holo/" + name, label, where); });
        }
        catch
        {
            // couldn't fetch the model → geodesic fallback (unless it was dismissed/replaced meanwhile)
            Dispatcher.Invoke(() => { if (gen == _holoGen) ShowHologram(null, label, where); });
        }
    }
    private void CloseHologram()
    {
        System.Threading.Interlocked.Increment(ref _holoGen); // cancels any hologram still downloading
        Air.CloseHologram();
    }

    // Panic escape hatch (Ctrl+Alt+H, and folded into the Kill hotkey): force-clear EVERY barehands overlay —
    // holograms, glass panels, and the hand-mode ring/tracker. They're transparent + click-through, so you can't
    // click them away; this is the reliable local kill for anything stuck on screen. Enumerates windows so an
    // orphaned one (lost reference) still dies.
    private void KillOverlays()
    {
        foreach (var w in Application.Current.Windows.OfType<StageWindow>().ToList())
            try { w.Close(); } catch { }   // the StageWindow hosts the ring overlay + the main screen's panels
        _stageWindow = null;
        System.Threading.Interlocked.Increment(ref _holoGen); // a hologram still downloading must not reappear
        Air.KillAll();                     // the projection + any wall-panel overlay, orphans included
    }

    // Quick content panel — fetch the content directly (no brain round-trip) and summon it.
    private void ContentPanel(string kind)
    {
        if (_services is null) return;
        switch (kind)
        {
            case "day":
                var b = _services.Briefing.Compose("now");
                var body = string.Join("\n\n", b.Sections.Select(s =>
                    s.Title + "\n" + string.Join("\n", s.Lines)));
                SummonPanel("Today", string.IsNullOrWhiteSpace(body) ? b.Spoken : body);
                break;
        }
    }

    private void ShowControls()
    {
        if (_services is null) return;
        if (_controls is not null) { try { _controls.Activate(); } catch { } return; }
        var toggles = new List<ControlsWindow.Toggle>
        {
            new($"Wake word ({Aegis.Core.Activation.OpenWakeWordModels.Phrase})", () => _services!.Controller.WakeWordEnabled, () => SetWakeWord(!_services!.Controller.WakeWordEnabled)),
            new("Hand control", () => _stageWindow is not null && _stageDrive, () => HandMode(!(_stageWindow is not null && _stageDrive))),
            new("Wall mode (projector)", () => _wallWindow is not null, () => SetWallMode(_wallWindow is null)),
            new("Do not disturb", () => _services!.Controller.IsDnd, () => SetDnd(!_services!.Controller.IsDnd)),
        };
        var actions = new List<ControlsWindow.Act>
        {
            new("Show Marvin", ShowMainWindow),
            new("Show phone QR…", ShowPhoneQr),
        };
        _controls = new ControlsWindow(toggles, actions);
        _controls.Closed += (_, _) => _controls = null;
        _controls.Show();
        _controls.Activate();
    }

    /// <summary>Live, data-driven list of every Marvin control (what the tray menu holds today) for the cockpit's
    /// Settings view to RENDER in the theme. Call it each time the panel opens. Claude Design owns the look; this
    /// owns the behavior. Grouped for section headers. (A few rare items — browser-hands setup, premium-voice
    /// key, export/restore, LAN toggle — are still tray-only; add them here as they're wired.)</summary>
    public IReadOnlyList<SettingsControl> GetSettingsControls()
    {
        void Save() => _settings.Save();
        return new SettingsControl[]
        {
            // ── Voice ──
            new SettingsToggle($"Wake word (“{Aegis.Core.Activation.OpenWakeWordModels.Phrase}”)", "Voice",
                () => _services!.Controller.WakeWordEnabled,
                () => SetWakeWord(!_services!.Controller.WakeWordEnabled)),
            new SettingsToggle("Talk over me to interrupt", "Voice",
                () => _settings.VoiceBargeIn,
                () => { _settings.VoiceBargeIn = !_settings.VoiceBargeIn; Save(); if (_services is not null) _services.Controller.VoiceBargeIn = _settings.VoiceBargeIn; }),
            new SettingsToggle("Conversation mode", "Voice",
                () => _settings.ConversationMode,
                () => { _settings.ConversationMode = !_settings.ConversationMode; Save(); if (_services is not null) _services.Controller.ConversationMode = _settings.ConversationMode; },
                "keep listening for a few seconds after every reply — no \"Hey Marvin\" for follow-ups"),
            new SettingsToggle("Speak the morning greeting", "Voice",
                () => _settings.MorningSequenceSpoken,
                () => { _settings.MorningSequenceSpoken = !_settings.MorningSequenceSpoken; Save(); }),
            new SettingsChoice("Microphone", "Voice", () =>
            {
                var list = new List<SettingsOption> { new("System default", _settings.MicDeviceId is null, () => SelectMic(null)) };
                foreach (var (id, name) in MicCapture.ListDevices())
                { var d = id; list.Add(new SettingsOption(name, _settings.MicDeviceId == id, () => SelectMic(d))); }
                return list;
            }),
            new SettingsToggle("Premium voice (ElevenLabs)", "Voice",
                () => _settings.UsePremiumVoice, () => SetPremiumVoice(!_settings.UsePremiumVoice),
                "paid cloud voice; asks for an API key the first time"),
            new SettingsAction("Briefing now", "Voice", () => DeliverBriefing(_services!.Briefing.Compose("now"))),

            // ── Display & control ──
            new SettingsToggle("Hand control (barehands)", "Display",
                () => _stageWindow is not null && _stageDrive, () => HandMode(!(_stageWindow is not null && _stageDrive)),
                "control your real windows with bare hands — fist to grab & move, hover to click"),
            new SettingsToggle("Wall mode (projector)", "Display",
                () => _wallWindow is not null, () => SetWallMode(_wallWindow is null)),
            new SettingsToggle("Wall presence (camera)", "Display",
                () => _settings.WallPresence, () => SetWallVision(presence: !_settings.WallPresence),
                "the wall's webcam notices when you're in the room — no 'away' screen while you watch from the couch; frames stay on this PC"),
            new SettingsToggle("Wall hands (camera)", "Display",
                () => _settings.WallHands, () => SetWallVision(hands: !_settings.WallHands),
                "point at the wall: a ring follows your hand, hold it on a numbered item to open it"),
            new SettingsChoice("Wall display", "Display", () =>
            {
                var current = ResolveWallMonitor();
                var picked = _settings.WallMonitorId is not null || _settings.WallMonitor is not null;
                var list = new List<SettingsOption> { new($"Auto ({current.Label})", !picked, () => SelectWallMonitor(null)) };
                foreach (var mon in Monitors.All())
                { var m = mon; list.Add(new SettingsOption(mon.Label, picked && mon.DeviceName == current.DeviceName, () => SelectWallMonitor(m))); }
                return list;
            }),
            new SettingsChoice("Cockpit display", "Display", () => DisplayOptions(_settings.CockpitMonitor, "Primary display", SelectCockpitMonitor)),
            new SettingsToggle("Status overlay (pill)", "Display",
                () => _settings.StatusOverlayVisible, () => SetStatusOverlayEnabled(!_settings.StatusOverlayVisible)),
            new SettingsToggle("Game overlay", "Display",
                () => _settings.HudVisible, () => SetOverlayEnabled(!_settings.HudVisible)),
            new SettingsChoice("Overlay animation", "Display", () =>
                new[] { "full", "reduced", "off" }.Select(l =>
                    new SettingsOption(char.ToUpper(l[0]) + l[1..], _settings.OverlayAnimation == l, () => SetOverlayAnimation(l))).ToList()),

            // ── Behavior ──
            new SettingsToggle("Do not disturb", "Behavior",
                () => _services!.Controller.IsDnd, () => SetDnd(!_services!.Controller.IsDnd),
                "stops proactive interruptions; the wake word still works"),
            new SettingsToggle("Daily rhythm (proactive)", "Behavior",
                () => _settings.DayRhythmEnabled, () => { _settings.DayRhythmEnabled = !_settings.DayRhythmEnabled; Save(); }),
            new SettingsToggle("Adapt tone to context", "Behavior",
                () => _settings.ContextAdaptationEnabled, () => { _settings.ContextAdaptationEnabled = !_settings.ContextAdaptationEnabled; Save(); }),
            new SettingsToggle("Start with Windows", "Behavior",
                () => StartupManager.IsEnabled, () => StartupManager.SetEnabled(!StartupManager.IsEnabled, _settings.StartMinimized)),
            new SettingsToggle("Start in the tray", "Behavior",
                () => _settings.StartMinimized, () => { _settings.StartMinimized = !_settings.StartMinimized; Save(); }),

            // ── Proactive (all opt-in) ──
            new SettingsToggle("Suggestions from memory", "Proactive",
                () => _settings.ProactiveRecallEnabled,
                () => { _settings.ProactiveRecallEnabled = !_settings.ProactiveRecallEnabled; Save(); _services!.Proactive.Enabled = _settings.ProactiveRecallEnabled; },
                "offers something it remembers when it's relevant"),
            new SettingsToggle("Alerts (master)", "Proactive",
                () => _settings.ProactiveAlertsEnabled, () => { _settings.ProactiveAlertsEnabled = !_settings.ProactiveAlertsEnabled; Save(); },
                "nothing below fires unless this is on"),
            new SettingsToggle("Low disk", "Proactive", () => _settings.FlagDiskLow, () => { _settings.FlagDiskLow = !_settings.FlagDiskLow; Save(); }),
            new SettingsToggle("Stale repo (no commits)", "Proactive", () => _settings.FlagStaleRepo, () => { _settings.FlagStaleRepo = !_settings.FlagStaleRepo; Save(); }),
            new SettingsToggle("App open too long", "Proactive", () => _settings.FlagLongProcess, () => { _settings.FlagLongProcess = !_settings.FlagLongProcess; Save(); }),
            new SettingsToggle("Late night", "Proactive", () => _settings.FlagLateNight, () => { _settings.FlagLateNight = !_settings.FlagLateNight; Save(); }),
            new SettingsToggle("Health degrading", "Proactive", () => _settings.FlagHealth, () => { _settings.FlagHealth = !_settings.FlagHealth; Save(); }),
            new SettingsToggle("Usual-time app suggestions", "Proactive", () => _settings.FlagAppRoutine, () => { _settings.FlagAppRoutine = !_settings.FlagAppRoutine; Save(); }),

            // ── Phone & remote ──
            new SettingsAction("Show phone QR…", "Phone", ShowPhoneQr),
            new SettingsAction("Regenerate phone token…", "Phone", RegeneratePhoneToken),
            new SettingsAction("Phone notifications setup…", "Phone", SetUpPhonePush),
            new SettingsChoice("Brain", "Data",
                () => new List<SettingsOption>
                {
                    new($"Local — free ({_settings.LocalModel})", _settings.Brain != "claude", () => SetBrain("local")),
                    new("Claude — needs API credits", _settings.Brain == "claude", () => SetBrain("claude")),
                },
                "Local runs on your PC for free; Claude is smarter but spends API credits (and backs up a fumbled local turn when credits exist)."),
            new SettingsAction("Backup API account key…", "Data", SetUpBackupApiKey,
                "a 2nd Anthropic Console account's key — used automatically when the first runs out of credits"),
            new SettingsToggle("Push notifications", "Phone",
                () => _settings.PhonePushEnabled, () => { _settings.PhonePushEnabled = !_settings.PhonePushEnabled; Save(); },
                "reminders and alerts reach your phone even with the page closed"),
            new SettingsAction("Send a test notification", "Phone", SendTestPush),
            new SettingsToggle("Home network access (Wi-Fi)", "Phone",
                () => _settings.AllowLanAccess, () => SetLanAccess(!_settings.AllowLanAccess),
                "also serve the remote on your Wi-Fi (token still required); off = Tailscale only"),
            new SettingsAction("Phone voice setup…", "Phone", ShowPhoneVoiceSetup),
            new SettingsAction("Browser hands setup…", "Phone", ShowBrowserSetup),

            // ── Data ──
            new SettingsAction("Back up now", "Data", BackupNow),
            new SettingsAction("Export a copy…", "Data", ExportBackup),
            new SettingsAction("Restore from backup…", "Data", RestoreBackup),
            new SettingsAction("Open backups folder", "Data", OpenBackupsFolder),
            new SettingsAction("What Marvin knows…", "Data", ShowKnowledge),
            new SettingsAction("Show last briefing", "Data", ShowLastBriefing),
            new SettingsAction("Undo last change", "Data", UndoLastChange),
            new SettingsAction("Diagnostics…", "Data", ShowDiagnostics),
            new SettingsAction("Clear memory…", "Data", ClearMemory),
        };
    }

    private async void SendTestPush()
    {
        if (!Aegis.Core.Notify.PhonePush.Configured) { MessageBox.Show("Set up your Pushover keys first.", "Marvin"); return; }
        var ok = await Aegis.Core.Notify.PhonePush.SendAsync("Test from Marvin — phone notifications are working. 📲", "Marvin");
        MessageBox.Show(ok ? "Sent! Check your phone." : "Couldn't reach Pushover — check the keys and your connection.", "Marvin");
    }

    private IReadOnlyList<SettingsOption> DisplayOptions(string? current, string autoLabel, Action<string?> choose)
    {
        var list = new List<SettingsOption> { new(autoLabel, current is null, () => choose(null)) };
        foreach (var mon in Monitors.All())
        { var d = mon.DeviceName; list.Add(new SettingsOption(mon.Label, current == mon.DeviceName, () => choose(d))); }
        return list;
    }

    /// <summary>Wake word on/off. Menu-free so Settings and the quick-controls flyout can drive it; the first
    /// enable downloads ~3.7MB of local openWakeWord models, reported in a tray balloon instead of a menu label.</summary>
    public async void SetWakeWord(bool on)
    {
        if (_services is null) return;
        if (!on)
        {
            _services.Controller.DisableWakeWord();
            _settings.WakeWordEnabled = false;
            _settings.Save();
            return;
        }

        // openWakeWord: fully local, no key. First enable downloads ~3.7MB of ONNX models.
        if (!Aegis.Core.Activation.OpenWakeWordModels.Exist)
        {
            _trayIcon?.ShowBalloonTip("Marvin", "Downloading wake-word models (one time, ~3.7MB)…", BalloonIcon.Info);
            try { await Aegis.Core.Activation.OpenWakeWordModels.DownloadAsync(); }
            catch (Exception ex)
            {
                MessageBox.Show($"Couldn't download wake-word models: {ex.Message}", "Marvin",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        try
        {
            _services.Controller.EnableWakeWord();
            _settings.WakeWordEnabled = true;
            _settings.Save();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Wake word failed to start: {ex.Message}", "Marvin",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Do-not-disturb on/off (stops proactive interruptions; the wake word still works).</summary>
    public void SetDnd(bool on)
    {
        if (_services is null) return;
        _services.Controller.IsDnd = on;
    }

    private void SelectMic(string? deviceId)
    {
        _settings.MicDeviceId = deviceId;
        _settings.Save();
        _services!.Mic.SetDevice(deviceId);
    }

    private void SelectCockpitMonitor(string? deviceName)
    {
        _settings.CockpitMonitor = deviceName;
        _settings.Save();
        // If the cockpit is up, move it to the new display immediately.
        if (_cockpitWindow is { IsVisible: true })
            _cockpitWindow.PlaceFramed(Monitors.Resolve(deviceName));
    }

    // Called when the cockpit is dragged onto another monitor — it already re-filled itself,
    // so just remember the choice (used on next launch + reflected in the tray picker).
    public void PersistCockpitMonitor(string deviceName)
    {
        _settings.CockpitMonitor = deviceName;
        _settings.Save();
    }

    private async void ShowPhoneQr()
    {
        // The file token is the SOURCE OF TRUTH. Always hand the phone what the server actually serves:
        // re-read it here and, if the running server's token has diverged from the file (or no server is
        // up yet — slow cold boot), rebind cleanly to the file token BEFORE showing the QR. Without this
        // the QR could encode a token the server rejects → the "re-scan every reboot" loop.
        var fileTok = SecretStore.Get("remote_token");

        // TRUE FIRST RUN ONLY: the store reads fine (Ok) but there's genuinely no token yet → mint once,
        // HERE, where the user explicitly asked for a QR and the store is confirmed readable. This is the
        // one safe place to mint (boot never mints anymore). If the store is Unreadable, we do NOT mint —
        // that would clobber an existing token that simply isn't decrypting yet.
        if (string.IsNullOrWhiteSpace(fileTok) && SecretStore.State == Aegis.Core.Secrets.SecretStore.StoreState.Empty)
        {
            fileTok = NewRemoteToken();
            if (!SecretStore.Set("remote_token", fileTok))
            {
                ShowSecretWarning("Couldn't create a phone token — the secret store isn't writable right now.");
                return;
            }
            TokenLog($"first-run mint via QR: {Tok(fileTok)}");
        }

        if (string.IsNullOrWhiteSpace(fileTok))
        {
            ShowSecretWarning("Phone remote is still starting — couldn't read the saved token yet. Give it a few seconds and try Show phone QR again.");
            return;
        }
        if (_remoteServer is null || _remoteToken != fileTok
            || !await LoopbackAcceptsAsync(_settings!.RemotePort, fileTok))
        {
            _remoteToken = fileTok;
            if (_remoteServer is not null) { try { await _remoteServer.DisposeAsync(); } catch { } _remoteServer = null; }
            StartListener();
        }
        ShowQrWindow();
    }

    // Just render the QR for the CURRENT token/URL. Callers that have already aligned the server to the
    // file token (RegeneratePhoneToken) use this directly so they don't trigger a second rebind/probe
    // against their own freshly-started listener (which would race the port).
    private void ShowQrWindow()
    {
        var links = new List<QrWindow.Link>();
        string Url(string host) => $"http://{host}:{_settings.RemotePort}/?v={PageVersion}#{_remoteToken}";

        // Home Wi-Fi (LAN) — for a device that can't run Tailscale (Fire tablet). Only when home-access is on.
        var lan = LocalLanIp();
        if (_settings.AllowLanAccess && lan is not null)
            links.Add(new QrWindow.Link("📶 Home Wi-Fi (tablet, home devices)",
                "Works only on your home Wi-Fi. Best for the Fire tablet.", Url(lan)));

        // Anywhere (Tailscale) — for the phone; works home AND on cellular (device must be on Tailscale).
        var tn = TailnetHost();
        if (tn.StartsWith("100.", StringComparison.Ordinal))
            links.Add(new QrWindow.Link("🌐 Anywhere (Tailscale) — phone",
                "Works home and on cellular. The device needs Tailscale signed into the same account.", Url(tn)));

        if (links.Count == 0) // neither available — fall back to whatever host we have, with the old warning
        {
            var url = RemoteUrl;
            new QrWindow(url, new Uri(url).Host.StartsWith("100.", StringComparison.Ordinal)).Show();
            return;
        }
        new QrWindow(links).Show();
    }

    private void ShowBrowserSetup()
    {
        // The extension is unpacked; point Zach at the folder for chrome://extensions
        // "Load unpacked". The native host is already registered at startup.
        var folder = NativeHostInstaller.ExtensionFolder;
        var result = MessageBox.Show(
            "Browser hands need a one-time step in your browser:\n\n" +
            "1. Open  edge://extensions  (or chrome://extensions if you use Chrome)\n" +
            "2. Enable Developer mode (left side in Edge, top-right in Chrome)\n" +
            "3. Click 'Load unpacked' and pick the folder I'm about to open.\n\n" +
            "The native host is registered for both Edge and Chrome. Open the extension folder now?",
            "Marvin — Browser hands", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (result == MessageBoxResult.Yes && Directory.Exists(folder))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    // LIFE1: hold-to-talk from the phone needs the page served over HTTPS (browsers block mic access on
    // plain http). Tailscale can issue a real cert + front the page — but you enable HTTPS once in the
    // admin console. This explains the steps honestly; speak-back + keyboard dictation already work without it.
    private void ShowPhoneVoiceSetup()
    {
        var result = MessageBox.Show(
            "Talking to Marvin from your phone:\n\n" +
            "• Replies SPEAK BACK now (tap 🔊 on the page) — works today.\n" +
            "• Typing + your keyboard's 🎤 dictation work today.\n\n" +
            "Hold-to-talk (the in-page 🎤) needs the page over HTTPS, because browsers only allow mic\n" +
            "access on a secure address. To unlock it (one time):\n\n" +
            "1. In the Tailscale admin console → DNS, enable MagicDNS and HTTPS Certificates.\n" +
            "2. Then run, in a terminal:  tailscale serve --bg 5800\n" +
            $"3. On your phone, open:  https://{TailnetHost()}/  (instead of the http link).\n\n" +
            "Until then, dictation + speak-back cover voice both ways. Open the Tailscale admin page now?",
            "Marvin — Phone voice setup", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (result == MessageBoxResult.Yes)
            Process.Start(new ProcessStartInfo("https://login.tailscale.com/admin/dns") { UseShellExecute = true });
    }

    // Collect the two Pushover credentials, store them DPAPI-encrypted, and fire a test push. The dialogs
    // are shown TOPMOST + centered so they can't get buried behind the browser (and every step is logged so
    // a "an error flashed and vanished" report is diagnosable).
    // Switch the active brain live (local Ollama ⇄ Claude). Persists the choice; ensures Ollama is up when going local.
    private void SetBrain(string which)
    {
        _settings.Brain = which;
        _settings.Save();
        if (which != "claude") System.Threading.Tasks.Task.Run(() => EnsureOllamaRunning(_settings.OllamaUrl));
        _services?.UseBrain(which);
        var label = which == "claude" ? "Claude (API credits)" : $"local ({_settings.LocalModel})";
        _trayIcon?.ShowBalloonTip("Marvin — brain", $"Now thinking on {label}.", BalloonIcon.Info);
        Log("brain switched to " + which);
    }

    // Second Anthropic Console account: check the key works (free call), store it DPAPI-encrypted, and hand it to
    // the live key pool so failover is armed immediately.
    private async void SetUpBackupApiKey()
    {
        try
        {
            var dlg = new KeyWindow("Backup Anthropic API key",
                "A key from your OTHER console.anthropic.com account. Marvin uses it only when your main account runs " +
                "out of credits. Stored DPAPI-encrypted.")
            { Topmost = true, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.ApiKey)) return;
            var key = dlg.ApiKey.Trim();

            if (await Aegis.Core.Api.AnthropicClient.CheckKeyAsync(key) is { } problem)
            {
                MessageBox.Show($"That key didn't work — nothing was saved.\n\n{problem}",
                    "Marvin — backup API key", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!SecretStore.Set(AegisServices.BackupApiKeyName, key))
            {
                ShowSecretWarning("Couldn't save the backup API key — the secret store isn't writable right now.");
                return;
            }
            _services!.KeyPool.SetBackup(key);
            Log("api-keys: backup key saved + armed");
            MessageBox.Show("Backup key works and is saved. Marvin will switch to it automatically if your main account runs out of credits, and tell you when it does.",
                "Marvin — backup API key", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { Log("backup-key setup failed: " + ex); }
    }

    private async void SetUpPhonePush()
    {
        void Log(string s)
        {
            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(Aegis.Core.AegisPaths.DataDir, "error.log"),
                    $"{DateTime.Now:HH:mm:ss} [push-setup] {s}{Environment.NewLine}");
            }
            catch { }
        }

        try
        {
            Log("entered");
            // NOTE: no intro MessageBox — shown straight off a tray click it auto-dismisses (the click
            // passes through and closes it). Go directly to the key dialogs, exactly like the ElevenLabs
            // key flow that works. The two hints below tell Zach where each key comes from.
            var tokenDlg = new KeyWindow("Pushover API token",
                "From pushover.net/apps/build (your 'Marvin' app). Stored DPAPI-encrypted; only ever sent to Pushover.")
            { Topmost = true, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            Log("showing token dialog");
            var tok = tokenDlg.ShowDialog();
            Log($"token dialog result={tok}");
            if (tok != true || string.IsNullOrWhiteSpace(tokenDlg.ApiKey)) return;

            var userDlg = new KeyWindow("Pushover user key",
                "Your User Key from the pushover.net dashboard (identifies your phone). Stored DPAPI-encrypted.")
            { Topmost = true, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            Log("showing user dialog");
            var usr = userDlg.ShowDialog();
            Log($"user dialog result={usr}");
            if (usr != true || string.IsNullOrWhiteSpace(userDlg.ApiKey)) return;

            Log("saving keys");
            if (!SecretStore.Set(Aegis.Core.Notify.PhonePush.TokenKey, tokenDlg.ApiKey.Trim())
                || !SecretStore.Set(Aegis.Core.Notify.PhonePush.UserKey, userDlg.ApiKey.Trim()))
            {
                ShowSecretWarning("Couldn't save the Pushover keys — the secret store isn't writable right now.");
                return;
            }
            _settings.PhonePushEnabled = true;
            _settings.Save();

            Log("sending test");
            var ok = await Aegis.Core.Notify.PhonePush.SendAsync("Marvin is now connected to your phone. 📲", "Marvin");
            Log($"test sent ok={ok}");
            MessageBox.Show(ok
                ? "Saved and tested — check your phone for the test notification. Reminders, timers, and alerts will now push here too (while the PC is on)."
                : "Keys saved, but the test push didn't go through. Double-check the token + user key and your connection, then use \"Phone notifications → Send a test\".",
                "Marvin — Phone notifications", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            Log("EXCEPTION: " + ex);
            MessageBox.Show("Setup hit an error: " + ex.Message, "Marvin", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Also serve the phone remote on the home Wi-Fi (for a tablet that can't run Tailscale).
    /// The bearer token is still required; off = Tailscale-only.</summary>
    public async void SetLanAccess(bool on)
    {
        _settings.AllowLanAccess = on;
        _settings.Save();
        if (_remoteServer is not null) { try { await _remoteServer.DisposeAsync(); } catch { } _remoteServer = null; }
        StartListener(); // re-binds with the new setting
        var lan = LocalLanIp();
        var msg = on
            ? (lan is null ? $"Home-network access ON — open http://<PC Wi-Fi IP>:{_settings.RemotePort} on a device on your Wi-Fi."
                           : $"Home-network access ON — open http://{lan}:{_settings.RemotePort} on any device on your Wi-Fi (scan the QR to pair).")
            : "Home-network access OFF — remote is Tailscale-only again.";
        _trayIcon?.ShowBalloonTip("Marvin — remote", msg, BalloonIcon.Info);
    }

    // The PC's private LAN IPv4 (192.168.x / 10.x / 172.16-31.x), for the home-access URL. Null if none found.
    private static string? LocalLanIp()
    {
        try
        {
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                if (ni.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var a in ni.GetIPProperties().UnicastAddresses)
                {
                    if (a.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                    var s = a.Address.ToString();
                    if (s.StartsWith("192.168.") || s.StartsWith("10.") ||
                        (s.StartsWith("172.") && int.TryParse(s.Split('.')[1], out var o) && o is >= 16 and <= 31))
                        return s;
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>Premium (ElevenLabs) voice on/off — asks for the API key the first time and stays off if you
    /// cancel, so the caller re-reads the setting rather than trusting the click.</summary>
    public async void SetPremiumVoice(bool on)
    {
        if (!on)
        {
            _services!.SetPremiumVoice(false, null, _settings.ElevenLabsVoiceId);
            _settings.UsePremiumVoice = false;
            _settings.Save();
            return;
        }

        var key = SecretStore.Get("elevenlabs_api_key");
        if (string.IsNullOrWhiteSpace(key))
        {
            var dialog = new KeyWindow(
                "ElevenLabs API key",
                "From elevenlabs.io → Profile → API Keys. Enables the premium streaming voice. Stored " +
                $"DPAPI-encrypted, only sent to ElevenLabs. Voice ID '{_settings.ElevenLabsVoiceId}' (edit settings.json to change it).");
            if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.ApiKey))
                return; // cancelled — leave it off; the caller re-reads UsePremiumVoice
            key = dialog.ApiKey.Trim();
        }

        // Validate BEFORE enabling, so a bad/expired key or an out-of-credits account gives a clear reason
        // instead of silent no-audio (the old bug). On failure, clear the saved key so the next toggle re-asks.
        var (ok, message) = await ValidateElevenLabsAsync(key);
        if (!ok)
        {
            SecretStore.Set("elevenlabs_api_key", ""); // drop the bad key → re-prompt next time
            _settings.UsePremiumVoice = false; _settings.Save();
            MessageBox.Show($"Couldn't turn on the ElevenLabs voice:\n\n{message}\n\n" +
                "The key wasn't kept — toggle it again to try another. Staying on the built-in voice for now.",
                "Marvin — Premium voice", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SecretStore.Set("elevenlabs_api_key", key);
        _services!.SetPremiumVoice(true, key, _settings.ElevenLabsVoiceId);
        _settings.UsePremiumVoice = true;
        _settings.Save();
        try { await _services.Tts.SpeakAsync(OneLine("Premium voice is on."), System.Threading.CancellationToken.None); } catch { }
    }

    // Check the key against ElevenLabs (and its remaining character quota) before we rely on it for speech.
    private static async Task<(bool ok, string message)> ValidateElevenLabsAsync(string key)
    {
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            http.DefaultRequestHeaders.Add("xi-api-key", key);
            using var resp = await http.GetAsync("https://api.elevenlabs.io/v1/user/subscription");
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                return (false, "The API key was rejected (401). Make sure you copied the whole key from elevenlabs.io → Profile → API Keys.");
            if (!resp.IsSuccessStatusCode)
                return (false, $"ElevenLabs returned an error ({(int)resp.StatusCode}).");
            var body = await resp.Content.ReadAsStringAsync();
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            long Get(string p) => doc.RootElement.TryGetProperty(p, out var v) && v.TryGetInt64(out var n) ? n : -1;
            var used = Get("character_count"); var limit = Get("character_limit");
            if (limit >= 0 && used >= 0 && used >= limit)
                return (false, $"Your ElevenLabs character quota is used up for this period ({used:N0}/{limit:N0}). Upgrade the plan or wait for the reset.");
            return (true, limit >= 0 ? $"Key valid — {used:N0}/{limit:N0} characters used this period." : "Key valid.");
        }
        catch (Exception ex) { return (false, "Couldn't reach ElevenLabs: " + ex.Message); }
    }

    // Reliability: quick backup into the rolling backups folder.
    private void BackupNow()
    {
        try
        {
            var svc = new Aegis.Core.Backup.BackupService();
            var r = svc.Create();
            svc.Rotate(10);
            var open = MessageBox.Show(
                $"Backed up {r.Files.Count} data file(s) ({Human(r.Bytes)}).\n\nSaved to:\n{r.Path}\n\n" +
                "This includes your schedule, reminders, memory, and conversation history — but not your API/phone " +
                "keys (those never travel in a backup).\n\nOpen the backups folder?",
                "Marvin — backup complete", MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (open == MessageBoxResult.Yes) OpenBackupsFolder();
        }
        catch (Exception ex)
        {
            Log("BackupNow failed: " + ex);
            MessageBox.Show("Couldn't complete the backup:\n\n" + ex.Message, "Marvin", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // Reliability: save a copy of the backup wherever the user chooses (e.g. a USB drive / cloud folder).
    private void ExportBackup()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export an Marvin backup",
            FileName = $"aegis-backup-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            Filter = "Marvin backup (*.zip)|*.zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var r = new Aegis.Core.Backup.BackupService().Create(dlg.FileName);
            MessageBox.Show(
                $"Exported {r.Files.Count} data file(s) ({Human(r.Bytes)}) to:\n{r.Path}",
                "Marvin — export complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            Log("ExportBackup failed: " + ex);
            MessageBox.Show("Couldn't export the backup:\n\n" + ex.Message, "Marvin", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // Reliability: restore from a chosen backup. Staged + applied on next launch (never fights a live db lock);
    // a fresh safety backup of the CURRENT state is taken first, so an unwanted restore is itself reversible.
    private void RestoreBackup()
    {
        var svc = new Aegis.Core.Backup.BackupService();
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Restore Marvin from a backup",
            Filter = "Marvin backup (*.zip)|*.zip",
            InitialDirectory = svc.BackupsDir,
            CheckFileExists = true,
        };
        if (dlg.ShowDialog() != true) return;

        var files = svc.PeekFiles(dlg.FileName);
        if (files is null)
        {
            MessageBox.Show("That file isn't an Marvin backup — no backup manifest inside it.",
                "Marvin — restore", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var confirm = MessageBox.Show(
            $"Restore from:\n{System.IO.Path.GetFileName(dlg.FileName)}\n\n" +
            $"This will REPLACE your current data ({string.Join(", ", files)}) with the backup's copy.\n\n" +
            "Marvin will take a safety backup of your current state first, then restart to apply the restore. " +
            "Continue?",
            "Marvin — restore", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            var r = svc.StageRestore(dlg.FileName);
            Log($"restore staged from {dlg.FileName}; safety backup {r.SafetyBackupPath}; files {string.Join(", ", r.Files)}");
            var restart = MessageBox.Show(
                $"Ready to restore {r.Files.Count} file(s). Your current state was safely backed up to:\n{r.SafetyBackupPath}\n\n" +
                "Restart Marvin now to apply it?",
                "Marvin — restore ready", MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (restart == MessageBoxResult.Yes) RelaunchAfterExit();
            else MessageBox.Show("The restore will be applied the next time Marvin starts.", "Marvin",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            Log("RestoreBackup failed: " + ex);
            MessageBox.Show("Couldn't stage the restore:\n\n" + ex.Message, "Marvin", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenBackupsFolder()
    {
        try
        {
            var dir = new Aegis.Core.Backup.BackupService().BackupsDir;
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Log("OpenBackupsFolder failed: " + ex.Message); }
    }

    // Restart Marvin cleanly: a detached waiter holds until THIS process exits (so the single-instance mutex
    // is free and the pending restore applies before any store opens), then relaunches minimized.
    private void RelaunchAfterExit()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -WindowStyle Hidden -Command \"Wait-Process -Id {Environment.ProcessId} " +
                                $"-ErrorAction SilentlyContinue; Start-Process -FilePath '{exe}' -ArgumentList '--minimized'\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
            }
        }
        catch (Exception ex) { Log("RelaunchAfterExit failed: " + ex); }
        ExitApplication();
    }

    private static string Human(long bytes) =>
        bytes >= 1 << 20 ? $"{bytes / (double)(1 << 20):0.#} MB"
        : bytes >= 1 << 10 ? $"{bytes / (double)(1 << 10):0.#} KB"
        : $"{bytes} B";

    private void ClearMemory()
    {
        var confirm = MessageBox.Show(
            "Wipe everything Marvin remembers — aliases, preferences, routines, and the action log?\n\n" +
            "This can't be undone.",
            "Marvin — Clear memory", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm == MessageBoxResult.Yes)
        {
            _services!.Memory.ClearAll();
            MessageBox.Show("Memory cleared.", "Marvin", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    // TASK-C1: bring the home base up, fullscreen on the chosen monitor.
    private void ShowCockpit()
    {
        if (_cockpitWindow is null) return;
        _cockpitWindow.Show();
        if (_cockpitWindow.WindowState == WindowState.Minimized)
            _cockpitWindow.WindowState = WindowState.Normal;
        _cockpitWindow.PlaceFramed(Monitors.Resolve(_settings.CockpitMonitor));
        // Force the home base to the foreground even if another app held focus (Windows
        // blocks a plain Activate() from stealing focus — a brief Topmost flip does it).
        _cockpitWindow.Topmost = true;
        _cockpitWindow.Activate();
        _cockpitWindow.Topmost = false;
    }

    private void ToggleHomeBase()
    {
        if (_cockpitWindow is null) return;
        if (_cockpitWindow.IsVisible && _cockpitWindow.WindowState != WindowState.Minimized)
            _cockpitWindow.WindowState = WindowState.Minimized;
        else
            ShowCockpit();
    }

    // TASK-M2: single source of truth for the overlay on/off preference. Keeps the tray
    // item + cockpit toggle in sync, persists, and re-applies via SyncOverlay.
    public void SetOverlayEnabled(bool on)
    {
        _settings.HudVisible = on;
        _settings.Save();
        _cockpitWindow?.SetOverlayChecked(on);
        SyncOverlay();
    }

    // Always-on status pill toggle — keeps tray item + persisted setting in sync. Unlike the game
    // overlay, it shows whenever enabled (not gated on the cockpit being out of the way).
    public void SetStatusOverlayEnabled(bool on)
    {
        _settings.StatusOverlayVisible = on;
        _settings.Save();
        try { if (on) _statusOverlay?.Show(); else _statusOverlay?.Hide(); }
        catch (InvalidOperationException) { /* window mid-close — safe no-op */ }
    }

    // Wave B: open/close the hand-control preview window. The window itself holds the "Drive cursor" toggle,
    // so opening it just starts the camera + tracking; the OS cursor isn't touched until you flip that on.
    /// <summary>Hand control (webcam cursor) on/off — opens/closes its preview window.</summary>
    public void SetHandControl(bool on)
    {
        if (on == (_gestureWindow is not null)) return;
        if (on)
        {
            _gestureWindow = new GestureCaptureWindow(_settings);
            _gestureWindow.Closed += (_, _) => _gestureWindow = null;
            _gestureWindow.Show();
        }
        else _gestureWindow!.Close(); // the Closed handler nulls it
    }

    // Wave B wall mode: show/hide the ambient projector HUD fullscreen on the chosen display. Persisted so it
    // comes back on the projector after a restart.
    /// <summary>Wall mode (the projector HUD) on/off; persisted so it comes back after a restart.</summary>
    public void SetWallMode(bool on)
    {
        if (on) ShowWall(); else HideWall();
        _settings.WallModeEnabled = _wallWindow is not null;
        _settings.Save();
    }

    private void ShowWall()
    {
        if (_wallWindow is not null || _services is null) return;
        _wallWindow = new WallModeWindow(_services, WallVision, WallPick, WallSay);
        _wallWindow.Closed += (_, _) => _wallWindow = null;
        _wallWindow.Show();
        Monitors.FillWindow(_wallWindow, ResolveWallMonitor()); // DPI-proof fullscreen on the projector
        _wallWindows?.YieldToThrown();                           // anything already put on the projector stays visible
    }

    private void HideWall()
    {
        var w = _wallWindow; _wallWindow = null;
        try { w?.Close(); } catch { }
    }

    // The projector display: the saved one (by hardware id first — display slots shuffle when a projector is
    // replugged), else the first non-primary monitor, else the primary (single-screen dev/testing).
    private static Monitors.Info ResolveWallMonitor()
    {
        var all = Monitors.All();
        if (_wallMonitorId is not null && all.FirstOrDefault(m => m.Id == _wallMonitorId) is { } byId) return byId;
        if (_wallMonitorOverride is not null && all.FirstOrDefault(m => m.DeviceName == _wallMonitorOverride) is { } saved)
            return saved;
        return all.FirstOrDefault(m => !m.IsPrimary) ?? Monitors.Resolve(null);
    }

    private static string? _wallMonitorOverride; // mirrors _settings.WallMonitor for the static resolver
    private static string? _wallMonitorId;       // ...and _settings.WallMonitorId (preferred; survives replugging)
    private void SelectWallMonitor(Monitors.Info? monitor)
    {
        _settings.WallMonitor = monitor?.DeviceName;
        _settings.WallMonitorId = monitor?.Id;
        _wallMonitorOverride = _settings.WallMonitor;
        _wallMonitorId = _settings.WallMonitorId;
        _settings.Save();
        if (_wallWindow is not null) Monitors.FillWindow(_wallWindow, ResolveWallMonitor()); // move it now
    }

    // The overlay and the home base are different surfaces: show the HUD only while the
    // cockpit is out of the way (minimized/hidden — i.e. you're in a game), never on top of it.
    private void SyncOverlay()
    {
        // Bail during teardown: this fires from the cockpit's IsVisibleChanged, which ALSO fires as windows
        // close on shutdown — and Show()/Hide() on an already-closed window throws (the "quick error that
        // flashed and vanished"). Guard + swallow the mid-close race.
        if (IsExiting || _cockpitWindow is null || _services is null) return;
        try
        {
            // The HUD orb overlay is retired (Zach kept the status pill, removed the orb) — never show it.
            _hudWindow?.Hide();
        }
        catch (InvalidOperationException) { /* a window was mid-close — showing/hiding it is a safe no-op */ }
    }

    // TASK-MORN1: the "wake up to your assistant" moment. Once per day on the first boot: greeting →
    // weather → yesterday's notes/reminders → the offer to launch the usual apps (TASK-C2/38). Composes
    // existing pieces; the work is the sequencing + once-per-day + DND/skippable rules.
    private void MaybeRunMorningSequence()
    {
        if (_services is null || _cockpitWindow is null) return;
        // Once per day — a midday restart must NOT re-run the morning greeting.
        if (_settings.LastMorningSequence.Date == DateTime.Today) return;
        _settings.LastMorningSequence = DateTime.Today;
        _settings.Save();
        _ = RunMorningSequenceAsync();
    }

    private async Task RunMorningSequenceAsync()
    {
        var c = _services!.Controller;
        // Zach's morning brief: good morning + current temp + today's high + any expected weather events +
        // today's calendar EXCEPT work. Then go quiet — no "open your usual apps?" offer, no listening for a
        // reply (he'll ask if he needs something).
        var greeting = MorningGreeting();
        var weather = await MorningWeatherLineAsync();
        var schedule = MorningScheduleLine();
        var body = string.Join(" ", new[] { greeting, weather, schedule }.Where(s => s.Length > 0));
        if (body.Length == 0) return;

        // A reviewable card (in case the audio was missed), then speak it once and go quiet.
        _trayIcon?.ShowBalloonTip("Marvin — good morning", body, BalloonIcon.Info);

        var canSpeak = _settings.MorningSequenceSpoken && c.SpeakEnabled && !c.IsDnd
                       && c.State == Aegis.Core.AssistantState.Idle;
        if (canSpeak)
            await _services.Tts.SpeakAsync(OneLine(body), System.Threading.CancellationToken.None);
    }

    private string MorningGreeting()
    {
        var h = DateTime.Now.Hour;
        var part = h < 12 ? "Good morning" : h < 17 ? "Good afternoon" : "Good evening";
        var sal = string.IsNullOrWhiteSpace(_settings.MorningSalutation) ? "" : $", {_settings.MorningSalutation.Trim()}";
        return $"{part}{sal}.";
    }

    private static async Task<string> MorningWeatherLineAsync()
    {
        try
        {
            var svc = new Aegis.Core.WeatherService();
            if (await svc.GetAsync() is not { } x) return "";
            int F(double celsius) => (int)Math.Round(celsius * 9 / 5 + 32);
            var high = x.HighC is { } hc ? $", with a high of {F(hc)}" : "";
            var line = $"It's currently {F(x.TempC)} and {x.Description.ToLowerInvariant()}{high} today.";

            // Any expected weather EVENTS today (rain, snow, storms) from the daily forecast.
            try
            {
                if (await svc.GetForecastAsync(1) is { } fc && fc.Days.Count > 0)
                {
                    var d = fc.Days[0];
                    var pop = d.PrecipChancePct;
                    var wet = System.Text.RegularExpressions.Regex.IsMatch(
                        d.Description, "rain|snow|drizzle|thunder|storm|sleet|shower", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (wet)
                        line += $" Expect {d.Description.ToLowerInvariant()}{(pop is int pw && pw > 0 ? $" — {pw}% chance" : "")}.";
                    else if (pop is int pp && pp >= 40)
                        line += $" {pp}% chance of precipitation.";
                }
            }
            catch { /* forecast is best-effort — the base line still stands */ }
            return line;
        }
        catch { /* weather is best-effort — skip the line if it fails */ }
        return "";
    }

    // Today's calendar for the morning brief — EXCLUDING work shifts (Zach doesn't want work read back).
    private string MorningScheduleLine() =>
        Aegis.Core.Schedule.ScheduleHelper.DayLine(
            _services!.Memory, DateTime.Today.ToString("yyyy-MM-dd"),
            "On your calendar today:", sayEmpty: false, excludeWork: true);

    // Yesterday's captured notes + any reminders due today/overdue — the "here's what was on your plate."
    private string MorningNotesLine()
    {
        var parts = new List<string>();
        var yesterday = DateTime.Today.AddDays(-1);

        var notes = _services!.Memory.RecentCaptures(20)
            .Where(c => c.Ts.ToLocalTime().Date == yesterday)
            .Select(c => c.Content).Take(3).ToList();
        if (notes.Count > 0)
            parts.Add($"Yesterday you noted: {string.Join("; ", notes)}.");

        var due = _services.Reminders.Pending()
            .Where(r => r.DueUtc.ToLocalTime().Date <= DateTime.Today)
            .Select(r => r.Text).Take(3).ToList();
        if (due.Count > 0)
            parts.Add($"You have {(due.Count == 1 ? "a reminder" : "reminders")}: {string.Join("; ", due)}.");

        return string.Join(" ", parts);
    }

    // Tray / single-instance / double-click entry point — brings the cockpit home base up.
    private void ShowMainWindow() => ShowCockpit();

    public void ExitApplication()
    {
        IsExiting = true;
        _hotkeys?.Dispose();
        _bootObserver?.Dispose();
        _proactiveWatcher?.Dispose();
        _dayRhythm?.Dispose();
        _services?.Cockpit.Stop();
        _trayIcon?.Dispose();
        _cockpitWindow?.Close();
        _hudWindow?.Close();
        _statusOverlay?.Close();
        if (_remoteServer is not null) _ = _remoteServer.DisposeAsync();
        _services?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _trayIcon?.Dispose();
        _hotkeys?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
