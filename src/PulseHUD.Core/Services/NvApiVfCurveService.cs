using System.Runtime.InteropServices;

namespace PulseHUD.Core.Services;

public sealed record VfPointSample(int Index, double VoltageMv, double BaseFreqMhz, double CurrentFreqMhz, double DeltaMhz);

public sealed record VfFlatTopPlan(
    int KneeIndex,
    double KneeVoltageMv,
    double KneeBaseFreqMhz,
    int FlatTargetMhz,
    int[] PerPointDeltaMhz);

public sealed record VfApplyResult(
    bool Success,
    int KneeVoltageMv,
    int FlatTargetMhz,
    int PointCount,
    string Message);

/// <summary>
/// Native Windows C# P/Invoke controller for NVIDIA Blackwell / RTX 50-series per-point V/F curves
/// via nvapi64.dll (ClockClientClkVfPointsGetStatus 0x21537AD4, GetControl 0x23F1B133, SetControl 0x0733E009).
/// Enforces strict monotonic GPU core domain extraction so auxiliary points (e.g. pt[127]) are never modified.
/// </summary>
public sealed class NvApiVfCurveService
{
    private const uint IdInitialize = 0x0150E828;
    private const uint IdEnumPhysicalGpus = 0xE5AC921F;
    private const uint IdGetFullName = 0xCEEE8E9F;
    private const uint IdGetClockBoostMask = 0x507B4B59;
    private const uint IdVfPointsGetStatus = 0x21537AD4;
    private const uint IdVfPointsGetControl = 0x23F1B133;
    private const uint IdVfPointsSetControl = 0x0733E009;

    private const int StatusStructSize = 0x1C28;
    private const int ControlStructSize = 0x2420;
    private const int MaxPoints = 128;

    private readonly object _gate = new();
    private bool _initAttempted;
    private bool _available;
    private IntPtr _gpuHandle;
    private int _clockScale = 1;
    private string _gpuName = string.Empty;
    private CallBufDelegate? _fnStatus;
    private CallBufDelegate? _fnGetCtrl;
    private CallBufDelegate? _fnSetCtrl;
    private CallBufDelegate? _fnMask;

    public int ClockScale
    {
        get
        {
            EnsureInitialized();
            return _clockScale;
        }
    }

    public bool IsAvailable
    {
        get
        {
            EnsureInitialized();
            return _available;
        }
    }

    private void EnsureInitialized()
    {
        if (_initAttempted) return;
        lock (_gate)
        {
            if (_initAttempted) return;
            _initAttempted = true;
            try
            {
                IntPtr pInit = nvapi_QueryInterface(IdInitialize);
                IntPtr pEnum = nvapi_QueryInterface(IdEnumPhysicalGpus);
                IntPtr pStat = nvapi_QueryInterface(IdVfPointsGetStatus);
                IntPtr pGetC = nvapi_QueryInterface(IdVfPointsGetControl);
                IntPtr pSetC = nvapi_QueryInterface(IdVfPointsSetControl);
                IntPtr pMask = nvapi_QueryInterface(IdGetClockBoostMask);

                if (pInit == IntPtr.Zero || pEnum == IntPtr.Zero || pStat == IntPtr.Zero ||
                    pGetC == IntPtr.Zero || pSetC == IntPtr.Zero)
                {
                    return;
                }

                var init = Marshal.GetDelegateForFunctionPointer<InitDelegate>(pInit);
                var enumGpus = Marshal.GetDelegateForFunctionPointer<EnumGpusDelegate>(pEnum);

                if (init() != 0) return;

                var handles = new IntPtr[64];
                if (enumGpus(handles, out uint count) != 0 || count == 0 || handles[0] == IntPtr.Zero)
                    return;

                _gpuHandle = handles[0];
                _fnStatus = Marshal.GetDelegateForFunctionPointer<CallBufDelegate>(pStat);
                _fnGetCtrl = Marshal.GetDelegateForFunctionPointer<CallBufDelegate>(pGetC);
                _fnSetCtrl = Marshal.GetDelegateForFunctionPointer<CallBufDelegate>(pSetC);
                _fnMask = pMask != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<CallBufDelegate>(pMask) : null;

                // Detect Pascal (GTX 10-series / TITAN X Pascal / TITAN Xp) which reports GPC2CLK (2x actual GPU clock)
                IntPtr pName = nvapi_QueryInterface(IdGetFullName);
                if (pName != IntPtr.Zero)
                {
                    try
                    {
                        var getName = Marshal.GetDelegateForFunctionPointer<GetFullNameDelegate>(pName);
                        var nameBuf = new byte[64];
                        if (getName(_gpuHandle, nameBuf) == 0)
                        {
                            int z = Array.IndexOf(nameBuf, (byte)0);
                            _gpuName = System.Text.Encoding.ASCII.GetString(nameBuf, 0, z >= 0 ? z : nameBuf.Length).Trim();
                            if (NvmlOverclockService.IsPascalGpu(_gpuName))
                            {
                                _clockScale = 2;
                            }
                        }
                    }
                    catch { }
                }

                _available = true;
            }
            catch
            {
                _available = false;
                _gpuHandle = IntPtr.Zero;
            }
        }
    }

