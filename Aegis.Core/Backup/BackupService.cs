using System.IO.Compression;
using System.Text.Json;

namespace Aegis.Core.Backup;

/// <summary>
/// Snapshots everything Marvin holds about you into a single portable .zip — memory, reminders, timers,
/// the diagnostics log, your settings, the conversation archive, and the schedule (all of which live in
/// SQLite/JSON under %APPDATA%\Aegis). This is the safety net: the data Marvin now carries (your schedule,
/// medicine reminders, learned facts) has no other copy, so we make one on every launch and keep the last
/// few, plus let you export a copy anywhere and restore from one.
///
/// Deliberately EXCLUDED from a backup:
///  • secrets.dat — your API/phone keys. They're DPAPI-encrypted to THIS Windows account (useless elsewhere),
///    and a backup zip is something you might move around, so keys never travel in it. Re-enter them after a
///    restore. (This keeps to Marvin's rule that nothing sensitive leaves.)
///  • models/ and piper/ — large, re-downloadable voice/wake-word models, not your data.
///
/// Restore is staged, never live: SQLite holds file locks while the app runs, so we can't overwrite a live
/// db safely. Instead a restore extracts into a "pending-restore" folder and drops a marker; the very next
/// launch applies it BEFORE any store opens (<see cref="ApplyPendingRestore"/>), then clears the staging.
/// A restore also takes a fresh safety backup of the current state first, so an unwanted restore is itself
/// reversible.
/// </summary>
public sealed class BackupService
{
    public const string ManifestEntry = "aegis-backup-manifest.json";
    private const string PendingDirName = "pending-restore";
    private const string BackupsDirName = "backups";

    // Only your data travels. Top-level .db + .json files under the data dir. secrets.dat (.dat) is
    // never matched; sub-directories (models, piper, backups, pending-restore) are never descended into.
    private static readonly string[] IncludeExtensions = { ".db", ".json" };

    private readonly string _dataDir;

    public BackupService(string? dataDir = null) => _dataDir = dataDir ?? AegisPaths.DataDir;

    public string BackupsDir
    {
        get { var d = Path.Combine(_dataDir, BackupsDirName); Directory.CreateDirectory(d); return d; }
    }

    private string PendingDir => Path.Combine(_dataDir, PendingDirName);

    public sealed record BackupResult(string Path, long Bytes, IReadOnlyList<string> Files);
    public sealed record RestoreResult(string SafetyBackupPath, IReadOnlyList<string> Files);

