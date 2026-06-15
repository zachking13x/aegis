using System.Text.Json;
using Aegis.Core.Confirm;

namespace Aegis.Core.Tools;

/// <summary>TASK-39: read-only check. Safe locally and remotely.</summary>
public sealed class CheckUpdatesTool(WingetUpdates winget) : ITool
{
    public string Name => "check_updates";
    public string Description =>
        "List desktop apps with available updates (via winget). Games are excluded on purpose. " +
        "Read-only — this never installs anything. Report the list and ask before applying.";
    public object InputSchema => new { type = "object", properties = new { } };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        try
        {
            var updates = await winget.CheckAsync();
            if (updates.Count == 0) return "Everything winget tracks is up to date (games excluded).";
            var lines = updates.Select(u => $"{u.Name} ({u.Id}): {u.Current} → {u.Available}");
            return $"{updates.Count} update(s) available:\n" + string.Join("\n", lines)
                   + "\nSay which to apply, or 'apply all'. Nothing installs without your yes.";
        }
        catch (Exception ex)
        {
            return $"Couldn't check updates: {ex.Message}";
        }
    }
}

/// <summary>
/// TASK-39: apply ONLY on explicit approval. Running apps that would need to close are
/// queued and asked about (never force-closed). Remote applies need the web-UI confirm,
/// and remote applies of a running app (restart-implying) are blocked entirely.
/// </summary>
public sealed class ApplyUpdateTool(WingetUpdates winget, ConfirmationGate gate) : ITool
{
    public string Name => "apply_update";
    public string Description =>
        "Install an available update the user explicitly approved. Pass the winget id (preferred) or app name, " +
        "or 'all'. Installing is gated — the user approves (desktop card / remote tap) before anything installs.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            item = new { type = "string", description = "winget id, app name, or 'all'" },
        },
        required = new[] { "item" },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var item = (input.GetProperty("item").GetString() ?? "").Trim();
        if (item.Length == 0) return "Tell me which update to apply.";

        // Gate the install BEFORE touching winget — desktop card or remote confirm tap.
        var (approved, message, token) = await gate.RequireAsync(new ActionPayload(
            Kind: "apply_update",
            Title: item.Equals("all", StringComparison.OrdinalIgnoreCase)
                ? "Install ALL available updates" : $"Install update: {item}",
            Fields: [new ActionField("Target", item)],
            Body: null));
        if (!approved) return message;

        var remote = RemoteGuard.Current;
        IReadOnlyList<WingetUpdates.Update> available;
        try { available = await winget.CheckAsync(); }
        catch (Exception ex) { return $"Couldn't read the update list: {ex.Message}"; }

        if (item.Equals("all", StringComparison.OrdinalIgnoreCase))
            return await ApplyAllAsync(available, remote is not null, token!);

        var match = available.FirstOrDefault(u =>
            u.Id.Equals(item, StringComparison.OrdinalIgnoreCase)
            || u.Name.Contains(item, StringComparison.OrdinalIgnoreCase)
            || u.Id.Contains(item, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return $"'{item}' isn't in the update list. Run a check first, then name one of those.";

        // A running app may need to close to update — never do that remotely.
        if (IsRunning(match, out _) && remote is not null)
            return $"{match.Name} is running — I won't update it remotely since it may need to close. Do it at the desk.";

        try
        {
            var result = await winget.ApplyAsync(token!, match.Id);
            return $"Updating {match.Name}…\n{result}";
        }
        catch (Exception ex)
        {
            return $"Update of {match.Name} failed: {ex.Message}";
        }
    }

    private async Task<string> ApplyAllAsync(
        IReadOnlyList<WingetUpdates.Update> available, bool remote, ApprovalToken approval)
    {
        if (available.Count == 0) return "Nothing to update.";

        var applied = new List<string>();
        var skipped = new List<string>();
        foreach (var u in available)
        {
            // Skip running apps in a bulk apply — those need an individual go-ahead.
            if (IsRunning(u, out _)) { skipped.Add(u.Name); continue; }
            try { await winget.ApplyAsync(approval, u.Id); applied.Add(u.Name); }
            catch { skipped.Add(u.Name); }
        }

        var sb = applied.Count > 0 ? $"Updated: {string.Join(", ", applied)}." : "Nothing applied.";
        if (skipped.Count > 0)
            sb += $" Skipped (running or failed — ask me to do these one at a time): {string.Join(", ", skipped)}.";
        return sb;
    }

    private static bool IsRunning(WingetUpdates.Update update, out int pid)
    {
        pid = 0;
        foreach (var app in RunningApps.List())
        {
            // Loose match: the running process name appears in the update's name/id.
            var hay = (update.Name + " " + update.Id).ToLowerInvariant();
            if (hay.Contains(app.ProcessName.ToLowerInvariant()) && app.ProcessName.Length >= 4)
            {
                pid = app.Pid;
                return true;
            }
        }
        return false;
    }
}