    /// <summary>
    /// Pure, hardware-independent computation of a flat-top V/F curve plan:
    /// all points with voltage &lt;= knee get +lowShiftMhz, and all points above the knee are flattened
    /// to snap(baseFreq(knee) + lowShiftMhz, binStepMhz), safely clamped to [-1000, +1000] MHz.
    /// </summary>
    public static VfFlatTopPlan ComputeFlatTopPlan(
        IReadOnlyList<VfPointSample> monotonicCorePoints,
        int targetVoltageMv,
        int lowShiftMhz,
        double binStepMhz = 15.0)
    {
        if (monotonicCorePoints == null || monotonicCorePoints.Count == 0)
            throw new ArgumentException("At least one monotonic core V/F point is required.", nameof(monotonicCorePoints));

        int clampedShift = Math.Clamp(lowShiftMhz, -500, 1000);
        double step = binStepMhz > 0 ? binStepMhz : 15.0;
        int kneePos = 0;
        double bestDiff = double.MaxValue;
        for (int i = 0; i < monotonicCorePoints.Count; i++)
        {
            double diff = Math.Abs(monotonicCorePoints[i].VoltageMv - targetVoltageMv);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                kneePos = i;
            }
        }

        var knee = monotonicCorePoints[kneePos];
        int flatTargetMhz = (int)Math.Round(Math.Round((knee.BaseFreqMhz + clampedShift) / step) * step);

        var deltas = new int[monotonicCorePoints.Count];
        for (int i = 0; i < monotonicCorePoints.Count; i++)
        {
            var pt = monotonicCorePoints[i];
            double desired = pt.VoltageMv <= knee.VoltageMv
                ? clampedShift
                : flatTargetMhz - pt.BaseFreqMhz;
            desired = Math.Clamp(desired, -1000.0, 1000.0);
            deltas[i] = (int)Math.Round(desired);
        }

