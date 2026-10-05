using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Windows.Threading;
using Aegis.Core;
using Aegis.Core.Memory;
using Aegis.Core.Tools;

namespace Aegis.App;

/// <summary>One frame of live cockpit data. Every field is a real source (TASK-41).</summary>
public sealed record CockpitSnapshot(
    double? CpuTempC, double? CpuLoad,
    double? GpuTempC, double? GpuLoad, string GpuName,
    double? VramUsedGb, double? VramTotalGb,
    double? RamUsedGb, double? RamLoad,
    double DownKbps, double UpKbps,
    double DiskFreePct, string DiskLabel,
    DateTime Now,
    double? WeatherTempC, string WeatherDesc,
    string NowPlaying,
    IReadOnlyList<string> ActionFeed,
    double? WeatherHumidity = null, double? WeatherWindKph = null, double? WeatherUv = null,
    IReadOnlyList<DriveStat>? Drives = null);

/// <summary>One fixed drive's space, for a cockpit disk card. System drive is flagged (it gets the main DISK card).</summary>
public sealed record DriveStat(string Name, double FreePct, double FreeGb, double TotalGb, bool IsSystem);

/// <summary>
/// TASK-41/42: aggregates all live sources on a throttled UI timer. Hardware/net/disk/
/// clock refresh at 1 Hz; weather every 15 min; now-playing every ~2 s (it's async).
/// </summary>
public sealed class CockpitMetrics
{
    private readonly HardwareMonitor _hw;
    private readonly MemoryStore _memory;
    private readonly WeatherService _weather = new();
    private readonly NetworkMeter _net = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    private WeatherService.Weather? _cachedWeather;
    private DateTime _lastWeatherUtc = DateTime.MinValue;
    private string _nowPlaying = "—";
    private int _tick;

    public event Action<CockpitSnapshot>? Updated;

    /// <summary>TASK-M1: the latest snapshot, for the phone's /status endpoint (read-only,
    /// thread-safe — an immutable record reference updated each tick).</summary>
    public CockpitSnapshot? Last { get; private set; }

    public CockpitMetrics(HardwareMonitor hw, MemoryStore memory)
    {
        _hw = hw;
        _memory = memory;
        _timer.Tick += (_, _) => Pump();
    }

    public void Start()
    {
        if (_timer.IsEnabled) return;
        _timer.Start();
        Pump(); // immediate first frame
    }

    public void Stop() => _timer.Stop();

    /// <summary>Every ready fixed drive, system drive first — feeds one cockpit disk card each.</summary>
    internal static List<DriveStat> FixedDrives()
    {
        var sys = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        var list = new List<DriveStat>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady || d.TotalSize == 0) continue;
                list.Add(new DriveStat(d.Name.TrimEnd('\\'), 100.0 * d.AvailableFreeSpace / d.TotalSize,
                    d.AvailableFreeSpace / 1_000_000_000.0, d.TotalSize / 1_000_000_000.0,
                    string.Equals(d.Name, sys, StringComparison.OrdinalIgnoreCase)));
            }
            catch { /* a drive that vanishes mid-query just isn't listed this tick */ }
        }
        return list.OrderBy(x => !x.IsSystem).ThenBy(x => x.Name).ToList();
    }

    /// <summary>"C: 75 GB · D: 812 GB free" — every ready fixed drive, system drive first.</summary>
    internal static string FixedDrivesLabel()
    {
        var sys = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        var parts = DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .OrderBy(d => !string.Equals(d.Name, sys, StringComparison.OrdinalIgnoreCase)).ThenBy(d => d.Name)
            .Select(d => $"{d.Name.TrimEnd('\\')} {d.AvailableFreeSpace / 1_000_000_000.0:0} GB")
            .ToList();
        return parts.Count == 0 ? sys : string.Join(" · ", parts) + " free";
    }

    private void Pump()
    {
        // Weather — refresh at most every 15 minutes.
        if ((DateTime.UtcNow - _lastWeatherUtc).TotalMinutes >= 15)
        {
            _lastWeatherUtc = DateTime.UtcNow;
            _ = RefreshWeatherAsync();
        }
        // Now-playing — every ~2s, off the UI thread.
        if (_tick++ % 2 == 0) _ = RefreshNowPlayingAsync();

        var r = _hw.Read();
        var (down, up) = _net.Sample();

        // The gauge tracks the system drive (that's the one that runs Windows out of space); the label lists every
        // fixed drive so a second disk (D:) is visible too — it used to only ever query C:.
        var sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        double diskPct = 100;
        var diskLabel = sysRoot;
        try
        {
            var drive = new DriveInfo(sysRoot);
            diskPct = 100.0 * drive.AvailableFreeSpace / drive.TotalSize;
            diskLabel = FixedDrivesLabel();
        }
        catch { /* drive query can fail; show 100% rather than crash the cockpit */ }

        var feed = _memory.RecentActions(6)
            .Select(a => $"{a.Tool}({Trim(a.Input, 24)}) {(a.Ok ? "✓" : "✗")}")
            .ToList();

        var snapshot = new CockpitSnapshot(
            r.CpuTempC, r.CpuLoad,
            r.GpuTempC, r.GpuLoad, r.GpuName ?? "GPU",
            r.VramUsedGb, r.VramTotalGb,
            r.RamUsedGb, r.RamLoad,
            down, up,
            diskPct, diskLabel,
            DateTime.Now,
            _cachedWeather?.TempC, _cachedWeather is { } w ? $"{w.Description}, {w.City}" : "—",
            _nowPlaying,
            feed,
            _cachedWeather?.Humidity, _cachedWeather?.WindKph, _cachedWeather?.Uv,
            FixedDrives());
        Last = snapshot;
        Updated?.Invoke(snapshot);
    }

    private async Task RefreshWeatherAsync()
    {
        var w = await _weather.GetAsync();
        if (w is not null) _cachedWeather = w;
    }

    private async Task RefreshNowPlayingAsync()
    {
        var np = await NowPlaying.GetAsync();
        _nowPlaying = string.IsNullOrWhiteSpace(np) ? "—" : np!;
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    /// <summary>Total bytes across live NICs → KB/s rate between samples.</summary>
    private sealed class NetworkMeter
    {
        private long _lastRx, _lastTx, _lastTick;

        public (double DownKbps, double UpKbps) Sample()
        {
            long rx = 0, tx = 0;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                try
                {
                    var s = ni.GetIPv4Statistics();
                    rx += s.BytesReceived;
                    tx += s.BytesSent;
                }
                catch { /* some virtual adapters throw */ }
            }

            var now = Stopwatch.GetTimestamp();
            if (_lastTick == 0) { _lastRx = rx; _lastTx = tx; _lastTick = now; return (0, 0); }

            var dt = Stopwatch.GetElapsedTime(_lastTick, now).TotalSeconds;
            var down = dt > 0 ? (rx - _lastRx) / dt / 1024.0 : 0;
            var up = dt > 0 ? (tx - _lastTx) / dt / 1024.0 : 0;
            _lastRx = rx; _lastTx = tx; _lastTick = now;
            return (Math.Max(0, down), Math.Max(0, up));
        }
    }
}
