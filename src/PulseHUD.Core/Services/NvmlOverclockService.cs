using System.Runtime.InteropServices;
using PulseHUD.Core.Config;

namespace PulseHUD.Core.Services;

public sealed record GpuTuningState(
    bool IsAvailable,
    bool ClockOffsetSupported,
    bool PowerLimitSupported,
    bool FanControlSupported,
    int CoreOffsetMhz,
    int CoreMinMhz,
    int CoreMaxMhz,
    int MemOffsetMhz,
    int MemMinMhz,
    int MemMaxMhz,
    int MemNvmlMultiplier,
    int PowerLimitWatts,
    int PowerDefaultWatts,
    int PowerMinWatts,
    int PowerMaxWatts,
    int ActiveClockCeilingMhz,
    int CurrentFanPct,
    int NumFans,
    string StatusMessage,
    int ActiveVfKneeVoltageMv = 0,
    int ActiveVfFlatTargetMhz = 0,
    string GpuName = ""
)
{
    public int PowerLimitPct => PowerDefaultWatts > 0
        ? (int)Math.Round(PowerLimitWatts * 100.0 / PowerDefaultWatts)
        : 100;

    public int PowerMinPct => PowerDefaultWatts > 0
        ? (int)Math.Ceiling(PowerMinWatts * 100.0 / PowerDefaultWatts)
        : 50;

    public int PowerMaxPct => PowerDefaultWatts > 0
        ? (int)Math.Floor(PowerMaxWatts * 100.0 / PowerDefaultWatts)
        : 100;

    public static readonly GpuTuningState Unavailable = new(
        false, false, false, false,
        0, -500, 500, 0, -1000, 3000, 2,
        0, 0, 0, 0, 0, 0, 0,
        "NVML unavailable");
}

public sealed record TuningApplyResult(bool Success, string Message);

/// <summary>
/// Native NVIDIA NVML GPU tuning & quick-overclock service (Blackwell / RTX 50-series compatible).
/// Uses nvmlDeviceSetClockOffsets (with legacy VF offset fallback), power limit, and fan control APIs.
/// Requires Administrator privileges to modify clocks/power/fan.
/// </summary>
public sealed class NvmlOverclockService : IDisposable
{
    private const uint NvmlClockOffsetV1 = 0x01000018; // sizeof(NvmlClockOffsetV1) = 24 | (1 << 24)
    private const int NvmlClockGraphics = 0;
    private const int NvmlClockMem = 2;
    private const int NvmlPstate0 = 0;

    private bool _initialized;
    private IntPtr _device;
    private bool _disposed;
    private string _gpuName = string.Empty;
    private int _activeClockCeilingMhz;
    private int _activeVfKneeVoltageMv;
    private int _activeVfFlatTargetMhz;
    private readonly NvApiVfCurveService _vfCurveService = new();

    public bool IsAvailable => _initialized && _device != IntPtr.Zero;
    public string GpuName => _gpuName;
    public bool IsRtx50Series => IsRtx50SeriesGpu(_gpuName);
    public bool IsPascal => IsPascalGpu(_gpuName);
    public int ActiveClockCeilingMhz => _activeClockCeilingMhz;
    public int ActiveVfKneeVoltageMv => _activeVfKneeVoltageMv;
    public int ActiveVfFlatTargetMhz => _activeVfFlatTargetMhz;

    public static bool IsRtx50SeriesGpu(string? gpuName) =>
        !string.IsNullOrWhiteSpace(gpuName) &&
        gpuName.Contains("RTX 50", StringComparison.OrdinalIgnoreCase);

    public static bool IsPascalGpu(string? gpuName) =>
        !string.IsNullOrWhiteSpace(gpuName) &&
        (gpuName.Contains("GTX 10", StringComparison.OrdinalIgnoreCase) ||
         gpuName.Contains("GT 10", StringComparison.OrdinalIgnoreCase) ||
         gpuName.Contains("TITAN X (Pascal)", StringComparison.OrdinalIgnoreCase) ||
         gpuName.Contains("TITAN Xp", StringComparison.OrdinalIgnoreCase));

