using System.Text;
using System.Text.Json;

namespace Aegis.Core.Tools;

public sealed class SystemStatsTool(HardwareMonitor monitor) : ITool
{
    public string Name => "get_system_stats";

    public string Description =>
        "Read live hardware stats: CPU temperature and load, GPU temperature and load, RAM usage. " +
        "Call this when the user asks about temps, performance, or how the PC is doing.";

    public object InputSchema => new { type = "object", properties = new { } };

    public Task<string> ExecuteAsync(JsonElement input) => Task.FromResult(GetStats());

    public string GetStats()
    {
        var r = monitor.Read();
        var sb = new StringBuilder();
        if (r.CpuTempC is not null || r.CpuLoad is not null)
            sb.AppendLine($"CPU: temp {Fmt(r.CpuTempC, "°C")}, load {Fmt(r.CpuLoad, "%")}");
        if (r.GpuTempC is not null || r.GpuLoad is not null)
            sb.AppendLine($"GPU ({r.GpuName}): temp {Fmt(r.GpuTempC, "°C")}, load {Fmt(r.GpuLoad, "%")}");
        if (r.RamUsedGb is not null || r.RamLoad is not null)
            sb.AppendLine($"RAM: {Fmt(r.RamUsedGb, " GB")} used, {Fmt(r.RamLoad, "%")} load");

        var result = sb.ToString().TrimEnd();
        return result.Length > 0
            ? result
            : "No sensors readable. Some sensors require running as administrator.";
    }

    private static string Fmt(double? value, string unit) =>
        value is { } v ? (unit == " GB" ? $"{v:0.0}{unit}" : $"{v:0}{unit}") : "n/a";
}
