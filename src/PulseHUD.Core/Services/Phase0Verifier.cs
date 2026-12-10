using System.Runtime.InteropServices;
using PulseHUD.Core.Config;

namespace PulseHUD.Core.Services;

/// <summary>
/// Phase 0: verifies on real hardware that each NVML tuning control does what PulseHUD assumes,
/// by applying small, safe values and reading back both the driver state and the real clocks under load.
/// Always ends with the GPU reset to stock.
/// </summary>
public sealed class Phase0Verifier
{
    private const uint ClockOffsetV1 = 0x01000018;
    private const int ClockGraphics = 0;
    private const int ClockMem = 2;

    private readonly Action<string> _log;
    private IntPtr _dev;

    public Phase0Verifier(Action<string> log) => _log = log;

    public void Run()
    {
        _log("=== PulseHUD Phase 0 Hardware Verification ===");
        _log($"Time: {DateTimeOffset.Now:O}");
        _log($"Elevated: {IsElevated()}");

        int rc = nvmlInit_v2();
        if (rc != 0) { _log($"FATAL nvmlInit_v2 rc={rc}"); return; }
        rc = nvmlDeviceGetHandleByIndex_v2(0, out _dev);
        if (rc != 0) { _log($"FATAL nvmlDeviceGetHandleByIndex rc={rc}"); return; }

        _log("");
        _log("--- [0] Initial driver state (what is ACTUALLY applied right now) ---");
        LogDriverState("initial");

        using var load = new CudaLoadGenerator();
        try
        {
            // [1] Stock baseline
            _log("");
            _log("--- [1] Reset to stock, then baseline under load ---");
            ResetAll();
            LogDriverState("after reset");

            if (!load.Start(CudaLoadGenerator.LoadLevel.Light))
            {
                _log($"FATAL CUDA load generator failed: {load.Error}");
                return;
            }
            var light0 = Sample("stock / light load");
            load.SetLevel(CudaLoadGenerator.LoadLevel.Heavy);
            var heavy0 = Sample("stock / heavy load");
            load.SetLevel(CudaLoadGenerator.LoadLevel.Light);

            // [2] Core offset
            _log("");
            _log("--- [2] Core offset +90 MHz (P0) under light load ---");
            int rcCore = SetOffset(ClockGraphics, 0, 90);
            _log($"set core +90 rc={rcCore} ({Decode(rcCore)})  readback={ReadOffset(ClockGraphics, 0)}");
            var lightCore = Sample("core +90 / light load");
            _log($"RESULT core: stock max {light0.MaxGfx} MHz -> +90 max {lightCore.MaxGfx} MHz (delta {lightCore.MaxGfx - light0.MaxGfx:+#;-#;0})");
            SetOffset(ClockGraphics, 0, 0);

            // [3] Memory offset units
            _log("");
            _log("--- [3] Memory offset raw NVML +1000 under load (determines Afterburner unit mapping) ---");
            int loadPstate = heavy0.Pstate;
            int rcMem0 = SetOffset(ClockMem, 0, 1000);
            _log($"set mem raw +1000 @P0 rc={rcMem0} ({Decode(rcMem0)})  readback={ReadOffset(ClockMem, 0)}");
            load.SetLevel(CudaLoadGenerator.LoadLevel.Heavy);
            var heavyMem = Sample("mem raw +1000 @P0 / heavy load");
            int memDelta = heavyMem.MaxMem - heavy0.MaxMem;
            _log($"RESULT mem: stock {heavy0.MaxMem} MHz -> {heavyMem.MaxMem} MHz (delta {memDelta:+#;-#;0}) while in P{heavyMem.Pstate}");
            if (memDelta >= 400 && memDelta <= 600)
                _log("RESULT mem units: raw NVML offset = 2x reported MHz  ==> Afterburner +X == NVML +2X  (PulseHUD mapping CORRECT)");
            else if (memDelta >= 900 && memDelta <= 1100)
                _log("RESULT mem units: raw NVML offset = 1x reported MHz  ==> PulseHUD mapping WRONG (doubling)");
            else
                _log($"RESULT mem units: INCONCLUSIVE (delta {memDelta}, load P-state P{heavyMem.Pstate})");

            if (loadPstate != 0)
            {
                _log($"NOTE: CUDA load ran in P{loadPstate}, not P0. Testing offset on that P-state too.");
                SetOffset(ClockMem, 0, 0);
                int rcMemP = SetOffset(ClockMem, loadPstate, 1000);
                _log($"set mem raw +1000 @P{loadPstate} rc={rcMemP} ({Decode(rcMemP)})  readback={ReadOffset(ClockMem, loadPstate)}");
                var heavyMemP = Sample($"mem raw +1000 @P{loadPstate} / heavy load");
                _log($"RESULT mem @P{loadPstate}: {heavy0.MaxMem} -> {heavyMemP.MaxMem} MHz (delta {heavyMemP.MaxMem - heavy0.MaxMem:+#;-#;0})");
                SetOffset(ClockMem, loadPstate, 0);
            }
            SetOffset(ClockMem, 0, 0);
            load.SetLevel(CudaLoadGenerator.LoadLevel.Light);

            // [4] Clock ceiling
            _log("");
            _log("--- [4] Locked clocks (210..2400 MHz) under light load ---");
            int rcLock = nvmlDeviceSetGpuLockedClocks(_dev, 210, 2400);
            _log($"set locked clocks 210..2400 rc={rcLock} ({Decode(rcLock)})");
            var lightCap = Sample("cap 2400 / light load");
            _log($"RESULT cap: max gfx {lightCap.MaxGfx} MHz (expected <= ~2415)");
            int rcUnlock = nvmlDeviceResetGpuLockedClocks(_dev);
            _log($"reset locked clocks rc={rcUnlock} ({Decode(rcUnlock)})");
            var lightUncap = Sample("uncapped again / light load");
            _log($"RESULT uncap: max gfx {lightUncap.MaxGfx} MHz (expected ~{light0.MaxGfx})");

            // [5] Power limit
            _log("");
            _log("--- [5] Power limit ---");
            nvmlDeviceGetPowerManagementLimitConstraints(_dev, out uint minMw, out uint maxMw);
            nvmlDeviceGetPowerManagementDefaultLimit(_dev, out uint defMw);
            int rcPwr = nvmlDeviceSetPowerManagementLimit(_dev, maxMw);
            nvmlDeviceGetPowerManagementLimit(_dev, out uint nowMw);
            _log($"constraints {minMw / 1000}..{maxMw / 1000} W, default {defMw / 1000} W; set {maxMw / 1000} W rc={rcPwr} ({Decode(rcPwr)}) readback={nowMw / 1000} W");
            nvmlDeviceSetPowerManagementLimit(_dev, defMw);
            nvmlDeviceGetPowerManagementLimit(_dev, out nowMw);
            _log($"restored default -> readback {nowMw / 1000} W");

            load.Stop();
        }
        finally
        {
            load.Stop();
        }

        // [6] Exercise PulseHUD's own ApplyProfile with the user's Smart UV profile (idle only, no load), then reset.
        _log("");
        _log("--- [6] PulseHUD NvmlOverclockService.ApplyProfile(Smart UV) at idle, readback, reset ---");
        using (var svc = new NvmlOverclockService())
        {
            var smartUv = OverlayConfig.CreateDefaultOcProfiles().First(p => p.Name == "Smart UV");
            var res = svc.ApplyProfile(smartUv);
            _log($"ApplyProfile(Smart UV) success={res.Success} msg='{res.Message}'");
            LogDriverState("after ApplyProfile(Smart UV)");
            var reset = svc.ResetToStock();
            _log($"ResetToStock success={reset.Success} msg='{reset.Message}'");
        }

        // [7] Final
        _log("");
        _log("--- [7] Final state (must be stock) ---");
        nvmlDeviceResetGpuLockedClocks(_dev);
        LogDriverState("final");
        _log("=== Phase 0 complete ===");
        nvmlShutdown();
    }

