using System.Globalization;

namespace Aegis.Core.Api;

/// <summary>
/// TASK-02 cost telemetry: appends every API response's token usage to a local CSV.
/// Pricing is Haiku 4.5: $1/MTok in, $5/MTok out, cache write 1.25x, cache read 0.1x.
/// </summary>
public sealed class UsageLogger
{
    private const decimal InputPerM = 1.00m;
    private const decimal OutputPerM = 5.00m;
    private const decimal CacheWritePerM = InputPerM * 1.25m;
    private const decimal CacheReadPerM = InputPerM * 0.10m;

    private readonly string _path;
    private readonly object _lock = new();

    public decimal LastTurnCost { get; private set; }

    // TASK-18: live-context block size, logged alongside the next response so context
    // creep shows up as a column instead of a surprise bill. 0 until a turn sets it.
    public int LastContextChars { get; set; }

    public UsageLogger(string dataDir)
    {
        _path = Path.Combine(dataDir, "usage.csv");
        if (!File.Exists(_path))
            File.WriteAllText(_path,
                "timestamp,model,input_tokens,output_tokens,cache_write_tokens,cache_read_tokens,cost_usd,context_chars\r\n");
    }

    public void Log(ApiResponse resp)
    {
        var u = resp.Usage;
        var cost = (u.InputTokens * InputPerM
                  + u.OutputTokens * OutputPerM
                  + u.CacheCreationInputTokens * CacheWritePerM
                  + u.CacheReadInputTokens * CacheReadPerM) / 1_000_000m;
        LastTurnCost = cost;

        var line = string.Create(CultureInfo.InvariantCulture,
            $"{DateTime.UtcNow:o},{resp.Model},{u.InputTokens},{u.OutputTokens},{u.CacheCreationInputTokens},{u.CacheReadInputTokens},{cost:0.########},{LastContextChars}\r\n");
        lock (_lock) File.AppendAllText(_path, line);
    }

    public decimal CostSince(DateTime utcCutoff)
    {
        lock (_lock)
        {
            if (!File.Exists(_path)) return 0m;
            decimal total = 0m;
            foreach (var line in File.ReadLines(_path).Skip(1))
            {
                var cols = line.Split(',');
                if (cols.Length < 7) continue;
                if (!DateTime.TryParse(cols[0], CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal, out var ts)) continue;
                if (ts < utcCutoff) continue;
                if (decimal.TryParse(cols[6], NumberStyles.Number, CultureInfo.InvariantCulture, out var c))
                    total += c;
            }
            return total;
        }
    }

    public decimal CostToday() => CostSince(DateTime.UtcNow.Date);

    public decimal CostThisMonth() =>
        CostSince(new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc));
}