    public NvmlOverclockService()
    {
        try
        {
            if (nvmlInit_v2() == 0)
            {
                _initialized = true;
                if (nvmlDeviceGetHandleByIndex_v2(0, out _device) != 0)
                {
                    _device = IntPtr.Zero;
                    nvmlShutdown();
                    _initialized = false;
                }
                else
                {
                    var nameBuf = new byte[96];
                    if (nvmlDeviceGetName(_device, nameBuf, (uint)nameBuf.Length) == 0)
                    {
                        int z = Array.IndexOf(nameBuf, (byte)0);
                        _gpuName = System.Text.Encoding.UTF8.GetString(nameBuf, 0, z >= 0 ? z : nameBuf.Length).Trim();
                    }
                }
            }
        }
        catch
        {
            _initialized = false;
            _device = IntPtr.Zero;
        }
    }

    public GpuTuningState QueryState()
    {
        if (!IsAvailable) return GpuTuningState.Unavailable;

        bool clkSupported = false;
        int coreCur = 0, coreMin = -500, coreMax = 500;
        int memCur = 0, memMin = -1000, memMax = 2000;

        // 1. Query unified NVML v12.5+ ClockOffsets API first (preferred on Blackwell / RTX 5090)
        try
        {
            var gpc = new NvmlClockOffsetV1Struct { Version = NvmlClockOffsetV1, Type = NvmlClockGraphics, Pstate = NvmlPstate0 };
            int rcGpc = nvmlDeviceGetClockOffsets(_device, ref gpc);
            if (rcGpc == 0)
            {
                clkSupported = true;
                coreCur = gpc.ClockOffsetMHz;
                if (gpc.MinClockOffsetMHz < gpc.MaxClockOffsetMHz)
                {
                    coreMin = gpc.MinClockOffsetMHz;
                    coreMax = gpc.MaxClockOffsetMHz;
                }
            }

            var mem = new NvmlClockOffsetV1Struct { Version = NvmlClockOffsetV1, Type = NvmlClockMem, Pstate = NvmlPstate0 };
            int rcMem = nvmlDeviceGetClockOffsets(_device, ref mem);
            if (rcMem == 0)
            {
                clkSupported = true;
                memCur = mem.ClockOffsetMHz;
                if (mem.MinClockOffsetMHz < mem.MaxClockOffsetMHz)
                {
                    memMin = mem.MinClockOffsetMHz;
                    memMax = mem.MaxClockOffsetMHz;
                }
            }
        }
        catch (EntryPointNotFoundException)
        {
            // Older driver — fall through to legacy VF offset APIs
        }

        if (!clkSupported)
        {
            try
            {
                if (nvmlDeviceGetGpcClkVfOffset(_device, out int legacyCore) == 0)
                {
                    clkSupported = true;
                    coreCur = legacyCore;
                }
                if (nvmlDeviceGetGpcClkMinMaxVfOffset(_device, out int cMin, out int cMax) == 0 && cMin < cMax)
                {
                    coreMin = cMin;
                    coreMax = cMax;
                }
                if (nvmlDeviceGetMemClkVfOffset(_device, out int legacyMem) == 0)
                {
                    clkSupported = true;
                    memCur = legacyMem;
                }
                if (nvmlDeviceGetMemClkMinMaxVfOffset(_device, out int mMin, out int mMax) == 0 && mMin < mMax)
                {
                    memMin = mMin;
                    memMax = mMax;
                }
            }
            catch { }
        }

        // Determine NVML -> Afterburner memory scale factor:
        // On RTX 5090 GDDR7 (and GDDR6X), NVML reports effective MT/s bounds (-2000..+6000),
        // which is 2x MSI Afterburner's MHz slider (-1000..+3000, where +2000 MHz = +4 Gbps: 28 -> 32 Gbps).
        int memMultiplier = DetermineMemNvmlMultiplier(memMax);
        int abMemCur = memCur / memMultiplier;
        int abMemMin = memMin / memMultiplier;
        int abMemMax = memMax / memMultiplier;

        // Clamp UI slider bounds to sane interactive ranges while respecting hardware bounds
        coreMin = Math.Max(coreMin, -1000);
        coreMax = Math.Min(coreMax, 1000);
        abMemMin = Math.Max(abMemMin, -2000);
        abMemMax = Math.Min(abMemMax, 3000);

        // 2. Power limit constraints
        bool powerSupported = false;
        int pwrCur = 0, pwrDef = 0, pwrMin = 0, pwrMax = 0;
        try
        {
            if (nvmlDeviceGetPowerManagementLimit(_device, out uint curMw) == 0)
                pwrCur = (int)Math.Round(curMw / 1000.0);
            if (nvmlDeviceGetPowerManagementDefaultLimit(_device, out uint defMw) == 0)
                pwrDef = (int)Math.Round(defMw / 1000.0);
            if (nvmlDeviceGetPowerManagementLimitConstraints(_device, out uint minMw, out uint maxMw) == 0)
            {
                pwrMin = (int)Math.Round(minMw / 1000.0);
                pwrMax = (int)Math.Round(maxMw / 1000.0);
                powerSupported = pwrMax > pwrMin;
            }
            if (pwrDef <= 0) pwrDef = pwrCur;
        }
        catch { }

        // 3. Fans
        int numFans = 0;
        int curFan = 0;
        bool fanSupported = false;
        try
        {
            if (nvmlDeviceGetNumFans(_device, out uint fans) == 0 && fans > 0)
            {
                numFans = (int)fans;
                fanSupported = true;
            }
            if (nvmlDeviceGetFanSpeed(_device, out uint speed) == 0)
            {
                curFan = (int)speed;
                if (numFans == 0) { numFans = 1; fanSupported = true; }
            }
        }
        catch { }

        string vfStr = _activeVfKneeVoltageMv > 0
            ? $" · VF Flat {_activeVfKneeVoltageMv}mV->{_activeVfFlatTargetMhz}MHz"
            : "";
        string capStr = _activeClockCeilingMhz > 0 ? $" · Cap {_activeClockCeilingMhz}MHz" : "";
        string status = clkSupported || powerSupported
            ? $"NVML Ready · Core {coreCur:+#;-#;0} MHz{vfStr}{capStr} · VRAM {abMemCur:+#;-#;0} MHz (NVML {memCur:+#;-#;0}) · Power {pwrCur}W (Max {pwrMax}W)"
            : "NVML tuning APIs not exposed by driver";

        return new GpuTuningState(
            IsAvailable: true,
            ClockOffsetSupported: clkSupported,
            PowerLimitSupported: powerSupported,
            FanControlSupported: fanSupported,
            CoreOffsetMhz: coreCur,
            CoreMinMhz: coreMin,
            CoreMaxMhz: coreMax,
            MemOffsetMhz: abMemCur,
            MemMinMhz: abMemMin,
            MemMaxMhz: abMemMax,
            MemNvmlMultiplier: memMultiplier,
            PowerLimitWatts: pwrCur,
            PowerDefaultWatts: pwrDef,
            PowerMinWatts: pwrMin,
            PowerMaxWatts: pwrMax,
            ActiveClockCeilingMhz: _activeClockCeilingMhz,
            CurrentFanPct: curFan,
            NumFans: numFans,
            StatusMessage: status,
            ActiveVfKneeVoltageMv: _activeVfKneeVoltageMv,
            ActiveVfFlatTargetMhz: _activeVfFlatTargetMhz,
            GpuName: _gpuName);
    }

