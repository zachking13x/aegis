using System.IO.Compression;
using Aegis.Core.Backup;
using Xunit;

namespace Aegis.Tests;

public class BackupTests : IDisposable
{
    // A throwaway "data dir" standing in for %APPDATA%\Aegis.
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"aegis-backup-{Guid.NewGuid():N}");

    public BackupTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "memory.db"), "MEMORY-DATA");
        File.WriteAllText(Path.Combine(_dir, "conversation.json"), "[{\"Role\":\"user\",\"Text\":\"hi\"}]");
        File.WriteAllText(Path.Combine(_dir, "settings.json"), "{\"a\":1}");
        File.WriteAllText(Path.Combine(_dir, "secrets.dat"), "TOP-SECRET-TOKEN");        // must NOT be backed up
        Directory.CreateDirectory(Path.Combine(_dir, "models"));
        File.WriteAllText(Path.Combine(_dir, "models", "whisper.bin"), "HUGE-MODEL");     // must NOT be backed up
    }

    [Fact]
    public void Backup_includes_data_files_and_excludes_secrets_and_models()
    {
        var svc = new BackupService(_dir);
        var r = svc.Create();

        Assert.True(File.Exists(r.Path));
        using var zip = ZipFile.OpenRead(r.Path);
        var names = zip.Entries.Select(e => e.FullName).ToHashSet();

        Assert.Contains("memory.db", names);
        Assert.Contains("conversation.json", names);
        Assert.Contains("settings.json", names);
        Assert.Contains(BackupService.ManifestEntry, names);

        Assert.DoesNotContain("secrets.dat", names);        // keys never travel
        Assert.DoesNotContain("whisper.bin", names);        // models excluded
        Assert.DoesNotContain("models/whisper.bin", names);
    }

    [Fact]
    public void PeekFiles_reads_the_manifest_and_rejects_a_non_backup_zip()
    {
        var svc = new BackupService(_dir);
        var r = svc.Create();

        var files = svc.PeekFiles(r.Path);
        Assert.NotNull(files);
        Assert.Contains("memory.db", files!);

        // A random zip with no AEGIS manifest is rejected.
        var stray = Path.Combine(_dir, "stray.zip");
        using (var z = ZipFile.Open(stray, ZipArchiveMode.Create))
            z.CreateEntry("hello.txt");
        Assert.Null(svc.PeekFiles(stray));
    }

    [Fact]
    public void StageRestore_then_ApplyPendingRestore_round_trips_the_data()
    {
        var svc = new BackupService(_dir);

        // Snapshot the original, then mutate the live data.
        var backup = svc.Create();
        File.WriteAllText(Path.Combine(_dir, "memory.db"), "CORRUPTED-LATER");

        var staged = svc.StageRestore(backup.Path);
        Assert.Contains("memory.db", staged.Files);
        Assert.True(File.Exists(staged.SafetyBackupPath));  // current state was itself backed up first
        Assert.True(svc.HasPendingRestore());

        // The live file is untouched until the (boot-time) apply runs.
        Assert.Equal("CORRUPTED-LATER", File.ReadAllText(Path.Combine(_dir, "memory.db")));

        var applied = svc.ApplyPendingRestore();
        Assert.Contains("memory.db", applied);
        Assert.False(svc.HasPendingRestore());
        Assert.Equal("MEMORY-DATA", File.ReadAllText(Path.Combine(_dir, "memory.db"))); // original restored
    }

    [Fact]
    public void Rotate_keeps_only_the_newest_N()
    {
        var svc = new BackupService(_dir);
        for (var i = 0; i < 5; i++)
        {
            // Distinct names + timestamps so ordering is stable.
            svc.Create(Path.Combine(svc.BackupsDir, $"aegis-backup-2026010{i}-000000.zip"));
        }
        svc.Rotate(2);
        Assert.Equal(2, svc.ListBackups().Count);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }
}
