using Aegis.Core.Memory;
using Aegis.Core.Tasks;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// The jobs store + the background task runner: jobs record/read back newest-first, complete with a result,
/// stay bounded, are wiped by ClearAll, and orphaned 'running' rows are cleaned up on startup. The service
/// runs a job off the caller's thread, persists the outcome, and raises Completed with the result (success,
/// failure, and empty-result paths).
/// </summary>
public class BackgroundTaskTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"aegis-jobs-{Guid.NewGuid():N}.db");

    // ---- jobs store ----

    [Fact]
    public void Job_records_and_completes()
    {
        using var m = new MemoryStore(_db);
        var id = m.RecordJob("research keyboards");
        Assert.True(id > 0);
        Assert.Single(m.RunningJobs());

        m.CompleteJob(id, "done", "The top pick is the X.");
        Assert.Empty(m.RunningJobs());
        var j = m.RecentJobs()[0];
        Assert.Equal("done", j.Status);
        Assert.Equal("The top pick is the X.", j.Result);
        Assert.NotNull(j.Finished);
    }

    [Fact]
    public void Orphaned_running_jobs_are_marked_interrupted()
    {
        using var m = new MemoryStore(_db);
        m.RecordJob("a long job");                 // left 'running' as if the app was killed
        m.MarkRunningJobsInterrupted();
        Assert.Empty(m.RunningJobs());
        Assert.Equal("interrupted", m.RecentJobs()[0].Status);
    }

    [Fact]
    public void Jobs_are_bounded()
    {
        using var m = new MemoryStore(_db);
        for (var i = 0; i < 80; i++) m.RecordJob($"job {i}");
        Assert.True(m.JobCount() <= 60);
    }

    [Fact]
    public void ClearAll_wipes_jobs()
    {
        using var m = new MemoryStore(_db);
        m.RecordJob("x");
        m.ClearAll();
        Assert.Equal(0, m.JobCount());
    }

    // ---- service ----

    [Fact]
    public async Task Service_runs_job_and_reports_result()
    {
        using var m = new MemoryStore(_db);
        var done = new TaskCompletionSource<MemoryStore.BackgroundJob>();
        using var svc = new BackgroundTaskService(m, (goal, _) => Task.FromResult($"result for: {goal}"));
        svc.Completed += j => done.TrySetResult(j);

        var id = svc.Start("summarize the news");
        Assert.True(id > 0);

        var job = await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("done", job.Status);
        Assert.Equal("result for: summarize the news", job.Result);
        Assert.Equal("done", m.RecentJobs()[0].Status); // persisted
    }

    [Fact]
    public async Task Service_reports_a_failure_without_throwing()
    {
        using var m = new MemoryStore(_db);
        var done = new TaskCompletionSource<MemoryStore.BackgroundJob>();
        using var svc = new BackgroundTaskService(m, (_, _) => throw new InvalidOperationException("boom"));
        svc.Completed += j => done.TrySetResult(j);

        svc.Start("do the thing");
        var job = await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("failed", job.Status);
        Assert.Contains("boom", job.Result);
        Assert.Equal("failed", m.RecentJobs()[0].Status);
    }

    [Fact]
    public async Task Empty_result_still_completes_cleanly()
    {
        using var m = new MemoryStore(_db);
        var done = new TaskCompletionSource<MemoryStore.BackgroundJob>();
        using var svc = new BackgroundTaskService(m, (_, _) => Task.FromResult("   "));
        svc.Completed += j => done.TrySetResult(j);

        svc.Start("noop");
        var job = await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("done", job.Status);
        Assert.False(string.IsNullOrWhiteSpace(job.Result)); // filled in with a friendly default
    }

    [Fact]
    public void Empty_goal_is_ignored()
    {
        using var m = new MemoryStore(_db);
        using var svc = new BackgroundTaskService(m, (_, _) => Task.FromResult("x"));
        Assert.Equal(0, svc.Start("   "));
        Assert.Equal(0, m.JobCount());
    }

    public void Dispose()
    {
        try { if (File.Exists(_db)) File.Delete(_db); } catch { }
    }
}