    private void ResetAll()
    {
        SetOffset(ClockGraphics, 0, 0);
        SetOffset(ClockMem, 0, 0);
        nvmlDeviceResetGpuLockedClocks(_dev);
        if (nvmlDeviceGetPowerManagementDefaultLimit(_dev, out uint defMw) == 0)
            nvmlDeviceSetPowerManagementLimit(_dev, defMw);
    }

    private void LogDriverState(string label)
    {
        var core = ReadOffset(ClockGraphics, 0);
        var mem = ReadOffset(ClockMem, 0);
        nvmlDeviceGetPowerManagementLimit(_dev, out uint pwr);
        nvmlDeviceGetPerformanceState(_dev, out int ps);
        nvmlDeviceGetClockInfo(_dev, ClockGraphics, out uint g);
        nvmlDeviceGetClockInfo(_dev, ClockMem, out uint m);
        _log($"[{label}] coreOffset={core}  memOffsetRaw={mem}  powerLimit={pwr / 1000}W  P{ps}  gfx={g}MHz mem={m}MHz");
    }

    private readonly record struct SampleResult(int MaxGfx, int AvgGfx, int MaxMem, int Pstate, double AvgPowerW, string Reasons);

    private SampleResult Sample(string label)
    {
        Thread.Sleep(3500);
        int maxG = 0, maxM = 0, n = 0, ps = -1;
        long sumG = 0;
        double sumP = 0;
        ulong reasonsOr = 0;
        for (int i = 0; i < 12; i++)
        {
            nvmlDeviceGetClockInfo(_dev, ClockGraphics, out uint g);
            nvmlDeviceGetClockInfo(_dev, ClockMem, out uint m);
            nvmlDeviceGetPowerUsage(_dev, out uint mw);
            nvmlDeviceGetPerformanceState(_dev, out int p);
            if (nvmlDeviceGetCurrentClocksThrottleReasons(_dev, out ulong r) == 0) reasonsOr |= r;
            maxG = Math.Max(maxG, (int)g);
            maxM = Math.Max(maxM, (int)m);
            sumG += g;
            sumP += mw / 1000.0;
            ps = p;
            n++;
            Thread.Sleep(250);
        }
        var res = new SampleResult(maxG, (int)(sumG / n), maxM, ps, sumP / n, DecodeReasons(reasonsOr));
        _log($"  sample '{label}': gfx max {res.MaxGfx} / avg {res.AvgGfx} MHz | mem {res.MaxMem} MHz | P{res.Pstate} | {res.AvgPowerW:F0} W | limits: {res.Reasons}");
        return res;
    }