    public TuningApplyResult ApplyProfile(GpuOcProfile profile)
    {
        if (!IsAvailable)
            return new TuningApplyResult(false, "NVML GPU handle unavailable.");

        var state = QueryState();
        var notes = new List<string>();
        bool anyFailure = false;

        int safeCore = ClampOffset(profile.CoreOffsetMhz, state.CoreMinMhz, state.CoreMaxMhz);
        int safeAbMem = ClampOffset(profile.MemOffsetMhz, state.MemMinMhz, state.MemMaxMhz);
        int nvmlMem = ToNvmlMemOffset(safeAbMem, state.MemNvmlMultiplier);
        bool isPerPointVf = profile.VfKneeVoltageMv > 0;

        // If transitioning off a per-point V/F curve back to Stock or uniform NVML OC, clear NvAPI per-point deltas FIRST
        if (!isPerPointVf && (_activeVfKneeVoltageMv > 0 || (safeCore == 0 && safeAbMem == 0 && profile.ClockCeilingMhz == 0)))
        {
            if (_vfCurveService.IsAvailable)
            {
                _vfCurveService.ResetCurve();
            }
            _activeVfKneeVoltageMv = 0;
            _activeVfFlatTargetMhz = 0;
        }

        // 1. Apply NVML Memory (and Core if not Per-Point V/F) offsets FIRST
        // CRITICAL ORDERING: NVML must run BEFORE NvAPI SetControl(0x0733E009), because calling NVML after NvAPI wipes custom V/F curves!
        if (state.ClockOffsetSupported)
        {
            if (!isPerPointVf)
            {
                int rcCore = SetClockOffset(NvmlClockGraphics, safeCore);
                if (rcCore != 0)
                {
                    anyFailure = true;
                    notes.Add($"Core OC failed ({DecodeNvmlError(rcCore)})");
                }
                else
                {
                    notes.Add($"Core {safeCore:+#;-#;0}MHz");
                }
            }

            int rcMem = SetClockOffset(NvmlClockMem, nvmlMem);
            if (rcMem != 0)
            {
                anyFailure = true;
                notes.Add($"VRAM OC failed ({DecodeNvmlError(rcMem)})");
            }
            else
            {
                notes.Add($"VRAM {safeAbMem:+#;-#;0}MHz (+{nvmlMem / 1000.0:F1}Gbps)");
            }
        }

        // 1b. Apply or reset Flat-Top Clock Ceiling (always unlock NVML clocks when using NvAPI per-point V/F!)
        if (!isPerPointVf && profile.ClockCeilingMhz > 0)
        {
            uint capMax = (uint)Math.Clamp(profile.ClockCeilingMhz, 1200, 3400);
            uint capMin = (uint)Math.Clamp(profile.ClockFloorMhz, 0, (int)capMax);
            int rcCap = TrySetClockCeiling(capMin, capMax);
            if (rcCap != 0)
            {
                anyFailure = true;
                notes.Add($"Clock Cap failed ({DecodeNvmlError(rcCap)})");
            }
            else
            {
                _activeClockCeilingMhz = (int)capMax;
                notes.Add($"Cap {capMax}MHz");
            }
        }
        else
        {
            int rcReset = TryResetClockCeiling();
            if (rcReset == 0)
            {
                _activeClockCeilingMhz = 0;
            }
        }

        // 2. Apply Power Limit (exact Max Watts when UseMaxPower is true)
        if (state.PowerLimitSupported && state.PowerDefaultWatts > 0)
        {
            int targetWatts = profile.UseMaxPower
                ? state.PowerMaxWatts
                : (int)Math.Round(state.PowerDefaultWatts * (profile.PowerLimitPct / 100.0));
            targetWatts = Math.Clamp(targetWatts, state.PowerMinWatts, state.PowerMaxWatts);
            int rcPwr = nvmlDeviceSetPowerManagementLimit(_device, (uint)(targetWatts * 1000));
            if (rcPwr != 0)
            {
                anyFailure = true;
                notes.Add($"Power limit failed ({DecodeNvmlError(rcPwr)})");
            }
            else
            {
                int actualWatts = nvmlDeviceGetPowerManagementLimit(_device, out uint readbackMw) == 0
                    ? (int)Math.Round(readbackMw / 1000.0)
                    : targetWatts;
                notes.Add(profile.UseMaxPower ? $"Power MAX ({actualWatts}W)" : $"Power {actualWatts}W");
            }
        }

        // 3. Apply Fan Control (Auto or Manual %)
        if (state.FanControlSupported && state.NumFans > 0)
        {
            int fanErr = 0;
            for (uint i = 0; i < state.NumFans; i++)
            {
                int rc = profile.AutoFan
                    ? TrySetDefaultFan(i)
                    : TrySetManualFan(i, (uint)Math.Clamp(profile.ManualFanPct, 30, 100));
                if (rc != 0 && fanErr == 0) fanErr = rc;
            }

            if (fanErr != 0)
            {
                notes.Add($"Fan note ({DecodeNvmlError(fanErr)})");
            }
            else
            {
                notes.Add(profile.AutoFan ? "Fan Auto" : $"Fan {Math.Clamp(profile.ManualFanPct, 30, 100)}%");
            }
        }

        // 4. Apply NvAPI Per-Point V/F Curve LAST (after NVML VRAM/Power/Clock-Unlock)
        if (isPerPointVf)
        {
            var vfRes = profile.VfTaperHighShiftMhz > 0
                ? _vfCurveService.ApplyTaperCurve(profile.VfKneeVoltageMv, safeCore, profile.VfTaperHighShiftMhz)
                : _vfCurveService.ApplyFlatTopCurve(profile.VfKneeVoltageMv, safeCore);
            if (!vfRes.Success)
            {
                anyFailure = true;
                _activeVfKneeVoltageMv = 0;
                _activeVfFlatTargetMhz = 0;
                notes.Insert(0, vfRes.Message);
            }
            else
            {
                _activeVfKneeVoltageMv = vfRes.KneeVoltageMv;
                _activeVfFlatTargetMhz = vfRes.FlatTargetMhz;
                notes.Insert(0, vfRes.Message);
            }
        }

        return new TuningApplyResult(!anyFailure, string.Join(" · ", notes));
    }

