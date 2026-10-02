using System.IO;

namespace Aegis.Core.Dev;

/// <summary>
/// The ONLY repos Marvin's dev/coding tools may act on — a fixed allowlist, never arbitrary paths. Running a
/// build or test executes code, so it is confined to these known projects; the coding agent cannot be aimed
/// at some downloaded folder. Single source of truth shared by DevTool and CodeTool.
/// </summary>
public static class DevProjects
{
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["aegis"] = @"C:\Users\Zachk\source\repos\Aegis",
        ["cat"] = @"C:\Users\Zachk\source\repos\CleanAimTracker",
        ["clean aim tracker"] = @"C:\Users\Zachk\source\repos\CleanAimTracker",
        ["cleanaimtracker"] = @"C:\Users\Zachk\source\repos\CleanAimTracker",
        ["focuslens"] = @"C:\Users\Zachk\source\repos\FocusLens",
        ["focus lens"] = @"C:\Users\Zachk\source\repos\FocusLens",
    };

    /// <summary>The canonical, distinct project names for error messages ("aegis, cat, focuslens").</summary>
    public static string Names => "aegis, cat, focuslens";

    /// <summary>Resolve a spoken project name to its repo directory, or null if not a known repo.</summary>
    public static string? Resolve(string? name) =>
        name is not null && All.TryGetValue(name.Trim(), out var dir) ? dir : null;

    /// <summary>True if <paramref name="path"/> lies inside one of the known repos (so a scoped write/edit
    /// that names a full path can still be confined to allowlisted code).</summary>
    public static bool ContainsPath(string path, out string repoDir)
    {
        repoDir = "";
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch { return false; }
        foreach (var dir in All.Values.Distinct())
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
            if (full.Equals(root, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                repoDir = root;
                return true;
            }
        }
        return false;
    }
}
