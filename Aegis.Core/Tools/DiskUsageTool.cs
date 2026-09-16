using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Aegis.Core.Tools;

/// <summary>
/// "What's taking up my disk space?" — where get_system_stats reports the % free, this reports WHAT is using
/// it: each fixed drive's used/free, then the largest folders under the user's profile (Downloads, Videos,
/// AppData caches, …). Read-only. Bounded by a time budget and skips locked/unauthorized folders + reparse
/// points, so it never hangs on a huge tree or loops through a junction.
/// </summary>
public sealed class DiskUsageTool : ITool
{
    public string Name => "disk_usage";

    public string Description =>
        "Explain WHAT is taking up disk space, not just the percentage free: each drive's used/free, then the " +
        "largest folders under the user's profile. Use for 'what's eating my disk', 'what's taking up so much " +
        "space', 'why is my drive full', 'break down my disk usage'.";

    public object InputSchema => new { type = "object", properties = new { } };

    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(25);
    private const int TopN = 8;

    public Task<string> ExecuteAsync(JsonElement input) => Task.Run(Report);

    private static string Report()
    {
        var sb = new StringBuilder();

        // 1) Drive-level: used / free on each fixed drive.
        foreach (var d in DriveInfo.GetDrives())
        {
            if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
            try
            {
                long total = d.TotalSize, free = d.AvailableFreeSpace, used = total - free;
                sb.AppendLine($"{d.Name} — {Size(used)} used of {Size(total)} ({Pct(used, total)} full), {Size(free)} free.");
            }
            catch { /* a drive that reports ready but throws on size — skip it */ }
        }

        // 2) Biggest folders under the user profile — the actionable answer (Downloads, Videos, caches).
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var sw = Stopwatch.StartNew();
        var candidates = new List<string>();
        try { candidates.AddRange(Directory.EnumerateDirectories(home)); } catch { /* profile unreadable */ }

        var sized = candidates.AsParallel().WithDegreeOfParallelism(4)
            .Select(dir => (Dir: dir, Size: DirSize(dir, sw)))
            .Where(x => x.Size > 0)
            .OrderByDescending(x => x.Size)
            .Take(TopN)
            .ToList();

        if (sized.Count > 0)
        {
            sb.AppendLine($"Biggest folders in {home}:");
            foreach (var (dir, size) in sized)
                sb.AppendLine($"  • {Path.GetFileName(dir)} — {Size(size)}");
        }
        if (sw.Elapsed >= Budget)
            sb.AppendLine("(Stopped measuring early — some folders are very large, so these sizes are a floor.)");

        var result = sb.ToString().TrimEnd();
        return result.Length > 0 ? result : "Couldn't read disk usage — no fixed drives reported.";
    }

    // Recursive size with a stack (no AllDirectories throw-on-first-denied), skipping unauthorized/locked
    // folders and reparse points (symlinks/junctions) to avoid cycles + double counting. Honors the budget.
    private static long DirSize(string root, Stopwatch sw)
    {
        long total = 0;
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            if (sw.Elapsed > Budget) break;
            var dir = stack.Pop();
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    try { total += new FileInfo(f).Length; } catch { /* locked/gone — skip */ }
                }
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    try { if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                    stack.Push(sub);
                }
            }
            catch { /* unauthorized/locked directory — skip its subtree */ }
        }
        return total;
    }

    internal static string Size(long bytes)
    {
        double gb = bytes / 1024d / 1024 / 1024;
        return gb >= 1 ? $"{gb:0.0} GB" : $"{bytes / 1024d / 1024:0} MB";
    }

    internal static string Pct(long a, long b) => b > 0 ? $"{100.0 * a / b:0}%" : "n/a";
}
