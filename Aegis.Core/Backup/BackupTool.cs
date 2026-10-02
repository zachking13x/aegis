using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.Core.Backup;

/// <summary>
/// Lets Zach say "back up my data" / "make a backup" / "when did you last back up?". Creating a backup is
/// additive (writes a new .zip, touches nothing live) so it needs no confirmation. Restoring is destructive
/// and needs a file pick + restart, so that stays in the tray menu, not here — this tool points there.
/// </summary>
public sealed class BackupTool(BackupService? backup = null) : ITool
{
    private readonly BackupService _backup = backup ?? new BackupService();

    public string Name => "backup_data";
    public string Description =>
        "Back up everything Marvin holds about Zach — schedule, reminders, timers, memory (facts/aliases/" +
        "routines), the conversation archive, and settings — into a single portable .zip. Use for 'back up " +
        "my data', 'make a backup', 'save a copy of everything', or 'when did you last back up?'. Does NOT " +
        "include API/phone keys (those never leave). To RESTORE, tell Zach to use Tray → 'Back up & restore' " +
        "→ 'Restore from backup' (it needs a restart), don't try to restore from here.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new
            {
                type = "string",
                @enum = new[] { "export", "list" },
                description = "'export' makes a new backup now (default). 'list' reports recent backups and when they were made.",
            },
        },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var action = (input.TryGetProperty("action", out var a) ? a.GetString() : null)?.Trim().ToLowerInvariant() ?? "export";

        if (action == "list")
        {
            var items = _backup.ListBackups();
            if (items.Count == 0) return Task.FromResult("No backups yet — say \"back up my data\" and I'll make one.");
            var lines = items.Take(6).Select(f =>
                $"• {f.LastWriteTime:MMM d, h:mm tt} — {Human(f.Length)}");
            return Task.FromResult($"I have {items.Count} backup{(items.Count == 1 ? "" : "s")} (newest first):\n"
                + string.Join("\n", lines) + $"\nThey live in {_backup.BackupsDir}.");
        }

        try
        {
            var r = _backup.Create();
            _backup.Rotate(10);
            return Task.FromResult(
                $"Backed up — {r.Files.Count} data file{(r.Files.Count == 1 ? "" : "s")} ({Human(r.Bytes)}) saved to "
                + $"{r.Path}. That covers your schedule, reminders, memory, and conversation history. "
                + "API and phone keys aren't included by design, so re-enter those if you ever restore onto a fresh setup.");
        }
        catch (Exception ex)
        {
            return Task.FromResult($"I couldn't finish the backup: {ex.Message}");
        }
    }

    private static string Human(long bytes) =>
        bytes >= 1 << 20 ? $"{bytes / (double)(1 << 20):0.#} MB"
        : bytes >= 1 << 10 ? $"{bytes / (double)(1 << 10):0.#} KB"
        : $"{bytes} B";
}
