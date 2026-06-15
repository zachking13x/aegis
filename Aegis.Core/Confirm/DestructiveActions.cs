using System.Diagnostics;

namespace Aegis.Core.Confirm;

/// <summary>
/// The ONLY place destructive OS primitives (power-off, kill) are allowed to live.
/// Every method requires an <see cref="ApprovalToken"/> — which only the gate mints —
/// so a destructive action cannot be invoked without first passing confirmation. This
/// is the structural defense against the missing-wiring bug recurring: no token, no
/// compile. DestructiveActionsGuardTests fails loudly if a method here drops the token,
/// or if a raw destructive syscall is reintroduced anywhere else.
/// </summary>
public static class DestructiveActions
{
    public static void Power(ApprovalToken approval, string action, int delaySeconds = 0)
    {
        ArgumentNullException.ThrowIfNull(approval); // belt-and-suspenders; the type system already forbids null-free bypass
        var delay = Math.Clamp(delaySeconds, 0, 86_400); // up to 24h

        switch (action)
        {
            // sleep/hibernate have no native countdown — the caller schedules any delay
            // (and owns cancellation); here they are immediate.
            case "sleep":
                Suspend();
                break;
            case "hibernate":
                Process.Start(new ProcessStartInfo("shutdown.exe", "/h") { UseShellExecute = true });
                break;
            case "restart":
                // shutdown.exe /t gives a cancelable countdown (abort with /a).
                Process.Start(new ProcessStartInfo("shutdown.exe", $"/r /t {delay}") { UseShellExecute = true });
                break;
            case "shutdown":
                Process.Start(new ProcessStartInfo("shutdown.exe", $"/s /t {delay}") { UseShellExecute = true });
                break;
            default:
                throw new ArgumentException($"Unknown power action '{action}'.", nameof(action));
        }
    }

    private static void Suspend() =>
        Process.Start(new ProcessStartInfo("rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0")
        { UseShellExecute = true });

    public static int ForceKill(ApprovalToken approval, IEnumerable<int> pids)
    {
        ArgumentNullException.ThrowIfNull(approval);
        var killed = 0;
        foreach (var pid in pids)
        {
            try { using var p = Process.GetProcessById(pid); p.Kill(entireProcessTree: true); killed++; }
            catch { /* already gone */ }
        }
        return killed;
    }
}
