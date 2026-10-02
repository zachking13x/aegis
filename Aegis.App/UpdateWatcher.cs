using System.Diagnostics;
using System.Windows.Threading;
using Aegis.App.Theming;
using Aegis.Core.Confirm;
using Aegis.Core.Notify;
using Aegis.Core.Updates;

namespace Aegis.App;

/// <summary>
/// Background "watch for updates" feature: on startup (after a short delay) and every few hours, checks winget
/// apps + the Windows-update count. When a NEW set of updates appears it nudges Zach — a Pushover notification
/// to his phone AND a subtle desktop popup that asks if/when to install (Update now / Tonight / Not now). "Update
/// now" installs the app updates (first-party gate approval, no second card); "Tonight" schedules them for 8 PM
/// (before the 9 PM sleep); OS updates hand off to the Windows Update page. Dedups on the update-set signature so
/// it notifies once per distinct set, never nags.
/// </summary>
public sealed class UpdateWatcher : IDisposable
{
    private readonly UpdateWatch _watch;
    private readonly ConfirmationGate _gate;
    private readonly Func<Theme> _theme;
    private readonly Settings _settings;
    private readonly Action _save;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromHours(6) };
    private DispatcherTimer? _tonight;
    private UpdateToastWindow? _toast;

    public UpdateWatcher(AegisServices services, Settings settings, Action save, Dispatcher dispatcher)
    {
        _watch = new UpdateWatch(services.Winget);
        _gate = services.Confirm;
        _theme = () => services.Theme.Active;
        _settings = settings;
        _save = save;
        _dispatcher = dispatcher;
        _timer.Tick += async (_, _) => await CheckAndNotifyAsync();
    }

    public void Start()
    {
        _timer.Start();
        // First check ~2 min after boot, off the UI thread, so startup isn't slowed by a winget/WU scan.
        _ = Task.Run(async () => { await Task.Delay(TimeSpan.FromMinutes(2)); await CheckAndNotifyAsync(); });
    }

    public async Task CheckAndNotifyAsync()
    {
        if (!_settings.UpdateWatchEnabled) return;

        UpdateWatch.Report report;
        try { report = await _watch.CheckAsync(); }
        catch { return; } // a check failure just waits for the next cycle
        if (!report.Any) return;
        if (report.Signature == _settings.LastUpdateSignature) return; // already nudged about this exact set

        // Stamp first so a slow/failed notify can't double-nag on the next tick.
        _settings.LastUpdateSignature = report.Signature;
        _save();

        var headline = Headline(report);
        var detail = Detail(report);
        _ = PhonePush.SendAsync($"{headline}\n{detail}\nOpen Marvin to update, or say \"update my apps\".",
            "Marvin — Updates ready");
        _dispatcher.Invoke(() => ShowToast(report, headline, detail));
    }

    private static string Headline(UpdateWatch.Report r)
    {
        var parts = new List<string>();
        if (r.Apps.Count > 0) parts.Add($"{r.Apps.Count} app update{(r.Apps.Count == 1 ? "" : "s")}");
        if (r.WindowsUpdates > 0) parts.Add($"{r.WindowsUpdates} Windows update{(r.WindowsUpdates == 1 ? "" : "s")}");
        return $"{string.Join(" + ", parts)} ready";
    }

    private static string Detail(UpdateWatch.Report r)
    {
        if (r.Apps.Count == 0) return "Windows has updates waiting.";
        var names = r.Apps.Take(4).Select(a => a.Name);
        var extra = r.Apps.Count > 4 ? $" +{r.Apps.Count - 4} more" : "";
        return string.Join(", ", names) + extra + ".";
    }

    private void ShowToast(UpdateWatch.Report report, string headline, string detail)
    {
        try { _toast?.Close(); } catch { }
        _toast = new UpdateToastWindow(_theme(), headline, detail, report.WindowsUpdates,
            onUpdateNow: () => _ = ApplyAppsAsync(report),
            onTonight: () => ScheduleTonight(report),
            onDismiss: () => { /* signature already stamped → no re-nag until the set changes */ },
            onOpenWindowsUpdate: OpenWindowsUpdate);
        _toast.Show();
    }

    // Update now: first-party approval (the toast click IS the confirm), then apply every app update.
    private async Task ApplyAppsAsync(UpdateWatch.Report report)
    {
        if (report.Apps.Count == 0) { OpenWindowsUpdate(); return; }

        var token = _gate.ApproveFromUi(new ActionPayload(
            Kind: "apply_update",
            Title: "Install all available app updates",
            Fields: new[] { new ActionField("Apps", string.Join(", ", report.Apps.Select(a => a.Name))) },
            Body: null));

        string result;
        try { result = await _watch.ApplyAllAsync(token, report.Apps); }
        catch (Exception ex) { result = $"Update run hit a snag: {ex.Message}"; }

        // The set just changed (things got installed) — clear the stamp so the next check notifies fresh.
        _settings.LastUpdateSignature = "";
        _save();
        _ = PhonePush.SendAsync(result, "Marvin — Updates");
    }

    private void ScheduleTonight(UpdateWatch.Report report)
    {
        var now = DateTime.Now;
        var target = now.Date.AddHours(20);          // 8 PM, before the 9 PM sleep
        if (target <= now) target = now.AddHours(1); // already evening → do it within the hour
        _tonight?.Stop();
        _tonight = new DispatcherTimer { Interval = target - now };
        _tonight.Tick += async (_, _) => { _tonight!.Stop(); await ApplyAppsAsync(report); };
        _tonight.Start();
        _ = PhonePush.SendAsync($"Okay — I'll update your apps around {target:h:mm tt}.", "Marvin — Updates scheduled");
    }

    private static void OpenWindowsUpdate()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:windowsupdate") { UseShellExecute = true }); }
        catch { }
    }

    public void Dispose()
    {
        _timer.Stop();
        _tonight?.Stop();
        try { _toast?.Close(); } catch { }
    }
}