        return new VfFlatTopPlan(
            KneeIndex: knee.Index,
            KneeVoltageMv: knee.VoltageMv,
            KneeBaseFreqMhz: knee.BaseFreqMhz,
            FlatTargetMhz: flatTargetMhz,
            PerPointDeltaMhz: deltas);
    }

    /// <summary>
    /// Pure, hardware-independent computation of a sculpted Taper-OC V/F curve plan:
    /// all points with voltage &lt;= taperStartMv get +lowShiftMhz, and points above taperStartMv
    /// taper linearly down to +highShiftMhz at the highest voltage point (snapped to 15 MHz bins).
    /// </summary>
    public static VfFlatTopPlan ComputeTaperPlan(
        IReadOnlyList<VfPointSample> monotonicCorePoints,
        int taperStartMv,
        int lowShiftMhz,
        int highShiftMhz,
        double binStepMhz = 15.0)
    {
        if (monotonicCorePoints == null || monotonicCorePoints.Count == 0)
            throw new ArgumentException("At least one monotonic core V/F point is required.", nameof(monotonicCorePoints));

        int clampedLow = Math.Clamp(lowShiftMhz, -500, 1000);
        int clampedHigh = Math.Clamp(highShiftMhz, -500, 1000);
        double step = binStepMhz > 0 ? binStepMhz : 15.0;
        double maxV = monotonicCorePoints[^1].VoltageMv;
        double spanV = Math.Max(1.0, maxV - taperStartMv);

        int kneePos = 0;
        double bestDiff = double.MaxValue;
        for (int i = 0; i < monotonicCorePoints.Count; i++)
        {
            double diff = Math.Abs(monotonicCorePoints[i].VoltageMv - taperStartMv);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                kneePos = i;
            }
        }

        var knee = monotonicCorePoints[kneePos];
        var deltas = new int[monotonicCorePoints.Count];
        for (int i = 0; i < monotonicCorePoints.Count; i++)
        {
            var pt = monotonicCorePoints[i];
            double desired;
            if (pt.VoltageMv <= taperStartMv)
            {
                desired = clampedLow;
            }
            else
            {
                double frac = Math.Clamp((pt.VoltageMv - taperStartMv) / spanV, 0.0, 1.0);
                double raw = clampedLow + (clampedHigh - clampedLow) * frac;
                desired = Math.Round(raw / step) * step;
            }
            desired = Math.Clamp(desired, -1000.0, 1000.0);
            deltas[i] = (int)Math.Round(desired);
        }

        var topPt = monotonicCorePoints[^1];
        int topTargetMhz = (int)Math.Round(topPt.BaseFreqMhz + deltas[^1]);

        return new VfFlatTopPlan(
            KneeIndex: knee.Index,
            KneeVoltageMv: knee.VoltageMv,
            KneeBaseFreqMhz: knee.BaseFreqMhz,
            FlatTargetMhz: topTargetMhz,
            PerPointDeltaMhz: deltas);
    }

    /// <summary>
    /// Extracts strictly monotonic GPU core V/F points from raw status/control arrays,
    /// stopping immediately before any non-monotonic auxiliary domain point (e.g. pt[127] on Blackwell).
    /// </summary>
    public static List<VfPointSample> ExtractMonotonicCorePoints(uint[] freqKhz, uint[] voltUv, int[] deltaKhz, int freqDivisor = 1)
    {
        int div = Math.Max(1, freqDivisor);
        int len = Math.Min(freqKhz.Length, Math.Min(voltUv.Length, deltaKhz.Length));
        var list = new List<VfPointSample>(len);
        uint prevVolt = 0;

        for (int idx = 0; idx < len; idx++)
        {
            uint v = voltUv[idx];
            uint f = freqKhz[idx];
            if (idx > 0 && v < prevVolt)
                break;

            if (v >= 400_000 && v <= 1_300_000 && f >= 100_000 && f <= 5_000_000)
            {
                prevVolt = v;
                double fMhz = (f / 1000.0) / div;
                double vMv = v / 1000.0;
                double dMhz = (deltaKhz[idx] / 1000.0) / div;
                list.Add(new VfPointSample(idx, vMv, fMhz - dMhz, fMhz, dMhz));
            }
        }

        return list;
    }

    public bool TryReadCurrentCurve(out List<VfPointSample> points)
    {
        points = new List<VfPointSample>();
        EnsureInitialized();
        if (!_available || _fnStatus == null || _fnGetCtrl == null) return false;

        lock (_gate)
        {
            IntPtr pStat = Marshal.AllocHGlobal(StatusStructSize);
            IntPtr pCtrl = Marshal.AllocHGlobal(ControlStructSize);
            try
            {
                var probeMask = ProbeMask();
                return ReadStatusAndControl(pStat, pCtrl, probeMask, out points);
            }
            catch
            {
                points = new List<VfPointSample>();
                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(pStat);
                Marshal.FreeHGlobal(pCtrl);
            }
        }
    }

    public VfApplyResult ApplyFlatTopCurve(int targetVoltageMv, int lowShiftMhz)
    {
        EnsureInitialized();
        if (!_available || _fnStatus == null || _fnGetCtrl == null || _fnSetCtrl == null)
            return new VfApplyResult(false, targetVoltageMv, 0, 0, "NvAPI V/F interface unavailable");

        lock (_gate)
        {
            return ApplyCurveInternal(resetOnly: false, targetVoltageMv: targetVoltageMv, lowShiftMhz: lowShiftMhz, taperHighShiftMhz: 0);
        }
    }

    public VfApplyResult ApplyTaperCurve(int taperStartMv, int lowShiftMhz, int highShiftMhz)
    {
        EnsureInitialized();
        if (!_available || _fnStatus == null || _fnGetCtrl == null || _fnSetCtrl == null)
            return new VfApplyResult(false, taperStartMv, 0, 0, "NvAPI V/F interface unavailable");

        lock (_gate)
        {
            return ApplyCurveInternal(resetOnly: false, targetVoltageMv: taperStartMv, lowShiftMhz: lowShiftMhz, taperHighShiftMhz: highShiftMhz);
        }
    }

    public VfApplyResult ResetCurve()
    {
        EnsureInitialized();
        if (!_available || _fnStatus == null || _fnGetCtrl == null || _fnSetCtrl == null)
            return new VfApplyResult(false, 0, 0, 0, "NvAPI V/F interface unavailable");

        lock (_gate)
        {
            return ApplyCurveInternal(resetOnly: true, targetVoltageMv: 0, lowShiftMhz: 0, taperHighShiftMhz: 0);
        }
    }

    /// <summary>
    /// Reads the live per-point V/F curve from nvapi64.dll and detects whether a custom per-point curve
    /// (distinct deltas across voltage points) is currently applied on the GPU.
    /// </summary>
    public bool TryDetectCustomPerPointCurve(out int maxPositiveDeltaMhz, out int minDeltaMhz)
    {
        maxPositiveDeltaMhz = 0;
        minDeltaMhz = 0;
        EnsureInitialized();
        if (!_available || _fnStatus == null || _fnGetCtrl == null) return false;

        lock (_gate)
        {
            IntPtr pStat = Marshal.AllocHGlobal(StatusStructSize);
            IntPtr pCtrl = Marshal.AllocHGlobal(ControlStructSize);
            try
            {
                var probeMask = ProbeMask();
                if (!ReadStatusAndControl(pStat, pCtrl, probeMask, out var points))
                    return false;

                int minD = int.MaxValue;
                int maxD = int.MinValue;
                foreach (var pt in points)
                {
                    int d = (int)Math.Round(pt.DeltaMhz);
                    if (d < minD) minD = d;
                    if (d > maxD) maxD = d;
                }

                if (points.Count > 0)
                {
                    minDeltaMhz = minD;
                    maxPositiveDeltaMhz = maxD;
                    return (maxD - minD) >= 15;
                }
                return false;
            }
            catch
            {
                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(pStat);
                Marshal.FreeHGlobal(pCtrl);
            }
        }
    }

    private VfApplyResult ApplyCurveInternal(bool resetOnly, int targetVoltageMv, int lowShiftMhz, int taperHighShiftMhz)
    {
        IntPtr pStat = Marshal.AllocHGlobal(StatusStructSize);
        IntPtr pCtrl = Marshal.AllocHGlobal(ControlStructSize);
        try
        {
            var probeMask = ProbeMask();
            if (!ReadStatusAndControl(pStat, pCtrl, probeMask, out var points) || points.Count == 0)
                return new VfApplyResult(false, targetVoltageMv, 0, 0, "Failed to read GPU V/F points from NvAPI");

            var exactMask = new byte[16];
            foreach (var pt in points)
            {
                exactMask[pt.Index / 8] |= (byte)(1 << (pt.Index % 8));
            }

            // Strict Read-Modify-Write using ONLY exactMask of monotonic GPU core points
            ZeroMemory(pCtrl, ControlStructSize);
            Marshal.WriteInt32(pCtrl, 0, (1 << 16) | ControlStructSize);
            Marshal.Copy(exactMask, 0, IntPtr.Add(pCtrl, 4), 16);
            int rcGet = _fnGetCtrl!(_gpuHandle, pCtrl);
            if (rcGet != 0)
                return new VfApplyResult(false, targetVoltageMv, 0, points.Count, $"NvAPI GetControl failed (rc={rcGet})");

            int appliedKneeMv = 0;
            int appliedFlatMhz = 0;

            if (resetOnly)
            {
                foreach (var pt in points)
                {
                    Marshal.WriteInt32(pCtrl, 0x44 + pt.Index * 0x24 + 0x14, 0);
                }
            }
            else
            {
                double binStep = _clockScale == 2 ? 12.667 : 15.0;
                var plan = taperHighShiftMhz > 0
                    ? ComputeTaperPlan(points, targetVoltageMv, lowShiftMhz, taperHighShiftMhz, binStep)
                    : ComputeFlatTopPlan(points, targetVoltageMv, lowShiftMhz, binStep);
                appliedKneeMv = (int)Math.Round(plan.KneeVoltageMv);
                appliedFlatMhz = plan.FlatTargetMhz;

                for (int i = 0; i < points.Count; i++)
                {
                    int idx = points[i].Index;
                    int deltaKhz = plan.PerPointDeltaMhz[i] * 1000 * _clockScale;
                    if (_clockScale == 2 && deltaKhz > 0)
                    {
                        deltaKhz += 2000; // Counter Pascal GPC2CLK driver floor-to-bin rounding
                    }
                    Marshal.WriteInt32(pCtrl, 0x44 + idx * 0x24 + 0x14, deltaKhz);
                }
            }

            int rcSet = _fnSetCtrl!(_gpuHandle, pCtrl);
            if (rcSet != 0)
                return new VfApplyResult(false, appliedKneeMv, appliedFlatMhz, points.Count, $"NvAPI SetControl failed (rc={rcSet})");

            string msg = resetOnly
                ? $"VF Curve Reset ({points.Count} pts)"
                : (taperHighShiftMhz > 0
                    ? $"VF Taper {appliedKneeMv}mV (+{lowShiftMhz}->+{taperHighShiftMhz}MHz)"
                    : $"VF Flat {appliedKneeMv}mV->{appliedFlatMhz}MHz (+{lowShiftMhz}MHz)");
            return new VfApplyResult(true, appliedKneeMv, appliedFlatMhz, points.Count, msg);
        }
        catch (Exception ex)
        {
            return new VfApplyResult(false, targetVoltageMv, 0, 0, $"NvAPI exception: {ex.Message}");
        }
        finally
        {
            Marshal.FreeHGlobal(pStat);
            Marshal.FreeHGlobal(pCtrl);
        }
    }

    private bool ReadStatusAndControl(IntPtr pStat, IntPtr pCtrl, byte[] mask16, out List<VfPointSample> points)
    {
        points = new List<VfPointSample>();

        ZeroMemory(pStat, StatusStructSize);
        Marshal.WriteInt32(pStat, 0, (1 << 16) | StatusStructSize);
        Marshal.Copy(mask16, 0, IntPtr.Add(pStat, 4), 16);
        if (_fnStatus!(_gpuHandle, pStat) != 0) return false;

        ZeroMemory(pCtrl, ControlStructSize);
        Marshal.WriteInt32(pCtrl, 0, (1 << 16) | ControlStructSize);
        Marshal.Copy(mask16, 0, IntPtr.Add(pCtrl, 4), 16);
        if (_fnGetCtrl!(_gpuHandle, pCtrl) != 0) return false;

        var freqs = new uint[MaxPoints];
        var volts = new uint[MaxPoints];
        var deltas = new int[MaxPoints];

        for (int idx = 0; idx < MaxPoints; idx++)
        {
            int sOff = 0x48 + idx * 0x1C;
            int cOff = 0x44 + idx * 0x24;
            freqs[idx] = (uint)Marshal.ReadInt32(pStat, sOff);
            volts[idx] = (uint)Marshal.ReadInt32(pStat, sOff + 4);
            deltas[idx] = Marshal.ReadInt32(pCtrl, cOff + 0x14);
        }

        points = ExtractMonotonicCorePoints(freqs, volts, deltas, _clockScale);
        return points.Count > 0;
    }

    private byte[] ProbeMask()
    {
        var mask = new byte[16];
        if (_fnMask != null)
        {
            int[] sizes = { 0x182C, 0x1048, 0x1034, 0x0848, 0x0828, 0x0C28, 0x0428 };
            IntPtr mem = Marshal.AllocHGlobal(0x2000);
            try
            {
                foreach (int sz in sizes)
                {
                    ZeroMemory(mem, sz);
                    Marshal.WriteInt32(mem, 0, (1 << 16) | sz);
                    if (_fnMask(_gpuHandle, mem) == 0)
                    {
                        Marshal.Copy(IntPtr.Add(mem, 4), mask, 0, 16);
                        return mask;
                    }
                }
            }
            catch { }
            finally
            {
                Marshal.FreeHGlobal(mem);
            }
        }

        for (int i = 0; i < 16; i++) mask[i] = 0xFF;
        return mask;
    }

    private static void ZeroMemory(IntPtr ptr, int length)
    {
        for (int i = 0; i < length; i++)
            Marshal.WriteByte(ptr, i, 0);
    }

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr nvapi_QueryInterface(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InitDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EnumGpusDelegate([Out] IntPtr[] handles, out uint count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CallBufDelegate(IntPtr gpu, IntPtr buf);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetFullNameDelegate(IntPtr gpu, [Out] byte[] name);
}
