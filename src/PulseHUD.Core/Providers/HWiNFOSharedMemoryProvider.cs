using System.IO.MemoryMappedFiles;
using PulseHUD.Core.Models;

namespace PulseHUD.Core.Providers;

/// <summary>
/// Auto-detecting zero-overhead bridge to HWiNFO64 Shared Memory (Global\HWiNFO_SENS_SM2).
/// Automatically provides Arrow Lake Refresh CPU package/core temps, package power,
/// VRM/DDR5 temps, and RTX 5090 12V-2x6 power whenever HWiNFO64 Shared Memory is active.
/// </summary>
public sealed class HWiNFOSharedMemoryProvider : IDisposable
{
    private const string SharedMemName = @"Global\HWiNFO_SENS_SM2";
    private byte[] _buffer = new byte[512 * 1024];

    public bool IsActive { get; private set; }

    public ThermalSensorBatch? TryPoll()
    {
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting(SharedMemName, MemoryMappedFileRights.Read);
            using var accessor = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

            long capacity = accessor.Capacity;
            if (capacity < HWiNFOSharedMemoryParser.HeaderSize)
            {
                IsActive = false;
                return null;
            }

            int readLen = (int)Math.Min(capacity, 4 * 1024 * 1024);
            if (_buffer.Length < readLen)
            {
                _buffer = new byte[readLen];
            }

            accessor.ReadArray(0, _buffer, 0, readLen);

            if (!HWiNFOSharedMemoryParser.TryParse(_buffer.AsSpan(0, readLen), out var readings))
            {
                IsActive = false;
                return null;
            }

            IsActive = true;
            return ExtractBatch(readings);
        }
        catch
        {
            IsActive = false;
            return null;
        }
    }

    private static ThermalSensorBatch ExtractBatch(List<ExtraSensorReading> readings)
    {
        double? cpuPkgTemp = null;
        double? maxCoreTemp = null;
        var coreTemps = new List<float>();
        double? cpuPkgPower = null;
        var cpuClocks = new List<double>();
        double? gpuHotspot = null;

        foreach (var r in readings)
        {
            bool isCpuGroup = r.Group.Contains("CPU", StringComparison.OrdinalIgnoreCase) ||
                              r.Group.Contains("Intel", StringComparison.OrdinalIgnoreCase) ||
                              r.Group.Contains("Core Ultra", StringComparison.OrdinalIgnoreCase) ||
                              r.Group.Contains("Ryzen", StringComparison.OrdinalIgnoreCase);

            bool isGpuGroup = r.Group.Contains("GPU", StringComparison.OrdinalIgnoreCase) ||
                              r.Group.Contains("RTX", StringComparison.OrdinalIgnoreCase) ||
                              r.Group.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase);

            if (isCpuGroup)
            {
                if (r.Unit == "°C")
                {
                    if (r.Name.Equals("CPU Package", StringComparison.OrdinalIgnoreCase) ||
                        r.Name.Contains("CPU Package", StringComparison.OrdinalIgnoreCase) ||
                        r.Name.Contains("Core Max", StringComparison.OrdinalIgnoreCase))
                    {
                        cpuPkgTemp ??= r.Value;
                    }
                    else if (r.Name.StartsWith("Core ", StringComparison.OrdinalIgnoreCase) &&
                             !r.Name.Contains("Distance", StringComparison.OrdinalIgnoreCase) &&
                             !r.Name.Contains("Thermal", StringComparison.OrdinalIgnoreCase))
                    {
                        coreTemps.Add((float)r.Value);
                        if (!maxCoreTemp.HasValue || r.Value > maxCoreTemp.Value) maxCoreTemp = r.Value;
                    }
                }
                else if (r.Unit == "W" &&
                         (r.Name.Contains("CPU Package Power", StringComparison.OrdinalIgnoreCase) ||
                          r.Name.Equals("CPU Package", StringComparison.OrdinalIgnoreCase)))
                {
                    cpuPkgPower ??= r.Value;
                }
                else if (r.Unit == "MHz" &&
                         r.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) &&
                         r.Name.Contains("Clock", StringComparison.OrdinalIgnoreCase) &&
                         !r.Name.Contains("Effective", StringComparison.OrdinalIgnoreCase) &&
                         r.Value > 100)
                {
                    cpuClocks.Add(r.Value);
                }
            }
            else if (isGpuGroup && r.Unit == "°C" &&
                     (r.Name.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase) ||
                      r.Name.Contains("Memory Junction", StringComparison.OrdinalIgnoreCase)))
            {
                gpuHotspot ??= r.Value;
            }
        }

        return new ThermalSensorBatch(
            CpuPackageTempC: cpuPkgTemp ?? maxCoreTemp,
            PerCoreTempsC: coreTemps.ToArray(),
            CpuPackagePowerWatts: cpuPkgPower,
            AvgCpuClockMhz: cpuClocks.Count > 0 ? cpuClocks.Average() : null,
            MaxCpuClockMhz: cpuClocks.Count > 0 ? cpuClocks.Max() : null,
            GpuHotspotTempC: gpuHotspot,
            ExtraSensors: readings,
            SourceName: "HWiNFO64");
    }

    public void Dispose() { }
}
