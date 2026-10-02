using Aegis.Core.Confirm;
using Aegis.Core.Tools;

namespace Aegis.Core.Updates;

/// <summary>
/// The pure logic behind Marvin's "watch for updates" feature: check what's upgradable (winget apps + a
/// best-effort Windows-update count), produce a stable SIGNATURE of the current set so the app can notify once
/// per distinct set instead of nagging, and apply approved app updates. No timers, no UI, no phone push here —
/// the App layer drives cadence + notification (see UpdateWatcher). Games are already excluded by winget.
/// </summary>
public sealed class UpdateWatch(WingetUpdates winget)
{
    public sealed record Report(IReadOnlyList<WingetUpdates.Update> Apps, int WindowsUpdates)
    {
        public bool Any => Apps.Count > 0 || WindowsUpdates > 0;

        /// <summary>Stable fingerprint of this update set — the app ids + their available versions, plus the
        /// Windows-update count — so a set that hasn't changed doesn't re-notify. Order-independent.</summary>
        public string Signature =>
            string.Join("|", Apps.Select(a => $"{a.Id}@{a.Available}").OrderBy(s => s, StringComparer.Ordinal))
            + $"|win:{WindowsUpdates}";
    }

    /// <summary>Check winget apps and (best-effort) the Windows-update count.</summary>
    public async Task<Report> CheckAsync(CancellationToken ct = default)
    {
        IReadOnlyList<WingetUpdates.Update> apps;
        try { apps = await winget.CheckAsync(ct); }
        catch { apps = []; } // winget hiccup shouldn't kill the watcher; try again next cycle
        var win = await WindowsUpdateCheck.CountPendingAsync(ct);
        return new Report(apps, win);
    }

    /// <summary>Apply every app update in the list (approved by the user in Marvin's own UI). Reports what
    /// updated and what didn't — a running app that won't upgrade in place is just listed, never force-closed.</summary>
    public async Task<string> ApplyAllAsync(ApprovalToken approval, IReadOnlyList<WingetUpdates.Update> apps, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(approval);
        if (apps.Count == 0) return "No app updates to apply.";

        var updated = new List<string>();
        var failed = new List<string>();
        foreach (var u in apps)
        {
            ct.ThrowIfCancellationRequested();
            try { await winget.ApplyAsync(approval, u.Id, ct); updated.Add(u.Name); }
            catch { failed.Add(u.Name); }
        }

        var msg = updated.Count > 0 ? $"Updated {string.Join(", ", updated)}." : "No app updates were applied.";
        if (failed.Count > 0)
            msg += $" Couldn't update {string.Join(", ", failed)} — they may have been running; close them and I'll retry.";
        return msg;
    }
}
