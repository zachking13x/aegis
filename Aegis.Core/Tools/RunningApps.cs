using System.Diagnostics;

namespace Aegis.Core.Tools;

/// <summary>
/// TASK-20: the set of closeable apps = processes with a visible top-level window.
/// You close what's OPEN (this set), not what's installed. Hard blocklist in code
/// (not prompt) protects the shell, critical processes, and Marvin itself.
/// </summary>
public static class RunningApps
{
    public sealed record App(int Pid, string ProcessName, string Title);

    // Lowercased process names that must never be closed. The visible-window filter
    // already hides most system processes; these are the ones that can surface.
    private static readonly HashSet<string> Blocklist = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "aegis", "dwm", "csrss", "winlogon", "wininit",
        "services", "lsass", "smss", "fontdrvhost", "sihost", "ctfmon",
    };

    public static bool IsBlocked(string processName) => Blocklist.Contains(processName);

    public static IReadOnlyList<App> List()
    {
        var self = Environment.ProcessId;
        var apps = new List<App>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == self) continue;
                if (p.MainWindowHandle == 0) continue;
                var title = p.MainWindowTitle;
                if (string.IsNullOrWhiteSpace(title)) continue;
                apps.Add(new App(p.Id, p.ProcessName, title));
            }
            catch { /* process exited mid-enumeration */ }
            finally { p.Dispose(); }
        }
        return apps;
    }

    /// <summary>Resolve a spoken name to the matching running processes (may be several).</summary>
    public static (string? Name, List<int> Pids) Resolve(string query)
    {
        var apps = List();
        // Spoken name → process name for apps whose exe doesn't match ("edge" is msedge, and Edge's titles say
        // "Microsoft​ Edge" with a zero-width space). Live 2026-10-30: "close it" after a search → "couldn't find Edge".
        if (LaunchAppTool.Aliases.TryGetValue(query.Trim(), out var exe) && !exe.Contains('\\') && !exe.Contains(':')
            && apps.Any(a => a.ProcessName.Equals(exe, StringComparison.OrdinalIgnoreCase)))
            query = exe;
        else if (query.Trim() is "browser" or "the browser" or "my browser" && DefaultBrowser.ProcessName() is { } b)
            query = b;
        // Match by process name OR window title via the shared fuzzy scorer.
        var names = apps.Select(a => a.ProcessName)
            .Concat(apps.Select(a => a.Title))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var result = FuzzyMatcher.Resolve(query, names);
        if (result.Winner is null) return (null, []);

        var hit = result.Winner.Name;
        var pids = apps
            .Where(a => string.Equals(a.ProcessName, hit, StringComparison.OrdinalIgnoreCase)
                     || string.Equals(a.Title, hit, StringComparison.OrdinalIgnoreCase))
            .Select(a => a.Pid)
            .Distinct()
            .ToList();
        return (hit, pids);
    }
}
