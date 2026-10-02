using System.IO;

namespace Aegis.Core.Tools;

/// <summary>
/// SEC4 deny-by-default boundary for the file tools. Marvin may READ broadly (reads don't destroy),
/// but WRITES/DELETES are blocked in system-critical locations, Marvin's own data/secrets, and
/// other apps' data stores (e.g. FocusLens) — even with approval, so approval-fatigue can never
/// corrupt the OS or Marvin's credentials. The secret store can't even be READ through these tools.
/// </summary>
public static class PathGuard
{
    private static readonly string[] WriteProtected = BuildProtected();

    private static string[] BuildProtected()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            AegisPaths.DataDir,                          // Marvin's own data + secrets
            Path.Combine(local, "Aegis"),
            Path.Combine(local, "FocusLens"),            // another app's store — read-only boundary
        };
        return roots.Where(r => !string.IsNullOrEmpty(r)).Select(Norm).Distinct().ToArray();
    }

    /// <summary>May a file tool WRITE/DELETE/MOVE here? False for protected locations.</summary>
    public static bool CanWrite(string path, out string reason)
    {
        var full = Norm(path);
        foreach (var p in WriteProtected)
            if (full == p || full.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                reason = $"'{path}' is in a protected location (system files, Marvin's own data, or another app's " +
                         "store). I won't write or delete there, even with approval.";
                return false;
            }
        reason = "";
        return true;
    }

    /// <summary>May a file tool READ here? Everything except Marvin's encrypted secret store.</summary>
    public static bool CanRead(string path, out string reason)
    {
        var full = Norm(path);
        var secrets = Norm(Path.Combine(AegisPaths.DataDir, "secrets.dat"));
        if (full.Equals(secrets, StringComparison.OrdinalIgnoreCase))
        {
            reason = "That's Marvin's encrypted secret store — off-limits.";
            return false;
        }
        reason = "";
        return true;
    }

    private static string Norm(string p)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)); }
        catch { return p; }
    }
}