    /// <summary>Files that will go into a backup right now (top-level data files only).</summary>
    public IReadOnlyList<string> DataFiles()
    {
        if (!Directory.Exists(_dataDir)) return [];
        return Directory.EnumerateFiles(_dataDir, "*", SearchOption.TopDirectoryOnly)
            .Where(f => IncludeExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Write a .zip snapshot. <paramref name="destPath"/> null → an auto-named file in the backups
    /// folder. Copies each db with a shared read lock so a running store doesn't block the snapshot.</summary>
    public BackupResult Create(string? destPath = null)
    {
        var files = DataFiles();
        destPath ??= Path.Combine(BackupsDir, $"aegis-backup-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);

        var names = files.Select(Path.GetFileName).Where(n => n is not null).Select(n => n!).ToList();

        // Write to a temp file first, then move into place — a crash mid-write never leaves a torn "backup".
        var tmp = destPath + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        using (var zipStream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create))
        {
            var manifest = new
            {
                app = "Marvin",
                schema = 1,
                createdLocal = DateTime.Now.ToString("o"),
                machine = Environment.MachineName,
                files = names,
                note = "Excludes secrets.dat (API/phone keys — re-enter after restore) and downloadable voice/wake models.",
            };
            var mEntry = zip.CreateEntry(ManifestEntry, CompressionLevel.Optimal);
            using (var w = new StreamWriter(mEntry.Open()))
                w.Write(JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));

            foreach (var file in files)
            {
                var entry = zip.CreateEntry(Path.GetFileName(file), CompressionLevel.Optimal);
                using var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var dst = entry.Open();
                src.CopyTo(dst);
            }
        }
        if (File.Exists(destPath)) File.Delete(destPath);
        File.Move(tmp, destPath);

        return new BackupResult(destPath, new FileInfo(destPath).Length, names);
    }

    /// <summary>Newest-first list of backups in the backups folder.</summary>
    public IReadOnlyList<FileInfo> ListBackups()
    {
        var dir = new DirectoryInfo(BackupsDir);
        if (!dir.Exists) return [];
        return dir.GetFiles("aegis-backup-*.zip").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
    }

    /// <summary>Age of the most recent backup, or null if there are none — used to skip needless startup backups.</summary>
    public TimeSpan? NewestBackupAge()
    {
        var newest = ListBackups().FirstOrDefault();
        return newest is null ? null : DateTime.UtcNow - newest.LastWriteTimeUtc;
    }

    /// <summary>Keep only the <paramref name="keep"/> most-recent backups; delete the rest. Best-effort.</summary>
    public void Rotate(int keep)
    {
        foreach (var old in ListBackups().Skip(Math.Max(1, keep)))
            try { old.Delete(); } catch { /* a locked/gone file must not fail the backup */ }
    }

    /// <summary>Read a backup's manifest without extracting it — for validating + previewing before a restore.</summary>
    public IReadOnlyList<string>? PeekFiles(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var m = zip.GetEntry(ManifestEntry);
            if (m is null) return null; // not one of our backups
            using var r = new StreamReader(m.Open());
            using var doc = JsonDocument.Parse(r.ReadToEnd());
            return doc.RootElement.TryGetProperty("files", out var f) && f.ValueKind == JsonValueKind.Array
                ? f.EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s.Length > 0).ToList()
                : [];
        }
        catch { return null; }
    }

    /// <summary>
    /// Prepare to restore from <paramref name="zipPath"/>. Takes a fresh safety backup of the CURRENT state,
    /// then extracts the backup's data files into a staging folder and marks it pending. Nothing live is
    /// touched — the next launch applies it. Throws if the zip isn't a valid Marvin backup.
    /// </summary>
    public RestoreResult StageRestore(string zipPath)
    {
        if (PeekFiles(zipPath) is null)
            throw new InvalidOperationException("That file isn't an Marvin backup (no manifest inside).");

        // Snapshot the SOURCE first. The safety backup below (and rotation) write into the backups folder,
        // and the chosen zip may live there — copying it aside guarantees the restore reads the file the
        // user picked, not a safety backup that happened to collide with its name.
        var srcCopy = Path.Combine(Path.GetTempPath(), $"aegis-restore-src-{Guid.NewGuid():N}.zip");
        File.Copy(zipPath, srcCopy, overwrite: true);

        var safety = Create(); // current state is itself reversible after this

        if (Directory.Exists(PendingDir)) Directory.Delete(PendingDir, recursive: true);
        Directory.CreateDirectory(PendingDir);

        var staged = new List<string>();
        try
        {
            using var zip = ZipFile.OpenRead(srcCopy);
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName == ManifestEntry) continue;
                var name = Path.GetFileName(entry.FullName);
                // Only flat data files we recognise — never a path with separators (zip-slip) or a stray type.
                if (string.IsNullOrEmpty(name) || name != entry.FullName) continue;
                if (!IncludeExtensions.Contains(Path.GetExtension(name).ToLowerInvariant())) continue;

                entry.ExtractToFile(Path.Combine(PendingDir, name), overwrite: true);
                staged.Add(name);
            }
        }
        finally { try { File.Delete(srcCopy); } catch { } }

        if (staged.Count == 0)
        {
            Directory.Delete(PendingDir, recursive: true);
            throw new InvalidOperationException("That backup had no data files to restore.");
        }
        return new RestoreResult(safety.Path, staged);
    }

    public bool HasPendingRestore() =>
        Directory.Exists(PendingDir) && Directory.EnumerateFiles(PendingDir).Any();

    /// <summary>
    /// If a restore was staged, move each staged file over the live one, then clear staging. MUST run at
    /// startup BEFORE any store opens (so no SQLite lock is held). Returns the files applied, or empty.
    /// </summary>
    public IReadOnlyList<string> ApplyPendingRestore()
    {
        if (!HasPendingRestore()) return [];
        var applied = new List<string>();
        foreach (var src in Directory.EnumerateFiles(PendingDir))
        {
            var name = Path.GetFileName(src);
            var dst = Path.Combine(_dataDir, name);
            try
            {
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(src, dst);
                applied.Add(name);
            }
            catch { /* leave staging in place for a retry next boot rather than half-apply */ }
        }
        try { if (!HasPendingRestore()) Directory.Delete(PendingDir, recursive: true); } catch { }
        return applied;
    }
}
