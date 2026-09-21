using Aegis.Core.Memory;

namespace Aegis.Core.Tasks;

/// <summary>
/// Runs long jobs in the background so a conversation turn never blocks on slow work. "Research X and tell me
/// when done", "keep drafting Y in the background" → <see cref="Start"/> records the job, runs it OFF the turn
/// on a fresh, isolated brain context, persists the result, and raises <see cref="Completed"/> so the app can
/// ping Zach (phone push + a spoken/card notice). Every job is a row in the jobs table, so its status survives
/// across turns and the result is readable later (KNOWS tab / check_tasks).
///
/// Concurrency is bounded. Unattended work still hits the ConfirmationGate for anything destructive — with no
/// one to approve, those calls fail safe, which is the correct conservative behavior for a background job.
/// Execution is in-process: a job can't resume after an app restart, so leftover 'running' rows from a previous
/// session are marked 'interrupted' when the service starts.
/// </summary>
public sealed class BackgroundTaskService : IDisposable
{
    private readonly MemoryStore _memory;
    private readonly Func<string, CancellationToken, Task<string>> _run; // does a goal end-to-end → result text
    private readonly SemaphoreSlim _slots;
    private readonly CancellationTokenSource _shutdown = new();
    private int _active;

    /// <summary>Fired when a job finishes (done / failed / interrupted) — the app notifies Zach. Worker thread.</summary>
    public event Action<MemoryStore.BackgroundJob>? Completed;
    /// <summary>Fired when a job starts — lets the UI reflect "working on it" immediately. Worker thread.</summary>
    public event Action<MemoryStore.BackgroundJob>? Started;

    public BackgroundTaskService(MemoryStore memory, Func<string, CancellationToken, Task<string>> run, int maxConcurrent = 3)
    {
        _memory = memory;
        _run = run;
        _slots = new SemaphoreSlim(Math.Max(1, maxConcurrent), Math.Max(1, maxConcurrent));
        _memory.MarkRunningJobsInterrupted(); // clean up jobs a previous restart cut off
    }

    /// <summary>Jobs queued or running right now.</summary>
    public int ActiveCount => Volatile.Read(ref _active);

    /// <summary>Kick off a background job. Returns the job id (0 if the goal was empty).</summary>
    public long Start(string goal)
    {
        var g = (goal ?? "").Trim();
        if (g.Length == 0) return 0;
        var id = _memory.RecordJob(g);
        if (id == 0) return 0;

        Interlocked.Increment(ref _active);
        Started?.Invoke(new MemoryStore.BackgroundJob(id, g, "running", "", DateTime.UtcNow, null));
        _ = RunJobAsync(id, g);
        return id;
    }

    private async Task RunJobAsync(long id, string goal)
    {
        var status = "done";
        string result;
        try
        {
            await _slots.WaitAsync(_shutdown.Token); // bound concurrency — wait our turn
            try { result = await _run(goal, _shutdown.Token); }
            finally { _slots.Release(); }
            if (string.IsNullOrWhiteSpace(result)) result = "Done — nothing to report.";
        }
        catch (OperationCanceledException)
        {
            status = "interrupted";
            result = "Stopped before it finished.";
        }
        catch (Exception ex)
        {
            status = "failed";
            result = $"It hit a snag: {ex.Message}";
        }
        finally
        {
            Interlocked.Decrement(ref _active);
        }

        _memory.CompleteJob(id, status, result);
        Completed?.Invoke(new MemoryStore.BackgroundJob(id, goal, status, result, DateTime.UtcNow, DateTime.UtcNow));
    }

    public void Dispose()
    {
        try { _shutdown.Cancel(); } catch { }
        _shutdown.Dispose();
        _slots.Dispose();
    }
}
