using Aegis.Core.FocusLens;
using Microsoft.Data.Sqlite;

namespace Aegis.Tests;

public class FocusLensReaderTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), "fltest_" + Guid.NewGuid().ToString("N") + ".db");
    private SqliteConnection? _writer; // kept OPEN to simulate FocusLens running (WAL writer)

    private void SeedWalDb(params (string date, int score)[] rows)
    {
        _writer = new SqliteConnection($"Data Source={_db}");
        _writer.Open();
        Exec("PRAGMA journal_mode=WAL;");
        Exec(@"CREATE TABLE DailySummaries (Id INTEGER PRIMARY KEY AUTOINCREMENT, Date TEXT NOT NULL UNIQUE,
               TotalSeconds INTEGER, ProductiveSeconds INTEGER, DistractingSeconds INTEGER, NeutralSeconds INTEGER,
               FocusScore INTEGER, SwitchCount INTEGER, DeepWorkBlocks INTEGER, DeepWorkSeconds INTEGER);");
        foreach (var (date, score) in rows)
            Exec($@"INSERT INTO DailySummaries (Date,TotalSeconds,ProductiveSeconds,DistractingSeconds,NeutralSeconds,
                    FocusScore,SwitchCount,DeepWorkBlocks,DeepWorkSeconds)
                    VALUES ('{date}', 28800, 18000, 5400, 5400, {score}, 42, 3, 7200);");
    }

    private void Exec(string sql) { using var c = _writer!.CreateCommand(); c.CommandText = sql; c.ExecuteNonQuery(); }

    [Fact]
    public void Reads_a_day_from_a_live_WAL_database()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        SeedWalDb((today.ToString("yyyy-MM-dd"), 72)); // writer stays open

        var day = new FocusLensReader(_db).Day(today);

        Assert.NotNull(day);
        Assert.Equal(72, day!.FocusScore);
        Assert.Equal(18000, day.ProductiveSeconds);
        Assert.Equal(42, day.SwitchCount);
    }

    [Fact]
    public void Read_only_connection_cannot_write()
    {
        SeedWalDb((DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd"), 50));
        using var ro = new SqliteConnection($"Data Source={_db};Mode=ReadOnly");
        ro.Open();
        var cmd = ro.CreateCommand();
        cmd.CommandText = "UPDATE DailySummaries SET FocusScore = 0";
        Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery()); // structurally read-only
    }

    [Fact]
    public void Missing_database_returns_null_not_an_error()
        => Assert.Null(new FocusLensReader(Path.Combine(Path.GetTempPath(), "nope_" + Guid.NewGuid().ToString("N") + ".db"))
            .Day(DateOnly.FromDateTime(DateTime.Now)));

    [Fact]
    public void No_row_for_the_day_returns_null()
    {
        SeedWalDb(("2020-01-01", 50));
        Assert.Null(new FocusLensReader(_db).Day(DateOnly.FromDateTime(DateTime.Now)));
    }

    [Fact]
    public void Narrate_includes_a_vs_yesterday_trend()
    {
        var t = new FocusDay(DateOnly.FromDateTime(DateTime.Now), 28800, 18000, 5400, 5400, 72, 42, 3, 7200);
        var y = t with { FocusScore = 65 };
        var line = FocusLensReportTool.Narrate(t, y);
        Assert.Contains("Focus score 72", line);
        Assert.Contains("up from 65 yesterday", line);
    }

    public void Dispose()
    {
        _writer?.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _db, _db + "-wal", _db + "-shm" })
            try { if (File.Exists(f)) File.Delete(f); } catch { }
    }
}
