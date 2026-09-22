using System.Text.Json;
using Aegis.Core.Tools;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// The bedtime auto-sleep: a cancellable countdown that calls the (App-provided) sleep only if it isn't
/// cancelled first — so "cancel" during the window keeps the PC awake. goodnight_sleep starts it and returns
/// the spoken countdown.
/// </summary>
public class BedtimeSleepTests
{
    [Fact]
    public void Cancel_before_the_countdown_elapses_prevents_sleep()
    {
        var slept = false;
        var b = new BedtimeSleep(() => { slept = true; return Task.CompletedTask; });
        b.Start(3);
        Assert.True(b.Pending);
        Assert.True(b.Cancel());          // was pending
        Assert.False(b.Pending);
        Thread.Sleep(200);                // well under the 3s countdown
        Assert.False(slept);              // never slept
    }

    [Fact]
    public async Task Countdown_elapsing_triggers_the_sleep()
    {
        var done = new TaskCompletionSource();
        var b = new BedtimeSleep(() => { done.TrySetResult(); return Task.CompletedTask; });
        b.Start(3);                        // min clamp is 3s
        await done.Task.WaitAsync(TimeSpan.FromSeconds(6)); // throws if it never fired
        Assert.False(b.Pending);           // cleared itself after firing
    }

    [Fact]
    public void Cancel_with_nothing_pending_returns_false()
    {
        var b = new BedtimeSleep(() => Task.CompletedTask);
        Assert.False(b.Cancel());
    }

    [Fact]
    public async Task Goodnight_tool_starts_the_countdown_and_speaks_it()
    {
        var b = new BedtimeSleep(() => Task.CompletedTask);
        var reply = await new GoodnightTool(b).ExecuteAsync(JsonSerializer.SerializeToElement(new { seconds = 15 }));
        Assert.True(b.Pending);
        Assert.Contains("cancel", reply, StringComparison.OrdinalIgnoreCase);
        b.Cancel();
    }
}
