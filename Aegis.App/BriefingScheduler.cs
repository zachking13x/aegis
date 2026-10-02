using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Aegis.App;

/// <summary>
/// TASK-R1: fires the briefing 3×/day — morning on startup/first-unlock (tied to when Zach
/// actually sits down, not a fixed clock), afternoon + evening at configurable hours. In-app
/// timer (not Task Scheduler) so it's driven by Marvin's own state. Per-slot, per-day "last fired"
/// stamps (persisted in settings) prevent double-fires across restarts/unlocks.
/// </summary>
public sealed class BriefingScheduler : IDisposable
{
    private readonly Settings _settings;
    private readonly Action _save;
    private readonly Action<string> _fire;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(60) };

    public BriefingScheduler(Settings settings, Action save, Action<string> fire)
    {
        _settings = settings;
        _save = save;
        _fire = fire;
        _timer.Tick += (_, _) => Check();
        SystemEvents.SessionSwitch += OnSessionSwitch; // first unlock of the day = morning trigger
    }

    public void Start()
    {
        Check();          // morning, if this is the first run today
        _timer.Start();
    }

    private static string Today => DateTime.Now.ToString("yyyy-MM-dd");

    private void Check()
    {
        if (!_settings.BriefingsEnabled) return;
        var now = DateTime.Now;

        // Morning: first time we're up today, once it's a sane hour (no 3am-unlock briefing).
        if (now.Hour >= 4 && _settings.LastMorningReport != Today)
            FireSlot("morning", () => _settings.LastMorningReport = Today);

        if (now.Hour >= _settings.AfternoonReportHour && _settings.LastAfternoonReport != Today)
            FireSlot("afternoon", () => _settings.LastAfternoonReport = Today);

        if (now.Hour >= _settings.EveningReportHour && _settings.LastEveningReport != Today)
            FireSlot("evening", () => _settings.LastEveningReport = Today);
    }

    private void FireSlot(string slot, Action stamp)
    {
        stamp();      // stamp BEFORE firing so a slow/throwing delivery can't double-fire next tick
        _save();
        try { _fire(slot); } catch { /* a bad report must not break the scheduler */ }
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.SessionLogon)
            Application.Current?.Dispatcher.Invoke(Check);
    }

    public void Dispose()
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _timer.Stop();
    }
}
