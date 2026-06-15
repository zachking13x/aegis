using System.Text.Json;
using Aegis.Core;
using Aegis.Core.Confirm;
using Aegis.Core.Memory;
using Aegis.Core.Tools;

namespace Aegis.Tests;

/// <summary>
/// Power actions ALWAYS route through the confirmation gate now — desktop AND remote.
/// We only ever drive the refusal/cancel path; actually executing would shut down the
/// test machine.
/// </summary>
public class PowerToolTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aegis-pt-{Guid.NewGuid():N}.db");
    private readonly MemoryStore _memory;

    public PowerToolTests() => _memory = new MemoryStore(_dbPath);

    private static JsonElement Input(string action) => JsonSerializer.SerializeToElement(new { action });

    [Fact]
    public async Task Remote_destructive_action_refuses_without_confirm()
    {
        var tool = new PowerTool(new ConfirmationGate(_memory));
        using (RemoteGuard.Begin(confirmed: false))
        {
            var result = await tool.ExecuteAsync(Input("shutdown"));
            Assert.StartsWith("CONFIRM_REQUIRED", result);
            Assert.NotNull(RemoteGuard.Current!.PendingPayload); // full payload surfaced for the web UI
        }
    }

    [Fact]
    public async Task Desktop_destructive_action_is_gated_too_and_a_cancel_blocks_it()
    {
        // The category fix: on the DESKTOP (no RemoteGuard) the gate still runs. A
        // cancelled card must block the shutdown — this is the hole that existed before.
        var cardShown = false;
        var gate = new ConfirmationGate(_memory, (p, _) =>
        {
            cardShown = true;
            return Task.FromResult(new ConfirmOutcome(ConfirmDecision.Cancelled, p));
        });
        var tool = new PowerTool(gate);

        var result = await tool.ExecuteAsync(Input("shutdown")); // not remote — desktop path
        Assert.True(cardShown);                  // the card was actually shown
        Assert.Contains("Cancelled", result);    // and the PC was NOT shut down
    }

    [Fact]
    public async Task Delayed_shutdown_is_still_gated_and_shows_the_delay()
    {
        ActionPayload? shown = null;
        var gate = new ConfirmationGate(_memory, (p, _) =>
        { shown = p; return Task.FromResult(new ConfirmOutcome(ConfirmDecision.Cancelled, p)); });

        var input = JsonSerializer.SerializeToElement(new { action = "shutdown", delay_seconds = 20 });
        var result = await new PowerTool(gate).ExecuteAsync(input);

        Assert.NotNull(shown);
        Assert.Contains("20 second", shown!.Title);  // delay surfaced in the approval payload
        Assert.Contains("Cancelled", result);        // and a delayed shutdown is STILL gated
    }

    [Theory] // TASK-S1: every destructive variant — not just shutdown — must be gated
    [InlineData("sleep")]
    [InlineData("restart")]
    [InlineData("shutdown")]
    [InlineData("hibernate")]
    public async Task Every_destructive_power_variant_routes_through_the_gate(string action)
    {
        // Cancelling gate ⇒ the action is blocked, never executed (safe to run all four).
        var gate = new ConfirmationGate(_memory,
            (p, _) => Task.FromResult(new ConfirmOutcome(ConfirmDecision.Cancelled, p)));
        var result = await new PowerTool(gate).ExecuteAsync(
            JsonSerializer.SerializeToElement(new { action }));
        Assert.Contains("Cancelled", result);
    }

    [Fact]
    public void The_ungated_power_allowlist_is_frozen()
    {
        // The widened structural assertion: if this fails, someone added an ungated power
        // variant. It must be genuinely non-destructive (reversible / shutdown-aborting) —
        // otherwise classify it destructive so it routes through the gate.
        Assert.Equal(new[] { "lock", "cancel" }, PowerTool.SafeActions);
        Assert.All(PowerTool.DestructiveActions, a => Assert.True(PowerTool.IsDestructive(a)));
        Assert.All(PowerTool.SafeActions, a => Assert.False(PowerTool.IsDestructive(a)));
    }

    [Fact]
    public async Task Cancel_is_not_gated()
    {
        // 'cancel' aborts a pending shutdown — non-destructive, must not prompt the gate.
        // (Runs `shutdown /a`; harmless on a test host with nothing scheduled.)
        var prompted = false;
        var gate = new ConfirmationGate(_memory, (p, _) =>
        { prompted = true; return Task.FromResult(new ConfirmOutcome(ConfirmDecision.Cancelled, p)); });

        await new PowerTool(gate).ExecuteAsync(JsonSerializer.SerializeToElement(new { action = "cancel" }));
        Assert.False(prompted);
    }

    public void Dispose()
    {
        _memory.Dispose();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }
}
