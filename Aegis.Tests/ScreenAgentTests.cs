using System.Text.Json;
using Aegis.Core;
using Aegis.Core.Confirm;
using Aegis.Core.Memory;
using Aegis.Core.Screen;
using Aegis.Core.Tools;
using Xunit;

#pragma warning disable xUnit1031

namespace Aegis.Tests;

/// <summary>
/// Step 4 session mechanics: the ScreenSession's step budget/end, and start_screen_task's gating — including
/// the safety fix that a remote task-approval tap is CONSUMED so it can't blanket-approve the turn's
/// irreversible sub-actions.
/// </summary>
public class ScreenAgentTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"aegis-sa-{Guid.NewGuid():N}.db");
    private readonly MemoryStore _memory;

    public ScreenAgentTests() => _memory = new MemoryStore(_db);

    private static JsonElement In(object o) => JsonSerializer.SerializeToElement(o);
    private ConfirmationGate Approving => new(_memory, (p, _) => Task.FromResult(new ConfirmOutcome(ConfirmDecision.Approved, p)));
    private ConfirmationGate Cancelling => new(_memory, (p, _) => Task.FromResult(new ConfirmOutcome(ConfirmDecision.Cancelled, p)));

    [Fact]
    public void Session_consumes_steps_and_ends_when_the_budget_is_spent()
    {
        var s = new ScreenSession();
        s.Begin("do a thing", 2);
        Assert.True(s.IsLive);
        Assert.True(s.TryConsumeStep("step 1"));
        Assert.True(s.TryConsumeStep("step 2"));
        Assert.False(s.TryConsumeStep("step 3"));   // budget spent
        Assert.False(s.IsLive);
        Assert.False(s.IsActive);
    }

    [Fact]
    public void Ended_session_is_not_live()
    {
        var s = new ScreenSession();
        s.Begin("x", 5);
        s.End();
        Assert.False(s.IsLive);
        Assert.False(s.TryConsumeStep("nope"));
    }

    [Fact]
    public async Task Start_task_needs_a_goal()
    {
        var s = new ScreenSession();
        var reply = await new StartScreenTaskTool(s, Approving).ExecuteAsync(In(new { goal = "" }));
        Assert.Contains("goal", reply, StringComparison.OrdinalIgnoreCase);
        Assert.False(s.IsActive);
    }

    [Fact]
    public async Task Start_task_cancelled_does_not_open_a_session()
    {
        var s = new ScreenSession();
        var reply = await new StartScreenTaskTool(s, Cancelling).ExecuteAsync(In(new { goal = "fill the form" }));
        Assert.False(s.IsActive);
        Assert.Contains("Cancelled", reply, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Start_task_approved_opens_a_bounded_session()
    {
        var s = new ScreenSession();
        var reply = await new StartScreenTaskTool(s, Approving).ExecuteAsync(In(new { goal = "fill the form", max_steps = 5 }));
        Assert.True(s.IsLive);
        Assert.Equal("fill the form", s.Goal);
        Assert.Equal(5, s.StepsRemaining);
        Assert.Contains("approved", reply, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("look_at_screen", reply); // the result orders the model to CONTINUE driving the task
    }

    [Fact]
    public async Task Remote_task_approval_is_consumed_so_it_cannot_blanket_approve_sub_actions()
    {
        var s = new ScreenSession();
        using (RemoteGuard.Begin(confirmed: true))   // Zach tapped confirm for the TASK
        {
            await new StartScreenTaskTool(s, Approving).ExecuteAsync(In(new { goal = "sign up" }));
            // The tap approved the task, then was spent — so a later irreversible sub-action this turn
            // still sees an unconfirmed remote context and must ask again.
            Assert.False(RemoteGuard.Current!.Confirmed);
        }
        Assert.True(s.IsActive);
    }

    public void Dispose()
    {
        _memory.Dispose();
        try { File.Delete(_db); } catch { }
    }
}
