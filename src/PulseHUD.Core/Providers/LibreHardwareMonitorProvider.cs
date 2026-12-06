using LibreHardwareMonitor.Hardware;
using PulseHUD.Core.Models;

namespace PulseHUD.Core.Providers;

public sealed record ThermalSensorBatch(
    double? CpuPackageTempC,
    float[] PerCoreTempsC,
    double? CpuPackagePowerWatts,
    double? AvgCpuClockMhz,
    double? MaxCpuClockMhz,
    double? GpuHotspotTempC,
    IReadOnlyList<ExtraSensorReading> ExtraSensors,
    string SourceName
);

/// <summary>
/// Built-in standalone hardware sensor provider backed by LibreHardwareMonitorLib (PawnIO).
/// Gracefully degrades if launched without elevation.
/// </summary>
public sealed class LibreHardwareMonitorProvider : IDisposable
{
    private Computer? _computer;
    private bool _opened;

    public bool IsAvailable => _opened;

    public LibreHardwareMonitorProvider()
    {
        try
        {
            _computer = new Computer
            {
                IsCpuEnabled = true,
                IsMotherboardEnabled = true,
                IsMemoryEnabled = false,
                IsGpuEnabled = false, // NVML handles NVIDIA GPU with zero overhead
                IsNetworkEnabled = false,
                IsStorageEnabled = true,
                IsControllerEnabled = false
            };
            _computer.Open();
            _opened = true;
        }
        catch
        {
            _opened = false;
            try { _computer?.Close(); } catch { }
            _computer = null;
        }
    }

    public ThermalSensorBatch Poll()
    {
        if (!_opened || _computer == null)
        {
            return new ThermalSensorBatch(null, Array.Empty<float>(), null, null, null, null, Array.Empty<ExtraSensorReading>(), "Unavailable");
        }

        double? packageTemp = null;
        double? maxCoreTemp = null;
        var coreTemps = new List<float>();
        double? packagePower = null;
        var clocks = new List<double>();
        var extras = new List<ExtraSensorReading>();

        try
        {
            foreach (var hw in _computer.Hardware)
            {
                UpdateHardwareRecursive(hw);
                CollectSensorsRecursive(hw, ref packageTemp, ref maxCoreTemp, coreTemps, ref packagePower, clocks, extras);
            }
        }
        catch
        {
            // Keep partial readings if any single sensor threw
        }

        double? effectiveTemp = packageTemp ?? maxCoreTemp;
        double? avgClock = clocks.Count > 0 ? clocks.Average() : null;
        double? maxClock = clocks.Count > 0 ? clocks.Max() : null;

        return new ThermalSensorBatch(
            CpuPackageTempC: effectiveTemp,
            PerCoreTempsC: coreTemps.ToArray(),
            CpuPackagePowerWatts: packagePower,
            AvgCpuClockMhz: avgClock,
            MaxCpuClockMhz: maxClock,
            GpuHotspotTempC: null,
            ExtraSensors: extras,
            SourceName: effectiveTemp.HasValue || packagePower.HasValue ? "LibreHardwareMonitor" : "Unavailable");
    }

    private static void UpdateHardwareRecursive(IHardware hw)
    {
        try { hw.Update(); } catch { }
        foreach (var sub in hw.SubHardware)
        {
            UpdateHardwareRecursive(sub);
        }
    }

    private static void CollectSensorsRecursive(
        IHardware hw,
        ref double? packageTemp,
        ref double? maxCoreTemp,
        List<float> coreTemps,
        ref double? packagePower,
        List<double> clocks,
        List<ExtraSensorReading> extras)
    {
        foreach (var sensor in hw.Sensors)
        {
            if (!sensor.Value.HasValue || float.IsNaN(sensor.Value.Value) || float.IsInfinity(sensor.Value.Value))
                continue;

            double val = sensor.Value.Value;
            string unit = sensor.SensorType switch
            {
                SensorType.Temperature => "°C",
                SensorType.Power => "W",
                SensorType.Clock => "MHz",
                SensorType.Fan => "RPM",
                SensorType.Voltage => "V",
                SensorType.Current => "A",
                SensorType.Load => "%",
                _ => string.Empty
            };

            if (!string.IsNullOrEmpty(unit))
            {
                extras.Add(new ExtraSensorReading(
                    Id: $"LHM:{sensor.Identifier}",
                    Source: "LHM",
                    Group: hw.Name,
                    Name: sensor.Name,
                    Value: val,
                    Unit: unit));
            }

            if (hw.HardwareType == HardwareType.Cpu)
            {
                if (sensor.SensorType == SensorType.Temperature && val > 0 && val < 150)
                {
                    if (sensor.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
                        sensor.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase) ||
                        sensor.Name.Contains("Tdie", StringComparison.OrdinalIgnoreCase))
                    {
                        packageTemp = val;
                    }
                    else if (sensor.Name.Contains("Core #", StringComparison.OrdinalIgnoreCase) &&
                             !sensor.Name.Contains("Distance", StringComparison.OrdinalIgnoreCase))
                    {
                        coreTemps.Add((float)val);
                        if (!maxCoreTemp.HasValue || val > maxCoreTemp.Value) maxCoreTemp = val;
                    }
                }
                else if (sensor.SensorType == SensorType.Power &&
                         val > 0.1 &&
                         sensor.Name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                {
                    packagePower = val;
                }
                else if (sensor.SensorType == SensorType.Clock &&
                         sensor.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) &&
                         val > 100)
                {
                    clocks.Add(val);
                }
            }
        }

        foreach (var sub in hw.SubHardware)
        {
            CollectSensorsRecursive(sub, ref packageTemp, ref maxCoreTemp, coreTemps, ref packagePower, clocks, extras);
        }
    }

    public void Dispose()
    {
        if (_opened)
        {
            try { _computer?.Close(); } catch { }
            _opened = false;
        }
    }
}
