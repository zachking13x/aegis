using System.IO;
using Microsoft.Data.Sqlite;

namespace Aegis.Core.FocusLens;

/// <summary>One day's pre-computed FocusLens rollup (from its DailySummaries table — clean
/// numbers, no enum-int mapping).</summary>
public sealed record FocusDay(
    DateOnly Date, int TotalSeconds, int ProductiveSeconds, int DistractingSeconds,
    int NeutralSeconds, int FocusScore, int SwitchCount, int DeepWorkBlocks, int DeepWorkSeconds);

/// <summary>
/// TASK-FL1: READ-ONLY bridge into FocusLens's local SQLite. The connection is opened
/// Mode=ReadOnly — Marvin is structurally incapable of writing to or modifying FocusLens's data,
/// not merely "won't". WAL journal mode lets this read while FocusLens is running. Reads ONLY the
/// DailySummaries table. Any problem (db missing, FocusLens never run, no row for the date, locked)
/// degrades to null — never throws to the caller.
/// </summary>
public sealed class FocusLensReader
{
    private readonly string _dbPath;

    public FocusLensReader(string? dbPath = null) =>
        _dbPath = dbPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FocusLens", "focuslens.db");

    public bool DatabaseExists => File.Exists(_dbPath);

    /// <summary>The rollup for one day, or null if there's no readable row for it.</summary>
    public FocusDay? Day(DateOnly date)
    {
        if (!File.Exists(_dbPath)) return null;
        try
        {
            // Mode=ReadOnly is the hard boundary: SQLite rejects any write on this connection.
            using var conn = new SqliteConnection($"Data Source={_dbPath};Mode=ReadOnly");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                @"SELECT TotalSeconds, ProductiveSeconds, DistractingSeconds, NeutralSeconds,
                         FocusScore, SwitchCount, DeepWorkBlocks, DeepWorkSeconds
                  FROM DailySummaries WHERE Date = $d";
            cmd.Parameters.AddWithValue("$d", date.ToString("yyyy-MM-dd"));
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new FocusDay(date,
                r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3),
                r.GetInt32(4), r.GetInt32(5), r.GetInt32(6), r.GetInt32(7));
        }
        catch { return null; } // missing table, lock, schema drift — report "no data", don't crash
    }

    /// <summary>TASK-INT1: all readable day rollups in [from, to] (inclusive). Empty if none. Read-only.</summary>
    public IReadOnlyList<FocusDay> Days(DateOnly from, DateOnly to)
    {
        var days = new List<FocusDay>();
        if (!File.Exists(_dbPath)) return days;
        try
        {
            using var conn = new SqliteConnection($"Data Source={_dbPath};Mode=ReadOnly");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                @"SELECT Date, TotalSeconds, ProductiveSeconds, DistractingSeconds, NeutralSeconds,
                         FocusScore, SwitchCount, DeepWorkBlocks, DeepWorkSeconds
                  FROM DailySummaries WHERE Date >= $a AND Date <= $b ORDER BY Date";
            cmd.Parameters.AddWithValue("$a", from.ToString("yyyy-MM-dd"));
            cmd.Parameters.AddWithValue("$b", to.ToString("yyyy-MM-dd"));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (!DateOnly.TryParse(r.GetString(0), out var d)) continue;
                days.Add(new FocusDay(d, r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4),
                    r.GetInt32(5), r.GetInt32(6), r.GetInt32(7), r.GetInt32(8)));
            }
        }
        catch { /* degrade to whatever we got */ }
        return days;
    }
}
