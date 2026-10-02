namespace Aegis.Core;

public static class AegisPaths
{
    // Cache the resolved absolute path for the process lifetime.
    private static string? _cached;

    /// <summary>
    /// Marvin's data directory — FIXED at %USERPROFILE%\AegisData, deliberately NOT under %APPDATA%.
    ///
    /// ROOT-CAUSE FIX (2026-09-23, "data rolled back after reboot"): when Marvin is launched from inside a
    /// packaged (MSIX) host — e.g. a Claude Code session, which runs in the Claude app's package — that host
    /// REDIRECTS %APPDATA% to its own private per-package store. So %APPDATA%\Aegis resolved to a DIFFERENT
    /// physical folder depending on who launched Marvin, splitting the data into two diverging copies (the normal
    /// autostart used the real folder; a sandboxed launch used the package copy). A path OUTSIDE the AppData
    /// known-folders is never redirected, so every launch — sandboxed or not — shares the SAME real store. Split
    /// becomes impossible. (Verified: a write to this path from a packaged process is not redirected.)
    /// </summary>
    public static string DataDir => _cached ??= Resolve();

    /// <summary>The pre-2026-09 location (%APPDATA%\Aegis) — migrated away from, once, then kept as a backup.</summary>
    public static string LegacyDataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Aegis");

    /// <summary>Non-throwing probe for the startup profile-ready wait: null until %USERPROFILE% resolves.</summary>
    public static string? TryDataDir()
    {
        if (_cached is not null) return _cached;
        return ProfileRoot() is null ? null : (_cached = Resolve());
    }

    private static string Resolve()
    {
        var profile = ProfileRoot()
            ?? throw new InvalidOperationException("Cannot resolve %USERPROFILE% for the Marvin data directory.");
        var dir = Path.Combine(profile, "AegisData");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string? ProfileRoot()
    {
        foreach (var c in new[]
        {
            Environment.GetEnvironmentVariable("USERPROFILE"),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        })
            if (!string.IsNullOrWhiteSpace(c) && Path.IsPathRooted(c)) return c;
        return null;
    }

    /// <summary>One-time move-in: if the fixed dir has no data yet but the legacy %APPDATA%\Aegis does, copy the
    /// legacy folder over (legacy is left intact as a backup). Safe to call on every startup — a no-op once
    /// migrated. Best-effort; returns true only when it actually copied.</summary>
    public static bool MigrateFromLegacyIfNeeded()
    {
        try
        {
            var dst = DataDir;
            var src = LegacyDataDir;
            if (File.Exists(Path.Combine(dst, "memory.db"))) return false;   // already have data
            if (!File.Exists(Path.Combine(src, "memory.db"))) return false;  // nothing to migrate
            if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
                return false;                                                // same place (not redirected here)
            CopyDir(src, dst);
            return true;
        }
        catch { return false; } // best-effort; a fresh empty store is the safe fallback
    }

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src))
            File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), overwrite: true);
        foreach (var d in Directory.GetDirectories(src))
            CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
    }
}
