using System.Diagnostics;
using System.Text.Json;
using Aegis.Core.Confirm;

namespace Aegis.Core.Tools;

/// <summary>
/// TASK-20: close apps. Graceful = CloseMainWindow (lets the app show its
/// save-changes prompt) and NEVER escalates; force = Kill(entireProcessTree), which
/// ALWAYS routes through the confirmation gate (desktop card + remote tap) — it can't
/// fire on the model's discretion. Blocklist is enforced in code.
/// </summary>
public sealed class CloseAppTool(ConfirmationGate gate) : ITool
{
    private static readonly string[] CloseAllNames = ["everything", "all", "all windows", "all apps"];

    public string Name => "close_app";
    public string Description =>
        "Close a running app by name (match what's OPEN, per the open-window list in context). " +
        "mode 'graceful' (default) clicks the X so unsaved-changes prompts still appear — it NEVER " +
        "force-kills and never escalates on its own. mode 'force' kills the process tree and you must " +
        "NEVER use it unless the user explicitly said 'force' or 'kill'. Use 'everything' as the name to " +
        "close all non-critical windows (graceful only). explorer and Marvin itself cannot be closed.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            name = new { type = "string", description = "App/window name, or 'everything'" },
            mode = new { type = "string", @enum = new[] { "graceful", "force" } },
        },
        required = new[] { "name" },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var name = (input.GetProperty("name").GetString() ?? "").Trim();
        var force = input.TryGetProperty("mode", out var m) && m.GetString() == "force";

        // "Close everything" is graceful-only (each app gets its own save prompt) — ungated.
        if (CloseAllNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            return await CloseEverythingAsync();

        // Force = Kill without saving = destructive. Gate it (desktop card / remote tap)
        // BEFORE doing anything — never on the model's say-so alone.
        ApprovalToken? approval = null;
        if (force)
        {
            var (approved, message, token) = await gate.RequireAsync(new ActionPayload(
                Kind: "force_close",
                Title: $"Force-close {name} (kills it without saving)",
                Fields: [new ActionField("App", name)],
                Body: null));
            if (!approved) return message;
            approval = token;
        }

        var (resolved, pids) = RunningApps.Resolve(name);
        if (resolved is null || pids.Count == 0)
            return $"Nothing called '{name}' is open.";
        if (RunningApps.IsBlocked(resolved))
            return $"I won't close {resolved} — it's protected (shell/system/Marvin itself).";

        return force ? ForceClose(resolved, pids, approval!) : await GracefulCloseAsync(resolved, pids);
    }

    private static async Task<string> GracefulCloseAsync(string name, List<int> pids)
    {
        foreach (var pid in pids) TryCloseMainWindow(pid);

        // Wait up to 3s, then report honestly — do NOT escalate to force.
        var survivors = await WaitForExitAsync(pids, TimeSpan.FromSeconds(3));
        if (survivors == 0) return $"Closed {name}.";
        return $"{name} is still open — likely an unsaved-changes prompt waiting for you. " +
               "Say \"force close\" if you want me to kill it without saving.";
    }

    private static string ForceClose(string name, List<int> pids, ApprovalToken approval)
    {
        DestructiveActions.ForceKill(approval, pids); // requires the gate's token — can't run ungated
        return $"Force-closed {name}.";
    }

    private static async Task<string> CloseEverythingAsync()
    {
        var apps = RunningApps.List().Where(a => !RunningApps.IsBlocked(a.ProcessName)).ToList();
        foreach (var app in apps) TryCloseMainWindow(app.Pid);

        await WaitForExitAsync(apps.Select(a => a.Pid).ToList(), TimeSpan.FromSeconds(3));
        var survivors = RunningApps.List()
            .Where(a => !RunningApps.IsBlocked(a.ProcessName) && apps.Any(x => x.Pid == a.Pid))
            .Select(a => a.ProcessName).Distinct().ToList();
        return survivors.Count == 0
            ? $"Closed {apps.Count} window(s)."
            : $"Closed what I could — still open (probably unsaved work): {string.Join(", ", survivors)}.";
    }

    private static void TryCloseMainWindow(int pid)
    {
        try { using var p = Process.GetProcessById(pid); p.CloseMainWindow(); }
        catch { /* gone */ }
    }

    private static async Task<int> WaitForExitAsync(List<int> pids, TimeSpan timeout)
    {
        var deadline = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(deadline) < timeout)
        {
            if (CountAlive(pids) == 0) return 0;
            await Task.Delay(150);
        }
        return CountAlive(pids);
    }

    // "Still open" = its window is still up. Edge (startup boost) and others keep the process alive with no window
    // after a clean close — counting the process said "still open, unsaved changes?" when it had closed (live 2026-10-30).
    private static int CountAlive(List<int> pids)
    {
        var alive = 0;
        foreach (var pid in pids)
        {
            try { using var p = Process.GetProcessById(pid); p.Refresh(); if (!p.HasExited && p.MainWindowHandle != 0) alive++; }
            catch { /* exited */ }
        }
        return alive;
    }
}

/// <summary>
/// TASK-20: graceful close -> wait for exit (10s cap) -> relaunch via the launch_app
/// resolution chain. If the close stalls it reports; it NEVER force-kills as part of
/// a restart.
/// </summary>
public sealed class RestartAppTool(AppResolver resolver) : ITool
{
    public string Name => "restart_app";
    public string Description =>
        "Restart a running app: gracefully close it, wait for it to exit, then launch it again. " +
        "Never force-kills. If the app won't close (unsaved work), it reports instead of forcing.";
    public object InputSchema => new
    {
        type = "object",
        properties = new { name = new { type = "string", description = "App name to restart" } },
        required = new[] { "name" },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var name = (input.GetProperty("name").GetString() ?? "").Trim();
        var (resolved, pids) = RunningApps.Resolve(name);
        if (resolved is null || pids.Count == 0)
            return $"{name} isn't running — nothing to restart. (Say 'open {name}' to just launch it.)";
        if (RunningApps.IsBlocked(resolved))
            return $"I won't restart {resolved} — it's protected.";

        foreach (var pid in pids)
        {
            try { using var p = Process.GetProcessById(pid); p.CloseMainWindow(); } catch { }
        }

        var deadline = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(deadline) < TimeSpan.FromSeconds(10))
        {
            if (!AnyAlive(pids)) break;
            await Task.Delay(200);
        }
        if (AnyAlive(pids))
            return $"{resolved} didn't close (probably unsaved work) — I left it alone rather than forcing. Restart aborted.";

        var (launched, message, _) = resolver.Launch(resolved);
        return launched ? $"Restarted {resolved}." : $"Closed {resolved} but couldn't relaunch it: {message}";
    }

    private static bool AnyAlive(List<int> pids)
    {
        foreach (var pid in pids)
        {
            try { using var p = Process.GetProcessById(pid); if (!p.HasExited) return true; }
            catch { }
        }
        return false;
    }
}
