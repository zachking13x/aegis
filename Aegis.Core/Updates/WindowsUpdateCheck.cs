namespace Aegis.Core.Updates;

/// <summary>
/// Best-effort count of pending WINDOWS (OS) updates via the Windows Update Agent COM API. Searching needs no
/// admin; installing OS updates does (and can force a reboot), so Marvin never applies these itself — it just
/// reports the count and hands off to the Windows Update settings page. Heavily guarded: an online WU scan can
/// be slow or fail (service disabled, metered, COM error), so it runs off-thread with a timeout and any problem
/// returns 0 — the app-update flow never blocks on it.
/// </summary>
public static class WindowsUpdateCheck
{
    public static async Task<int> CountPendingAsync(CancellationToken ct = default)
    {
        try
        {
            return await Task.Run(() =>
            {
                var t = Type.GetTypeFromProgID("Microsoft.Update.Session");
                if (t is null) return 0;
                dynamic session = Activator.CreateInstance(t)!;
                dynamic searcher = session.CreateUpdateSearcher();
                searcher.Online = true;
                dynamic result = searcher.Search("IsInstalled=0 and IsHidden=0");
                return (int)result.Updates.Count;
            }, ct).WaitAsync(TimeSpan.FromSeconds(90), ct);
        }
        catch { return 0; } // WU off/metered/slow/COM error → treat as "none found", never throw
    }
}
