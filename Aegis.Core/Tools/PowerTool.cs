using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Aegis.Core.Confirm;

namespace Aegis.Core.Tools;

/// <summary>
/// Power actions. The destructive set (sleep/restart/shutdown/hibernate) ALWAYS routes
/// through the confirmation gate â€” desktop card AND remote tap, even when delayed. The
/// ONLY ungated actions are lock and cancel, which are genuinely non-destructive
/// (reversible / shutdown-aborting). The classification is single-sourced below and
/// guarded by tests so a new variant can't silently skip the gate.
/// </summary>
public sealed class PowerTool(ConfirmationGate gate) : ITool
{
    // Single source of truth for the gate boundary. Tests freeze these.
    internal static readonly string[] DestructiveActions = ["sleep", "restart", "shutdown", "hibernate"];
    internal static readonly string[] SafeActions = ["lock", "cancel"];

    internal static bool IsDestructive(string action) => DestructiveActions.Contains(action);

    private CancellationTokenSource? _pendingTimer; // delayed sleep/hibernate (cancelable)

    public string Name => "power_action";
    public string Description =>
        "Control the PC's power state: lock, sleep, restart, shutdown, hibernate, or cancel a pending one. " +
        "delay_seconds schedules it for later (e.g. 20 = 'in 20 seconds', 300 = 'in 5 minutes'); 0 = now. " +
        "A delayed action can be aborted with action 'cancel'. Lock is safe; sleep/restart/shutdown/hibernate " +
        "ask for confirmation first (even when delayed).";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new { type = "string", @enum = DestructiveActions.Concat(SafeActions).ToArray() },
            delay_seconds = new { type = "integer", description = "Seconds to wait before acting (0 = now)" },
        },
        required = new[] { "action" },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var action = input.GetProperty("action").GetString() ?? "";
        var delay = input.TryGetProperty("delay_seconds", out var d) ? Math.Max(0, d.GetInt32()) : 0;

        if (action == "lock") { LockWorkStation(); return "Locked."; }
        if (action == "cancel") return CancelPending();
        if (!IsDestructive(action)) return $"Unknown power action '{action}'.";

        var when = delay > 0 ? $" in {Humanize(delay)}" : "";

        // Gate every destructive power action â€” desktop card or remote confirm tap.
        var (approved, message, token) = await gate.RequireAsync(new ActionPayload(
            Kind: "power_action",
            Title: $"{char.ToUpperInvariant(action[0]) + action[1..]} the PC{when}",
            Fields: delay > 0
                ? [new ActionField("Action", action), new ActionField("When", $"in {Humanize(delay)}")]
                : [new ActionField("Action", action)],
            Body: null));
        if (!approved) return message;

        // shutdown/restart take a native cancelable countdown via /t. sleep/hibernate
        // have no native delay, so we schedule them here with a cancelable timer.
        if (delay > 0 && action is "sleep" or "hibernate")
            ScheduleDelayed(action, delay, token!);
        else
            DestructiveActions_Power(token!, action, delay);

        var verb = action switch
        {
            "sleep" => "Sleeping",
            "hibernate" => "Hibernating",
            "restart" => "Restarting",
            _ => "Shutting down",
        };
        return delay > 0 ? $"{verb}{when}. Say \"cancel\" to stop it." : $"{verb}.";
    }

    private void ScheduleDelayed(string action, int delaySeconds, ApprovalToken token)
    {
        _pendingTimer?.Cancel();
        var cts = new CancellationTokenSource();
        _pendingTimer = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delaySeconds * 1000, cts.Token);
                DestructiveActions_Power(token, action, 0); // reuse the approval â€” it was confirmed
            }
            catch (OperationCanceledException) { /* cancelled */ }
        });
    }

    private string CancelPending()
    {
        var cancelledTimer = _pendingTimer is { IsCancellationRequested: false };
        _pendingTimer?.Cancel();
        _pendingTimer = null;

        // /a aborts a pending OS-scheduled shutdown/restart (errors if none).
        var abortedOs = false;
        try
        {
            using var p = Process.Start(new ProcessStartInfo("shutdown.exe", "/a")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true });
            p!.WaitForExit(3000);
            abortedOs = p.ExitCode == 0;
        }
        catch { /* nothing scheduled */ }

        return cancelledTimer || abortedOs ? "Cancelled the pending power action." : "Nothing was scheduled to cancel.";
    }

    // Thin wrapper so the call site reads clearly; the gate token is mandatory.
    private static void DestructiveActions_Power(ApprovalToken token, string action, int delay) =>
        Confirm.DestructiveActions.Power(token, action, delay);

    private static string Humanize(int seconds) => seconds switch
    {
        < 60 => $"{seconds} second{(seconds == 1 ? "" : "s")}",
        < 3600 => $"{seconds / 60} minute{(seconds / 60 == 1 ? "" : "s")}",
        _ => $"{seconds / 3600} hour{(seconds / 3600 == 1 ? "" : "s")}",
    };

    [DllImport("user32.dll")] private static extern bool LockWorkStation();
}