    private int SetOffset(int clockType, int pstate, int mhz)
    {
        var s = new ClockOffset { Version = ClockOffsetV1, Type = clockType, Pstate = pstate, ClockOffsetMHz = mhz };
        return nvmlDeviceSetClockOffsets(_dev, ref s);
    }

    private string ReadOffset(int clockType, int pstate)
    {
        var s = new ClockOffset { Version = ClockOffsetV1, Type = clockType, Pstate = pstate };
        int rc = nvmlDeviceGetClockOffsets(_dev, ref s);
        return rc == 0 ? $"{s.ClockOffsetMHz:+#;-#;0} (range {s.MinClockOffsetMHz}..{s.MaxClockOffsetMHz})" : $"rc{rc}";
    }

    private static string Decode(int rc) => rc switch
    {
        0 => "OK",
        2 => "INVALID_ARGUMENT",
        3 => "NOT_SUPPORTED",
        4 => "NO_PERMISSION",
        15 => "GPU_IS_LOST",
        _ => $"err{rc}"
    };

    private static string DecodeReasons(ulong mask)
    {
        var l = new List<string>();
        if ((mask & 0x1) != 0) l.Add("Idle");
        if ((mask & 0x4) != 0) l.Add("PowerCap");
        if ((mask & 0x8) != 0) l.Add("HwSlowdown");
        if ((mask & 0x20) != 0) l.Add("SwThermal");
        if ((mask & 0x40) != 0) l.Add("HwThermal");
        if ((mask & 0x100) != 0) l.Add("DisplayClock");
        return l.Count == 0 ? "none (voltage/boost bin)" : string.Join(",", l);
    }

    private static bool IsElevated()
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClockOffset
    {
        public uint Version;
        public int Type;
        public int Pstate;
        public int ClockOffsetMHz;
        public int MinClockOffsetMHz;
        public int MaxClockOffsetMHz;
    }

    [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] private static extern int nvmlShutdown();
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetClockOffsets(IntPtr device, ref ClockOffset info);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceSetClockOffsets(IntPtr device, ref ClockOffset info);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetClockInfo(IntPtr device, int type, out uint mhz);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPerformanceState(IntPtr device, out int pstate);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint mw);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerManagementLimit(IntPtr device, out uint mw);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerManagementDefaultLimit(IntPtr device, out uint mw);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerManagementLimitConstraints(IntPtr device, out uint minMw, out uint maxMw);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceSetPowerManagementLimit(IntPtr device, uint mw);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceSetGpuLockedClocks(IntPtr device, uint minMhz, uint maxMhz);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceResetGpuLockedClocks(IntPtr device);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr device, out ulong reasons);
}
