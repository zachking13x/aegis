using System.Windows.Threading;
using Aegis.Core.Reminders;

namespace Aegis.App;

/// <summary>
/// Polls the ReminderStore on the UI thread and fires due reminders exactly once. The "fire"
/// action (tray balloon + optional speech) is supplied by the App so this stays UI-agnostic.
/// </summary>
public sealed class ReminderService
{
    private readonly ReminderStore _store;
    private readonly Action<string> _fire;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(20) };

    public ReminderService(ReminderStore store, Action<string> fire)
    {
        _store = store;
        _fire = fire;
        _timer.Tick += (_, _) => Check();
    }

    public void Start() { _timer.Start(); Check(); } // catch any already-overdue on launch

    private void Check()
    {
        foreach (var r in _store.Due(DateTime.UtcNow))
        {
            _store.MarkFired(r.Id); // mark first so a slow/failing fire can't double-announce
            try { _fire(r.Text); } catch { /* surfacing is best-effort */ }
        }
    }
}
