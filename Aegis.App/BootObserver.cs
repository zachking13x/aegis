using System.Threading;
using Aegis.Core.Memory;
using Aegis.Core.Tools;

namespace Aegis.App;

/// <summary>
/// TASK-38: watches which apps appear in the boot window and records the cluster
/// (one row/day). Observes ACTIONS — what actually opened — never how Zach talks.
/// Only runs when Marvin started close to boot (auto-start), so a mid-day manual
/// launch of Marvin doesn't get mistaken for a startup cluster.
/// </summary>
public sealed class BootObserver : IDisposable
{
    private readonly StartupLearner _learner;
    private readonly TimeSpan _window;
    private readonly HashSet<string> _baseline;
    private readonly HashSet<string> _appeared = new(StringComparer.OrdinalIgnoreCase);
    private Timer? _timer;
    private DateTime _endUtc;

    public BootObserver(StartupLearner learner, TimeSpan window)
    {
        _learner = learner;
        _window = window;
        _baseline = Snapshot(); // what's already open when Marvin comes up
    }

    /// <param name="isAutostart">true when Marvin was launched at logon (the Startup shortcut / resume task
    /// pass --autostart/--minimized). This is the RELIABLE boot signal — uptime is NOT, because Windows
    /// Fast Startup keeps the uptime clock high across a "shutdown", which made the old uptime-only check
    /// skip learning on nearly every boot (only one true cold boot ever got recorded).</param>
    public void Start(bool isAutostart)
    {
        // Record a startup cluster when this is a logon launch, OR (fallback) when the box genuinely just
        // booted. A mid-day MANUAL launch (no autostart flag, high uptime) still won't record a phantom.
        var freshBoot = Environment.TickCount64 <= (long)_window.TotalMilliseconds + 5 * 60_000;
        if (!isAutostart && !freshBoot) return;

        _endUtc = DateTime.UtcNow + _window;
        _timer = new Timer(_ => Poll(), null, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20));
    }

    private void Poll()
    {
        foreach (var name in Snapshot())
            if (!_baseline.Contains(name)) _appeared.Add(name);

        if (DateTime.UtcNow < _endUtc) return;

        _timer?.Dispose();
        _timer = null;
        if (_appeared.Count > 0) _learner.RecordBootApps(_appeared);
    }

    private static HashSet<string> Snapshot() =>
        RunningApps.List()
            .Where(a => !RunningApps.IsBlocked(a.ProcessName))
            .Select(a => a.ProcessName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public void Dispose() => _timer?.Dispose();
}
