using System.Text.Json;
using Aegis.Core.Timers;
using Xunit;

namespace Aegis.Tests;

public class TimerTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aegis-timers-{Guid.NewGuid():N}.db");

    [Fact]
    public async Task Countdown_timer_sets_and_is_active()
    {
        using var store = new TimerStore(_dbPath);
        var reply = await new SetTimerTool(store).ExecuteAsync(Json("""{ "minutes": 10, "label": "pasta" }"""));
        Assert.Contains("10 minute", reply);

        var active = store.Active();
        Assert.Single(active);
        Assert.Equal("pasta", active[0].Label);
        Assert.Equal("timer", active[0].Kind);
        Assert.True(active[0].DueUtc > DateTime.UtcNow.AddMinutes(9));
    }

    [Fact]
    public async Task Alarm_uses_clock_time()
    {
        using var store = new TimerStore(_dbPath);
        var reply = await new SetTimerTool(store).ExecuteAsync(Json("""{ "at": "3pm", "label": "meeting" }"""));
        Assert.Contains("Alarm set", reply);
        Assert.Equal("alarm", store.Active()[0].Kind);
    }

    [Fact]
    public async Task Status_reports_time_left_and_cancel_clears()
    {
        using var store = new TimerStore(_dbPath);
        await new SetTimerTool(store).ExecuteAsync(Json("""{ "minutes": 5, "label": "tea" }"""));

        var status = await new TimerStatusTool(store).ExecuteAsync(Json("{}"));
        Assert.Contains("tea", status);
        Assert.Contains("left", status);

        var cancel = await new CancelTimerTool(store).ExecuteAsync(Json("""{ "label": "tea" }"""));
        Assert.Contains("Cancelled", cancel);
        Assert.Empty(store.Active());
    }

    [Fact]
    public void Due_returns_overdue_only()
    {
        using var store = new TimerStore(_dbPath);
        store.Add("past", DateTime.UtcNow.AddSeconds(-5), "timer");
        store.Add("future", DateTime.UtcNow.AddMinutes(5), "timer");
        var due = store.Due(DateTime.UtcNow);
        Assert.Single(due);
        Assert.Equal("past", due[0].Label);
    }

    [Fact]
    public void Humanize_reads_naturally()
    {
        Assert.Equal("10 minutes", SetTimerTool.Humanize(TimeSpan.FromMinutes(10)));
        Assert.Equal("45 seconds", SetTimerTool.Humanize(TimeSpan.FromSeconds(45)));
        Assert.Equal("1 hour 5 minutes", SetTimerTool.Humanize(TimeSpan.FromMinutes(65)));
        Assert.Equal("1 minute", SetTimerTool.Humanize(TimeSpan.FromSeconds(60)));
    }

    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement;

    public void Dispose() { try { File.Delete(_dbPath); } catch { } }
}
