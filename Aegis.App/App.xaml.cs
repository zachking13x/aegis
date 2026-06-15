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
    private CockpitWindow? _cockpitWindow;
    private HotkeyManager? _hotkeys;
    private WpfMenuItem? _overlayMenuItem;
    private RemoteServer? _remoteServer;
    private BootObserver? _bootObserver;
    private string? _remoteToken;
    private Settings _settings = new();

    public bool IsExiting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // TASK-H1: surface secret-store faults visibly (balloon once the tray exists,
        // a modal box before then). Set before the first secret read below.
        SecretStore.Warn = msg => Dispatcher.Invoke(() => ShowSecretWarning(msg));

        // TASK-23: single instance — second launch pokes the first and exits.
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            // REQ-1: an ensure-launch (login autostart / wake-from-sleep resume task — both
            // pass --minimized) must be QUIET when AEGIS is already up: just exit, no re-pop.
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

        _settings = Settings.Load();
        _services = new AegisServices(apiKey, _settings);

        // TASK-34/36: HUD is a SEPARATE overlay surface (floats over games), not part of the
        // home base. SyncOverlay() shows it only when the cockpit is minimized/hidden.
        _hudWindow = new HudWindow(_services.Controller, _settings.HudCorner);

        // TASK-C1: the cockpit is the home base — radial dashboard + Chat/Diagnostics/Voice.
        _cockpitWindow = new CockpitWindow(_services, this, _settings, () => _settings.Save());
        MainWindow = _cockpitWindow;
        _cockpitWindow.StateChanged += (_, _) => SyncOverlay();
        _cockpitWindow.IsVisibleChanged += (_, _) => SyncOverlay();
        _services.CockpitToggleRequested += on => Dispatcher.Invoke(() =>
        {
            if (on) ShowMainWindow(); else _cockpitWindow.WindowState = WindowState.Minimized;
        });

        _services.Cockpit.Start(); // TASK-M1: keep vitals live for the dashboard AND the phone /status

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
        _hotkeys.KillPressed += () => _services.Controller.CancelAll();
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

        // TASK-38: observe the boot-window app cluster (only acts if we started near boot).
        _bootObserver = new BootObserver(_services.StartupLearner, TimeSpan.FromMinutes(10));
        _bootObserver.Start();

        // TASK-C2: boot to the cockpit unless asked to stay in the tray (autostart/resume
        // ensure-launch, or the "start minimized" option).
        var startHidden = e.Args.Contains("--minimized") || _settings.StartMinimized;
        if (!startHidden)
        {
            ShowCockpit();
            MaybeShowStartupPrompt();
        }
        SyncOverlay();
    }

    private void StartRemoteServer()
    {
        // TASK-19R: one bearer token, generated once, stored DPAPI like the API key.
        _remoteToken = SecretStore.Get("remote_token");
        if (string.IsNullOrWhiteSpace(_remoteToken))
        {
            // TASK-H1: never mint a token we can't persist, and never stand the server up
            // with a phantom token if the store is unreadable — refuse and warn.
            if (SecretStore.State == SecretStore.StoreState.Unreadable)
            {
                ShowSecretWarning("Phone remote is off: the secret store couldn't be read, so the access token can't be loaded or saved. Fix the store, then restart AEGIS.");
                return;
            }
            _remoteToken = NewRemoteToken();
            if (!SecretStore.Set("remote_token", _remoteToken))
            {
                ShowSecretWarning("Phone remote is off: couldn't save a new access token to the secret store.");
                return;
            }
        }

        StartListener();
    }

    // The phone-facing access token. Generated once, persisted in the secret store, and
    // re-minted only on explicit user request (TASK-H2). NOT auto-expiring.
    private static string NewRemoteToken() =>
        Convert.ToBase64String(Guid.NewGuid().ToByteArray())
            .Replace("/", "_").Replace("+", "-").TrimEnd('=');

    private void StartListener()
    {
        _remoteServer = new RemoteServer(_services!.Controller, _remoteToken!, _settings.RemotePort, BuildStatus);
        _ = Task.Run(async () =>
        {
            try { await _remoteServer.StartAsync(); }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() => MessageBox.Show(
                    $"Remote server failed to start on port {_settings.RemotePort}: {ex.Message}",
                    "AEGIS", MessageBoxButton.OK, MessageBoxImage.Warning));
            }
        });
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

        ShowPhoneQr(); // fresh QR for re-pairing
    }

    private void ShowSecretWarning(string message)
    {
        if (_trayIcon is not null)
            _trayIcon.ShowBalloonTip("AEGIS — secret store", message, BalloonIcon.Warning);
        else
            MessageBox.Show(message, "AEGIS — secret store", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void ShowDiagnostics()
    {
        if (_services is not { } s) return;
        new DiagnosticsWindow(() => Aegis.Core.Diag.DiagnosticsReport.Build(s.Diagnostics, s.Memory, s.Usage)).Show();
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
        var state = (_services?.Controller.State ?? Aegis.Core.AssistantState.Idle).ToString().ToLowerInvariant();
        var s = _services?.Cockpit.Last;
        if (s is null) return new { state, machine = Environment.MachineName };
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
        };
    }

    // REQ-1: if autostart is on, make sure the wake-from-sleep task exists (self-heal —
    // e.g. it was added in this version, or a cleanup removed it). Quiet and idempotent.
    private void EnsureResumeTask()
    {
        try { if (StartupManager.IsEnabled && !ResumeTask.Exists()) ResumeTask.Register(); }
        catch { /* scheduler is best-effort; the Run key still covers login */ }
    }

    // Self-heal the autostart entry: re-point it at THIS exe with the correct minimized flag,
    // so a rebuild to a new output path (or a changed StartMinimized) never leaves a stale or
    // wrong-mode Run key (the "it launched the OLD AEGIS / stayed hidden" bug).
    private void EnsureAutostart()
    {
        try { if (StartupManager.IsEnabled) StartupManager.SetEnabled(true, _settings.StartMinimized); }
        catch { /* best-effort */ }
    }

    private string RemoteUrl =>
        $"http://{TailnetHost()}:{_settings.RemotePort}/#{_remoteToken}";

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
                if (!string.IsNullOrWhiteSpace(ip) && ip.StartsWith("100.", StringComparison.Ordinal))
                    return _tailnetHost = ip;
            }
        }
        catch { /* Tailscale not installed / not on PATH — fall through */ }
        return _tailnetHost = Environment.MachineName;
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
                    "AEGIS", MessageBoxButton.OK, MessageBoxImage.Warning));
            }
        });
    }

    private void RestoreWakeWord()
    {
        if (!_settings.WakeWordEnabled) return;
        if (!Aegis.Core.Activation.OpenWakeWordModels.Exist) return; // download happens on manual toggle
        try { _services!.Controller.EnableWakeWord(); }
        catch { /* surfaced when toggled manually */ }
    }

    private void CreateTrayIcon()
    {
        var menu = new System.Windows.Controls.ContextMenu();

        var show = new WpfMenuItem { Header = "Show AEGIS" };
        show.Click += (_, _) => ShowMainWindow();

        var dnd = new WpfMenuItem { Header = "Do not disturb", IsCheckable = true };
        dnd.Click += (_, _) => _services!.Controller.IsDnd = dnd.IsChecked; // TASK-36: wired

        var wake = new WpfMenuItem
        {
            Header = "Wake word (\"Hey Jarvis\")",
            IsCheckable = true,
            IsChecked = _services!.Controller.WakeWordEnabled,
        };
        wake.Click += (_, _) => ToggleWakeWord(wake);

        // TASK-M2: overlay on/off (shows over games when the cockpit is out of the way).
        var hud = new WpfMenuItem { Header = "Game overlay", IsCheckable = true, IsChecked = _settings.HudVisible };
        hud.Click += (_, _) => SetOverlayEnabled(hud.IsChecked);
        _overlayMenuItem = hud;

        var mic = new WpfMenuItem { Header = "Microphone" };
        mic.SubmenuOpened += (_, _) => PopulateMicMenu(mic);
        mic.Items.Add(new WpfMenuItem { Header = "(scanning…)", IsEnabled = false });

        // Cockpit goes fullscreen on this display; primary by default, override persisted.
        var cockpitDisplay = new WpfMenuItem { Header = "Cockpit display" };
        cockpitDisplay.SubmenuOpened += (_, _) => PopulateCockpitDisplayMenu(cockpitDisplay);
        cockpitDisplay.Items.Add(new WpfMenuItem { Header = "(scanning…)", IsEnabled = false });

        var phoneQr = new WpfMenuItem { Header = "Show phone QR…" };
        phoneQr.Click += (_, _) => ShowPhoneQr();

        // TASK-H2: revoke a leaked link — old phones 401 immediately, new QR pops.
        var regenToken = new WpfMenuItem { Header = "Regenerate phone token…" };
        regenToken.Click += (_, _) =>
        {
            var ok = MessageBox.Show(
                "This invalidates the current phone link immediately. Any paired phone will need to re-scan the new QR code.\n\nRegenerate now?",
                "AEGIS — regenerate phone token", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (ok == MessageBoxResult.OK) RegeneratePhoneToken();
        };

        var browserSetup = new WpfMenuItem { Header = "Browser hands setup…" };
        browserSetup.Click += (_, _) => ShowBrowserSetup();

        // TASK-17b: proactive recall is opt-in; memory is always inspectable + wipeable.
        var proactive = new WpfMenuItem
        {
            Header = "Proactive suggestions",
            IsCheckable = true,
            IsChecked = _settings.ProactiveRecallEnabled,
        };
        proactive.Click += (_, _) =>
        {
            _settings.ProactiveRecallEnabled = proactive.IsChecked;
            _settings.Save();
            _services!.Proactive.Enabled = proactive.IsChecked;
        };

        var clearMemory = new WpfMenuItem { Header = "Clear memory…" };
        clearMemory.Click += (_, _) => ClearMemory();

        // TASK-T1: AEGIS's own health report.
        var diagnostics = new WpfMenuItem { Header = "Diagnostics…" };
        diagnostics.Click += (_, _) => ShowDiagnostics();

        // TASK-C2: boot straight to the tray instead of the cockpit.
        var startInTray = new WpfMenuItem
        {
            Header = "Start in tray", IsCheckable = true, IsChecked = _settings.StartMinimized,
        };
        startInTray.Click += (_, _) => { _settings.StartMinimized = startInTray.IsChecked; _settings.Save(); };

        // TASK-29: premium voice toggle (D5 — last swap, gated, opt-in).
        var premiumVoice = new WpfMenuItem
        {
            Header = "Premium voice (ElevenLabs)",
            IsCheckable = true,
            IsChecked = _settings.UsePremiumVoice,
        };
        premiumVoice.Click += (_, _) => TogglePremiumVoice(premiumVoice);

        var autoStart = new WpfMenuItem
        {
            Header = "Start with Windows",
            IsCheckable = true,
            IsChecked = StartupManager.IsEnabled,
        };
        autoStart.Click += (_, _) =>
        {
            StartupManager.SetEnabled(autoStart.IsChecked, _settings.StartMinimized);
            // REQ-1: the resume-from-sleep task lives and dies with autostart.
            if (autoStart.IsChecked) ResumeTask.Register(); else ResumeTask.Unregister();
        };

        var spend = new WpfMenuItem { IsEnabled = false };

        var exit = new WpfMenuItem { Header = "Exit" };
        exit.Click += (_, _) => ExitApplication();

        menu.Items.Add(show);
        menu.Items.Add(new WpfSeparator());
        menu.Items.Add(dnd);
        menu.Items.Add(wake);
        menu.Items.Add(hud);
        menu.Items.Add(cockpitDisplay);
        menu.Items.Add(proactive);
        menu.Items.Add(premiumVoice);
        menu.Items.Add(mic);
        menu.Items.Add(phoneQr);
        menu.Items.Add(regenToken);
        menu.Items.Add(browserSetup);
        menu.Items.Add(clearMemory);
        menu.Items.Add(diagnostics);
        menu.Items.Add(autoStart);
        menu.Items.Add(startInTray);
        menu.Items.Add(spend);
        menu.Items.Add(new WpfSeparator());
        menu.Items.Add(exit);

        menu.Opened += (_, _) =>
        {
            var usage = _services!.Usage;
            spend.Header = $"Spend: ${usage.CostToday():0.####} today / ${usage.CostThisMonth():0.##} month";
        };

        _trayIcon = new TaskbarIcon
        {
            ToolTipText = "AEGIS",
            IconSource = new System.Windows.Media.Imaging.BitmapImage(
                new Uri("pack://application:,,,/Assets/aegis.ico")),
            ContextMenu = menu,
        };
        _trayIcon.TrayMouseDoubleClick += (_, _) => ShowMainWindow();
    }

    private async void ToggleWakeWord(WpfMenuItem item)
    {
        if (!item.IsChecked)
        {
            _services!.Controller.DisableWakeWord();
            _settings.WakeWordEnabled = false;
            _settings.Save();
            return;
        }

        // openWakeWord: fully local, no key. First enable downloads ~3.7MB of ONNX models.
        if (!Aegis.Core.Activation.OpenWakeWordModels.Exist)
        {
            item.IsEnabled = false;
            item.Header = "Wake word (downloading models…)";
            try { await Aegis.Core.Activation.OpenWakeWordModels.DownloadAsync(); }
            catch (Exception ex)
            {
                item.IsChecked = false;
                item.IsEnabled = true;
                item.Header = "Wake word (\"Hey Jarvis\")";
                MessageBox.Show($"Couldn't download wake-word models: {ex.Message}", "AEGIS",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            item.IsEnabled = true;
            item.Header = "Wake word (\"Hey Jarvis\")";
        }

        try
        {
            _services!.Controller.EnableWakeWord();
            _settings.WakeWordEnabled = true;
            _settings.Save();
        }
        catch (Exception ex)
        {
            item.IsChecked = false;
            MessageBox.Show($"Wake word failed to start: {ex.Message}", "AEGIS",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void PopulateMicMenu(WpfMenuItem micMenu)
    {
        micMenu.Items.Clear();

        var defaultItem = new WpfMenuItem
        {
            Header = "System default (communications)",
            IsCheckable = true,
            IsChecked = _settings.MicDeviceId is null,
        };
        defaultItem.Click += (_, _) => SelectMic(null);
        micMenu.Items.Add(defaultItem);

        foreach (var (id, name) in MicCapture.ListDevices())
        {
            var item = new WpfMenuItem
            {
                Header = name,
                IsCheckable = true,
                IsChecked = _settings.MicDeviceId == id,
            };
            var deviceId = id;
            item.Click += (_, _) => SelectMic(deviceId);
            micMenu.Items.Add(item);
        }
    }

    private void SelectMic(string? deviceId)
    {
        _settings.MicDeviceId = deviceId;
        _settings.Save();
        _services!.Mic.SetDevice(deviceId);
    }

    private void PopulateCockpitDisplayMenu(WpfMenuItem displayMenu)
    {
        displayMenu.Items.Clear();

        var primary = new WpfMenuItem
        {
            Header = "Primary display",
            IsCheckable = true,
            IsChecked = _settings.CockpitMonitor is null,
        };
        primary.Click += (_, _) => SelectCockpitMonitor(null);
        displayMenu.Items.Add(primary);

        foreach (var mon in Monitors.All())
        {
            var item = new WpfMenuItem
            {
                Header = mon.Label,
                IsCheckable = true,
                IsChecked = _settings.CockpitMonitor == mon.DeviceName,
            };
            var device = mon.DeviceName;
            item.Click += (_, _) => SelectCockpitMonitor(device);
            displayMenu.Items.Add(item);
        }
    }

    private void SelectCockpitMonitor(string? deviceName)
    {
        _settings.CockpitMonitor = deviceName;
        _settings.Save();
        // If the cockpit is up, move it to the new display immediately.
        if (_cockpitWindow is { IsVisible: true })
            Monitors.FillWindow(_cockpitWindow, Monitors.Resolve(deviceName));
    }

    // Called when the cockpit is dragged onto another monitor — it already re-filled itself,
    // so just remember the choice (used on next launch + reflected in the tray picker).
    public void PersistCockpitMonitor(string deviceName)
    {
        _settings.CockpitMonitor = deviceName;
        _settings.Save();
    }

    private void ShowPhoneQr()
    {
        if (_remoteToken is null) return;
        var url = RemoteUrl;
        // If the host isn't a Tailscale 100.x address, the tunnel isn't ready — the QR will
        // only work on the same LAN. Say so plainly instead of letting the phone time out.
        var tailnetReady = new Uri(url).Host.StartsWith("100.", StringComparison.Ordinal);
        new QrWindow(url, tailnetReady).Show();
    }

    private void ShowBrowserSetup()
    {
        // The extension is unpacked; point Zach at the folder for chrome://extensions
        // "Load unpacked". The native host is already registered at startup.
        var folder = NativeHostInstaller.ExtensionFolder;
        var result = MessageBox.Show(
            "Browser hands need a one-time Chrome step:\n\n" +
            "1. Open chrome://extensions\n" +
            "2. Enable Developer mode (top-right)\n" +
            "3. Click 'Load unpacked' and pick the folder I'm about to open.\n\n" +
            "The native host is already registered. Open the extension folder now?",
            "AEGIS — Browser hands", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (result == MessageBoxResult.Yes && Directory.Exists(folder))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    private void TogglePremiumVoice(WpfMenuItem item)
    {
        if (!item.IsChecked)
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
                "From elevenlabs.io → Profile. Enables the premium streaming voice. Stored DPAPI-encrypted. " +
                $"Voice ID '{_settings.ElevenLabsVoiceId}' (edit settings.json to change the voice).");
            if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.ApiKey))
            {
                item.IsChecked = false;
                return;
            }
            key = dialog.ApiKey;
            SecretStore.Set("elevenlabs_api_key", key);
        }

        _services!.SetPremiumVoice(true, key, _settings.ElevenLabsVoiceId);
        _settings.UsePremiumVoice = true;
        _settings.Save();
    }

    private void ClearMemory()
    {
        var confirm = MessageBox.Show(
            "Wipe everything AEGIS remembers — aliases, preferences, routines, and the action log?\n\n" +
            "This can't be undone.",
            "AEGIS — Clear memory", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm == MessageBoxResult.Yes)
        {
            _services!.Memory.ClearAll();
            MessageBox.Show("Memory cleared.", "AEGIS", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    // TASK-C1: bring the home base up, fullscreen on the chosen monitor.
    private void ShowCockpit()
    {
        if (_cockpitWindow is null) return;
        _cockpitWindow.Show();
        if (_cockpitWindow.WindowState == WindowState.Minimized)
            _cockpitWindow.WindowState = WindowState.Normal;
        Monitors.FillWindow(_cockpitWindow, Monitors.Resolve(_settings.CockpitMonitor));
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
        if (_overlayMenuItem is not null) _overlayMenuItem.IsChecked = on;
        _cockpitWindow?.SetOverlayChecked(on);
        SyncOverlay();
    }

    // The overlay and the home base are different surfaces: show the HUD only while the
    // cockpit is out of the way (minimized/hidden — i.e. you're in a game), never on top of it.
    private void SyncOverlay()
    {
        if (_cockpitWindow is null || _services is null) return;
        // Metrics run continuously (TASK-M1: the phone /status stays live even while the
        // cockpit is minimized during a game) — SyncOverlay only manages the HUD surface.
        var active = _cockpitWindow.IsVisible && _cockpitWindow.WindowState != WindowState.Minimized;
        if (active) _hudWindow?.Hide();
        else if (_settings.HudVisible) _hudWindow?.Show();
    }

    // TASK-C2: once a startup routine has been learned (TASK-38 → save_startup_routine),
    // offer to run it on boot — offer only, never auto-run.
    private void MaybeShowStartupPrompt()
    {
        if (_services is null || _cockpitWindow is null) return;
        var steps = _services.Memory.GetRoutine("startup");
        if (steps is null || steps.Count == 0) return;
        _cockpitWindow.ShowStartupPrompt(string.Join("  ·  ", steps), "startup",
            () => _ = _services.Controller.SubmitTextAsync("startup"));
    }

    // Tray / single-instance / double-click entry point — brings the cockpit home base up.
    private void ShowMainWindow() => ShowCockpit();

    public void ExitApplication()
    {
        IsExiting = true;
        _hotkeys?.Dispose();
        _bootObserver?.Dispose();
        _services?.Cockpit.Stop();
        _trayIcon?.Dispose();
        _cockpitWindow?.Close();
        _hudWindow?.Close();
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
