using System.Windows.Threading;
using Aegis.Core.Timers;

namespace Aegis.App;

/// <summary>
/// TASK-LIFE4: polls the TimerStore once a second and fires due timers/alarms exactly once. 1s (vs the
/// reminder service's 20s) so a kitchen timer alerts on time. The "fire" action (spoken + cockpit card)
/// is supplied by the App so this stays UI-agnostic.
/// </summary>
public sealed class TimerService
{
    private readonly TimerStore _store;
    private readonly Action<CountdownTimer> _fire;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public TimerService(TimerStore store, Action<CountdownTimer> fire)
    {
        _store = store;
        _fire = fire;
        _timer.Tick += (_, _) => Check();
    }

    public void Start() { _timer.Start(); Check(); } // catch any already-overdue on launch

    private void Check()
    {
        foreach (var t in _store.Due(DateTime.UtcNow))
        {
            _store.MarkFired(t.Id); // mark first so a slow/failing fire can't double-announce
            try { _fire(t); } catch { /* surfacing is best-effort */ }
        }
    }
}
