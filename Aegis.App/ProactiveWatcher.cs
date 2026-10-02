using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using Aegis.Core.Proactive;
using Aegis.Core.Tools;
using Hardcodet.Wpf.TaskbarNotification;

namespace Aegis.App;

/// <summary>
/// TASK-INT3: proactive awareness. Watches data Marvin already has and flags things that genuinely
/// matter — low disk, a long-running app, a stale repo, late night, degrading health. Every flag is
/// OFF by default and opted into per-category; each is informational/OFFER-ONLY (never acts on its
/// own — any action would go through the gate). DND = card only (no speech). Idle-aware (speaks only
/// when free, else the tray card). Each flag fires at most once per cooldown so it can't nag.
/// </summary>
public sealed class ProactiveWatcher : IDisposable
{
    private readonly Settings _settings;
    private readonly AegisServices _services;
    private readonly Func<bool> _freeToSpeak;
    private readonly Action<string> _speak;
    private readonly Action<string, string> _card; // (title, message) → tray card
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(5) };
    private readonly Dictionary<string, DateTime> _lastFired = new();
    private readonly TimePatternAnticipator _anticipator = new();
    private readonly string _aegisRepo = @"C:\Users\Zachk\source\repos\Aegis";

    public ProactiveWatcher(Settings settings, AegisServices services,
        Func<bool> freeToSpeak, Action<string> speak, Action<string, string> card)
    {
        _settings = settings;
        _services = services;
        _freeToSpeak = freeToSpeak;
        _speak = speak;
        _card = card;
        _timer.Tick += (_, _) => Check();
    }

    public void Start() => _timer.Start(); // first pass after one interval — no nag the instant you boot

    private void Check()
    {
        if (!_settings.ProactiveAlertsEnabled) return; // master quiet switch

        if (_settings.FlagDiskLow && _services.Cockpit.Last is { } s && s.DiskFreePct < _settings.DiskLowPct)
            Fire("disk", "Low disk", $"Disk's at {s.DiskFreePct:0}% free — might want to clear some space.");

        if (_settings.FlagHealth && _services.Diagnostics.HealthWarning() is { } warn)
            Fire("health", "Heads up", warn);

        if (_settings.FlagLateNight)
        {
            var h = DateTime.Now.Hour;
            if (h is >= 1 and < 5) Fire("latenight", "Late one", $"It's {DateTime.Now:HH:mm} — burning the midnight oil.");
        }

        if (_settings.FlagLongProcess && LongRunningApp() is { } lp)
            Fire("longproc:" + lp.name, "Still running", $"{lp.name} has been open about {lp.hours}h.");

        if (_settings.FlagStaleRepo && StaleRepoDays() is { } d && d >= _settings.StaleRepoDays)
            Fire("staterepo", "Stale repo", $"No commits to the Marvin repo in {d} days.");

        // Anticipation from Marvin's own launch history: the app Zach usually opens around this time of day.
        if (_settings.FlagAppRoutine && UsualAppNow() is { } app)
            Fire("appnow:" + app, "Usual time", $"You usually open {app} around now — want me to?");
    }

    // The app Zach habitually launches around this hour (from action_log), not already opened today — or null.
    private string? UsualAppNow()
    {
        var history = _services.Memory.LaunchHistory(21)  // ~3 weeks of habit
            .Select(l => new TimePatternAnticipator.Launch(l.App, l.WhenUtc.ToLocalTime()))
            .ToList();
        if (history.Count == 0) return null;
        var today = DateTime.Now.Date;
        var alreadyToday = history.Where(l => l.WhenLocal.Date == today)
            .Select(l => l.App).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _anticipator.Predict(history, DateTime.Now, alreadyToday);
    }

    private void Fire(string key, string title, string message)
    {
        if (_lastFired.TryGetValue(key, out var last) &&
            DateTime.UtcNow - last < TimeSpan.FromHours(_settings.ProactiveCooldownHours)) return;
        _lastFired[key] = DateTime.UtcNow;

        // DND → card only. Otherwise speak if we're free (idle / not in a game), else still card it.
        _card(title, message);
        if (!_services.Controller.IsDnd && _freeToSpeak())
            _speak(message);
    }

    private (string name, int hours)? LongRunningApp()
    {
        try
        {
            var cutoff = TimeSpan.FromHours(_settings.LongProcessHours);
            foreach (var p in Process.GetProcesses())
            {
                if (p.MainWindowHandle == 0 || RunningApps.IsBlocked(p.ProcessName)) continue;
                try
                {
                    var up = DateTime.Now - p.StartTime;
                    if (up > cutoff) return (p.ProcessName, (int)up.TotalHours);
                }
                catch { /* access denied on a system process — skip */ }
            }
        }
        catch { }
        return null;
    }

    private int? StaleRepoDays()
    {
        try
        {
            if (!Directory.Exists(Path.Combine(_aegisRepo, ".git"))) return null;
            var psi = new ProcessStartInfo("git", "log -1 --format=%ct")
            {
                WorkingDirectory = _aegisRepo, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return null;
            var outp = p.StandardOutput.ReadLine();
            p.WaitForExit(3000);
            if (long.TryParse(outp?.Trim(), out var unix))
                return (int)(DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(unix)).TotalDays;
        }
        catch { }
        return null;
    }

    public void Dispose() => _timer.Stop();
}
