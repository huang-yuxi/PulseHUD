using System.Runtime.InteropServices;
using System.Text;
using PulseHUD.Core.Models;

namespace PulseHUD.Core.Providers;

/// <summary>
/// Direct P/Invoke wrapper for NVIDIA NVML (nvml.dll) — sub-millisecond overhead, zero admin required.
/// </summary>
public sealed class NvmlGpuProvider : IDisposable
{
    private bool _initialized;
    private IntPtr _device;
    private string _gpuName = "NVIDIA GPU";
    private bool _disposed;

    public bool IsAvailable => _initialized && _device != IntPtr.Zero;

    public NvmlGpuProvider()
    {
        TryInitialize();
    }

    private void TryInitialize()
    {
        try
        {
            if (nvmlInit_v2() != 0) return;
            _initialized = true;

            if (nvmlDeviceGetHandleByIndex_v2(0, out _device) != 0 || _device == IntPtr.Zero)
            {
                nvmlShutdown();
                _initialized = false;
                return;
            }

            var nameBuf = new byte[96];
            if (nvmlDeviceGetName(_device, nameBuf, (uint)nameBuf.Length) == 0)
            {
                int zero = Array.IndexOf(nameBuf, (byte)0);
                _gpuName = Encoding.UTF8.GetString(nameBuf, 0, zero >= 0 ? zero : nameBuf.Length).Trim();
            }
        }
        catch
        {
            _initialized = false;
            _device = IntPtr.Zero;
        }
    }

    public GpuMetrics Poll()
    {
        if (!IsAvailable) return GpuMetrics.Empty;

        try
        {
            double utilGpu = 0, utilMem = 0;
            if (nvmlDeviceGetUtilizationRates(_device, out var util) == 0)
            {
                utilGpu = util.Gpu;
                utilMem = util.Memory;
            }

            double vramUsedMb = 0, vramTotalMb = 0;
            var memV2 = new NvmlMemoryV2 { Version = 0x02000028 }; // NVML_STRUCT_VERSION(Memory, 2) = 40 | (2 << 24)
            if (nvmlDeviceGetMemoryInfo_v2(_device, ref memV2) == 0)
            {
                vramUsedMb = memV2.Used / (1024.0 * 1024.0);
                vramTotalMb = memV2.Total / (1024.0 * 1024.0);
            }
            else if (nvmlDeviceGetMemoryInfo(_device, out var memV1) == 0)
            {
                vramUsedMb = memV1.Used / (1024.0 * 1024.0);
                vramTotalMb = memV1.Total / (1024.0 * 1024.0);
            }

            double tempC = 0;
            if (nvmlDeviceGetTemperature(_device, 0 /* NVML_TEMPERATURE_GPU */, out uint temp) == 0)
            {
                tempC = temp;
            }

            double powerWatts = 0;
            if (nvmlDeviceGetPowerUsage(_device, out uint powerMw) == 0)
            {
                powerWatts = powerMw / 1000.0;
            }

            double powerLimitWatts = 0;
            if (nvmlDeviceGetEnforcedPowerLimit(_device, out uint limitMw) == 0 ||
                nvmlDeviceGetPowerManagementLimit(_device, out limitMw) == 0)
            {
                powerLimitWatts = limitMw / 1000.0;
            }

            int gfxClock = 0;
            if (nvmlDeviceGetClockInfo(_device, 0 /* NVML_CLOCK_GRAPHICS */, out uint gc) == 0)
            {
                gfxClock = (int)gc;
            }

            int memClock = 0;
            if (nvmlDeviceGetClockInfo(_device, 2 /* NVML_CLOCK_MEM */, out uint mc) == 0)
            {
                memClock = (int)mc;
            }

            int fanPct = 0;
            if (nvmlDeviceGetFanSpeed(_device, out uint fan) == 0)
            {
                fanPct = (int)fan;
            }

            string throttle = "None";
            if (nvmlDeviceGetCurrentClocksThrottleReasons(_device, out ulong reasons) == 0)
            {
                throttle = DecodeThrottleReasons(reasons);
            }

            return new GpuMetrics(
                Name: _gpuName,
                UtilizationPct: utilGpu,
                MemoryControllerPct: utilMem,
                VramUsedMb: vramUsedMb,
                VramTotalMb: vramTotalMb,
                TemperatureC: tempC,
                HotspotTempC: null,
                PowerWatts: powerWatts,
                PowerLimitWatts: powerLimitWatts,
                GraphicsClockMhz: gfxClock,
                MemoryClockMhz: memClock,
                FanSpeedPct: fanPct,
                ThrottleReason: throttle,
                IsAvailable: true);
        }
        catch
        {
            return GpuMetrics.Empty;
        }
    }

    private static string DecodeThrottleReasons(ulong mask)
    {
        var list = new List<string>(3);
        if ((mask & 0x0000000000000004UL) != 0) list.Add("PowerCap");
        if ((mask & 0x0000000000000008UL) != 0) list.Add("HwSlowdown");
        if ((mask & 0x0000000000000020UL) != 0) list.Add("SwThermal");
        if ((mask & 0x0000000000000040UL) != 0) list.Add("HwThermal");
        if ((mask & 0x0000000000000080UL) != 0) list.Add("HwPowerBrake");
        if (list.Count == 0)
        {
            return (mask & 0x0000000000000001UL) != 0 ? "Idle" : "None";
        }
        return string.Join(", ", list);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_initialized)
        {
            try { nvmlShutdown(); } catch { }
            _initialized = false;
            _device = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemoryV2
    {
        public uint Version;
        public ulong Total;
        public ulong Reserved;
        public ulong Free;
        public ulong Used;
    }

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlInit_v2();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlShutdown();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization utilization);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory memory);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetMemoryInfo_v2(IntPtr device, ref NvmlMemoryV2 memory);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensorType, out uint temp);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint powerMw);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetPowerManagementLimit(IntPtr device, out uint limitMw);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint limitMw);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetClockInfo(IntPtr device, int clockType, out uint clockMhz);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint speedPct);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr device, out ulong clocksThrottleReasons);
}