    public TuningApplyResult ResetToStock()
    {
        return ApplyProfile(new GpuOcProfile
        {
            Name = "Stock",
            CoreOffsetMhz = 0,
            MemOffsetMhz = 0,
            PowerLimitPct = 100,
            AutoFan = true,
            ManualFanPct = 50
        });
    }

    /// <summary>
    /// Resets GPU to Stock with retry + NVML handle re-initialization if a WDDM TDR returned GPU_IS_LOST (15).
    /// </summary>
    public TuningApplyResult ResetToStockWithRetry(int maxAttempts = 8, int delayMs = 600)
    {
        TuningApplyResult last = new(false, "Not attempted");
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            last = ResetToStock();
            if (last.Success)
            {
                var st = QueryState();
                if (st.CoreOffsetMhz == 0 && st.MemOffsetMhz == 0 && st.ActiveClockCeilingMhz == 0)
                    return last;
            }

            // Re-initialize NVML in case TDR invalidated the handle (NVML_ERROR_GPU_IS_LOST / DRIVER_NOT_LOADED)
            try
            {
                if (_initialized) { nvmlShutdown(); _initialized = false; _device = IntPtr.Zero; }
                if (nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out _device) == 0)
                {
                    _initialized = true;
                }
            }
            catch { }

            Thread.Sleep(delayMs);
        }
        return last;
    }

    public static int ClampOffset(int requested, int min, int max)
    {
        if (min > max) return 0;
        return Math.Clamp(requested, min, max);
    }

    public static int DetermineMemNvmlMultiplier(int rawNvmlMemMaxMhz)
    {
        return rawNvmlMemMaxMhz >= 4000 ? 2 : 1;
    }

    public static int ToNvmlMemOffset(int afterburnerMemMhz, int multiplier)
    {
        return afterburnerMemMhz * Math.Max(1, multiplier);
    }

    /// <summary>
    /// Reconciles the saved ActiveOcProfileName against the real live driver state on startup
    /// so the HUD badge and Tray checkmark never claim an OC profile is active when the GPU is at Stock.
    /// </summary>
    public static string ReconcileActiveProfileName(string savedName, GpuTuningState liveState, IReadOnlyList<GpuOcProfile> profiles)
    {
        if (!liveState.IsAvailable) return savedName;

        bool driverIsStock = liveState.CoreOffsetMhz == 0 &&
                             liveState.MemOffsetMhz == 0 &&
                             liveState.ActiveClockCeilingMhz == 0 &&
                             liveState.ActiveVfKneeVoltageMv == 0 &&
                             (liveState.PowerDefaultWatts <= 0 || liveState.PowerLimitWatts <= liveState.PowerDefaultWatts);

        if (driverIsStock)
        {
            return "Stock";
        }

        // If the saved profile is a per-point V/F curve and VRAM + power are active, keep it
        var saved = profiles.FirstOrDefault(p => p.Name.Equals(savedName, StringComparison.OrdinalIgnoreCase));
        if (saved != null && saved.VfKneeVoltageMv > 0 && saved.MemOffsetMhz == liveState.MemOffsetMhz)
        {
            return saved.Name;
        }

        // If the saved profile matches current core & mem offsets, keep it
        if (saved != null && saved.CoreOffsetMhz == liveState.CoreOffsetMhz && saved.MemOffsetMhz == liveState.MemOffsetMhz)
        {
            return saved.Name;
        }

        // Otherwise match any known profile with identical core & mem offsets
        var match = profiles.FirstOrDefault(p => p.CoreOffsetMhz == liveState.CoreOffsetMhz && p.MemOffsetMhz == liveState.MemOffsetMhz);
        return match?.Name ?? savedName;
    }

    private int SetClockOffset(int clockType, int offsetMhz)
    {
        try
        {
            var req = new NvmlClockOffsetV1Struct
            {
                Version = NvmlClockOffsetV1,
                Type = clockType,
                Pstate = NvmlPstate0,
                ClockOffsetMHz = offsetMhz
            };
            int rc = nvmlDeviceSetClockOffsets(_device, ref req);
            if (rc == 0) return 0;
            if (rc != 3 /* NOT_SUPPORTED */ && rc != 2 /* INVALID_ARGUMENT */) return rc;
        }
        catch (EntryPointNotFoundException) { }

        try
        {
            return clockType == NvmlClockGraphics
                ? nvmlDeviceSetGpcClkVfOffset(_device, offsetMhz)
                : nvmlDeviceSetMemClkVfOffset(_device, offsetMhz);
        }
        catch
        {
            return 3; // NOT_SUPPORTED
        }
    }

    private int TrySetManualFan(uint fanIdx, uint speedPct)
    {
        try { return nvmlDeviceSetFanSpeed_v2(_device, fanIdx, speedPct); }
        catch { return 3; }
    }

    private int TrySetDefaultFan(uint fanIdx)
    {
        try { return nvmlDeviceSetDefaultFanSpeed_v2(_device, fanIdx); }
        catch { return 3; }
    }

    private int TrySetClockCeiling(uint minMhz, uint maxMhz)
    {
        try { return nvmlDeviceSetGpuLockedClocks(_device, minMhz, maxMhz); }
        catch { return 3; }
    }

    private int TryResetClockCeiling()
    {
        try { return nvmlDeviceResetGpuLockedClocks(_device); }
        catch { return 3; }
    }

    private static string DecodeNvmlError(int code) => code switch
    {
        0 => "OK",
        2 => "Invalid Argument",
        3 => "Not Supported",
        4 => "Admin Required (No Permission)",
        12 => "Driver Not Loaded",
        _ => $"NVML Error {code}"
    };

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
    private struct NvmlClockOffsetV1Struct
    {
        public uint Version;
        public int Type;
        public int Pstate;
        public int ClockOffsetMHz;
        public int MinClockOffsetMHz;
        public int MaxClockOffsetMHz;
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
    private static extern int nvmlDeviceGetClockOffsets(IntPtr device, ref NvmlClockOffsetV1Struct info);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceSetClockOffsets(IntPtr device, ref NvmlClockOffsetV1Struct info);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetGpcClkVfOffset(IntPtr device, out int offset);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceSetGpcClkVfOffset(IntPtr device, int offset);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetGpcClkMinMaxVfOffset(IntPtr device, out int minOffset, out int maxOffset);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetMemClkVfOffset(IntPtr device, out int offset);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceSetMemClkVfOffset(IntPtr device, int offset);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetMemClkMinMaxVfOffset(IntPtr device, out int minOffset, out int maxOffset);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetPowerManagementLimit(IntPtr device, out uint limitMw);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetPowerManagementDefaultLimit(IntPtr device, out uint defaultLimitMw);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetPowerManagementLimitConstraints(IntPtr device, out uint minLimitMw, out uint maxLimitMw);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceSetPowerManagementLimit(IntPtr device, uint limitMw);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetNumFans(IntPtr device, out uint numFans);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint speedPct);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceSetFanSpeed_v2(IntPtr device, uint fan, uint speedPct);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceSetDefaultFanSpeed_v2(IntPtr device, uint fan);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceSetGpuLockedClocks(IntPtr device, uint minGpuClockMHz, uint maxGpuClockMHz);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceResetGpuLockedClocks(IntPtr device);
}
