using LibreHardwareMonitor.Hardware;

namespace Aegis.Core.Tools;

/// <summary>
/// Shared LibreHardwareMonitor reader — opened once (Open() costs ~1s and touches
/// kernel drivers, so a second instance is wasteful). Both the stats tool and the
/// cockpit read structured numbers from here.
/// </summary>
public sealed class HardwareMonitor : IDisposable
{
    public readonly record struct Reading(
        double? CpuTempC, double? CpuLoad,
        double? GpuTempC, double? GpuLoad, string? GpuName,
        double? VramUsedGb, double? VramTotalGb,
        double? RamUsedGb, double? RamLoad);

    private readonly Lazy<Computer> _computer = new(() =>
    {
        var computer = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true };
        computer.Open();
        return computer;
    });

    public Reading Read()
    {
        double? cpuTemp = null, cpuLoad = null, gpuTemp = null, gpuLoad = null, ramUsed = null, ramLoad = null;
        double? vramUsed = null, vramTotal = null;
        string? gpuName = null;
        try
        {
            foreach (var hw in _computer.Value.Hardware)
            {
                hw.Update();
                switch (hw.HardwareType)
                {
                    case HardwareType.Cpu:
                        cpuTemp = Sensor(hw, SensorType.Temperature);
                        cpuLoad = Sensor(hw, SensorType.Load, "CPU Total");
                        break;
                    case HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel:
                        // Prefer the discrete GPU under load (NVIDIA) over integrated.
                        var t = Sensor(hw, SensorType.Temperature);
                        var l = Sensor(hw, SensorType.Load, "GPU Core");
                        if (gpuTemp is null || (l ?? 0) > (gpuLoad ?? 0))
                        {
                            gpuTemp = t; gpuLoad = l; gpuName = hw.Name;
                            // VRAM is reported in MB as SmallData on the GPU node. Name-strict
                            // (no fallback) so we never grab "Memory Free" or an unrelated sensor.
                            vramUsed = VramMb(hw, "Memory Used") is { } u ? u / 1024.0 : null;
                            vramTotal = VramMb(hw, "Memory Total") is { } tot ? tot / 1024.0 : null;
                        }
                        break;
                    case HardwareType.Memory:
                        ramUsed = Sensor(hw, SensorType.Data, "Memory Used");
                        ramLoad = Sensor(hw, SensorType.Load);
                        break;
                }
            }
        }
        catch { /* sensor read can fail without admin — return whatever we got */ }

        return new Reading(cpuTemp, cpuLoad, gpuTemp, gpuLoad, gpuName, vramUsed, vramTotal, ramUsed, ramLoad);
    }

    // Strict SmallData lookup by name (MB) — no fallback to an arbitrary sensor.
    private static double? VramMb(IHardware hw, string nameContains) =>
        hw.Sensors.FirstOrDefault(s =>
            s.SensorType == SensorType.SmallData && s.Value is > 0
            && s.Name.Contains(nameContains, StringComparison.OrdinalIgnoreCase))?.Value;

    private static double? Sensor(IHardware hw, SensorType type, string? nameContains = null)
    {
        bool Readable(ISensor s) =>
            s.SensorType == type && s.Value is not null
            && (type != SensorType.Temperature || s.Value > 0); // flat-zero temp = unreadable

        var sensor = hw.Sensors.FirstOrDefault(s =>
            Readable(s) && (nameContains is null || s.Name.Contains(nameContains, StringComparison.OrdinalIgnoreCase)))
            ?? hw.Sensors.FirstOrDefault(Readable);
        return sensor?.Value;
    }

    public void Dispose()
    {
        if (_computer.IsValueCreated) _computer.Value.Close();
    }
}
