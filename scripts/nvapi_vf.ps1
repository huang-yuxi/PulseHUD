param(
    [ValidateSet("dump", "reset", "flat-uv", "taper-oc")][string]$Action = "dump",
    [int]$TargetVoltageMv = 925,
    [int]$LowShiftMhz = 330,
    [int]$HighShiftMhz = 255,
    [int]$TaperStartMv = 980,
    [int]$MemAfterburnerMhz = 3000,
    [int]$PowerWatts = 600
)

$code = @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class BlackwellVfTuner {
    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr QueryInterface(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int InitDel();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int EnumGpusDel([Out] IntPtr[] handles, out uint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int CallBufDel(IntPtr gpu, IntPtr buf);

    // NVML for clean VRAM + PowerLimit + Unlock Clocks
    [StructLayout(LayoutKind.Sequential)]
    public struct NvmlClockOffsetV1 {
        public uint Version; public int Type; public int Pstate;
        public int ClockOffsetMHz; public int MinClockOffsetMHz; public int MaxClockOffsetMHz;
    }
    [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] private static extern int nvmlShutdown();
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint idx, out IntPtr dev);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceSetClockOffsets(IntPtr dev, ref NvmlClockOffsetV1 info);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceResetGpuLockedClocks(IntPtr dev);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceSetPowerManagementLimit(IntPtr dev, uint limitMw);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerManagementLimitConstraints(IntPtr dev, out uint minMw, out uint maxMw);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerManagementDefaultLimit(IntPtr dev, out uint defMw);

    private static string ApplyMemAndPower(int memAbMhz, int powerWatts) {
        if (nvmlInit_v2() != 0) return "nvmlInit fail";
        try {
            IntPtr dev;
            if (nvmlDeviceGetHandleByIndex_v2(0, out dev) != 0) return "nvmlHandle fail";
            nvmlDeviceResetGpuLockedClocks(dev);
            uint ver = (1u << 24) | (uint)Marshal.SizeOf(typeof(NvmlClockOffsetV1));
            var mReq = new NvmlClockOffsetV1 { Version = ver, Type = 2, Pstate = 0, ClockOffsetMHz = memAbMhz * 2 };
            int rcM = nvmlDeviceSetClockOffsets(dev, ref mReq);
            uint minMw, maxMw, defMw;
            nvmlDeviceGetPowerManagementLimitConstraints(dev, out minMw, out maxMw);
            nvmlDeviceGetPowerManagementDefaultLimit(dev, out defMw);
            uint targetMw = powerWatts > 0 ? (uint)Math.Max((int)minMw, Math.Min((int)maxMw, powerWatts * 1000)) : defMw;
            int rcP = nvmlDeviceSetPowerManagementLimit(dev, targetMw);
            return string.Format("NVML(Mem=+{0}MHz rc={1}, Pwr={2}W rc={3}, Cap=Unlocked)", memAbMhz, rcM, targetMw / 1000, rcP);
        } finally { nvmlShutdown(); }
    }

    private static int GetValidCoreMask(IntPtr gpu, CallBufDel fnMask, byte[] maskBytes) {
        // NvAPI_GPU_GetClockBoostMask (0x507B4B59): V1 size = 0x1048 (4 + 64 + 255*16 = 4148 = 0x1034? Let's probe safe sizes or read GetStatus valid points!)
        int[] sizes = new[] { 0x1048, 0x1034, 0x0848, 0x0828, 0x0C28, 0x0428 };
        IntPtr mem = Marshal.AllocHGlobal(0x2000);
        try {
            foreach (int sz in sizes) {
                for (int i = 0; i < sz; i++) Marshal.WriteByte(mem, i, 0);
                Marshal.WriteInt32(mem, 0, (1 << 16) | sz);
                if (fnMask(gpu, mem) == 0) {
                    Marshal.Copy(IntPtr.Add(mem, 4), maskBytes, 0, 16);
                    return sz;
                }
            }
        } finally { Marshal.FreeHGlobal(mem); }
        return -1;
    }

    public static string Run(string action, int targetMv, int lowShiftMhz, int highShiftMhz, int taperStartMv, int memAbMhz, int powerWatts) {
        var sb = new StringBuilder();
        var init = (InitDel)Marshal.GetDelegateForFunctionPointer(QueryInterface(0x0150E828), typeof(InitDel));
        var enumGpus = (EnumGpusDel)Marshal.GetDelegateForFunctionPointer(QueryInterface(0xE5AC921F), typeof(EnumGpusDel));
        var fnStatus = (CallBufDel)Marshal.GetDelegateForFunctionPointer(QueryInterface(0x21537AD4), typeof(CallBufDel));
        var fnGetCtrl = (CallBufDel)Marshal.GetDelegateForFunctionPointer(QueryInterface(0x23F1B133), typeof(CallBufDel));
        var fnSetCtrl = (CallBufDel)Marshal.GetDelegateForFunctionPointer(QueryInterface(0x0733E009), typeof(CallBufDel));
        var fnMask = (CallBufDel)Marshal.GetDelegateForFunctionPointer(QueryInterface(0x507B4B59), typeof(CallBufDel));

        init();
        var gpus = new IntPtr[64]; uint cnt;
        enumGpus(gpus, out cnt);
        if (cnt == 0) return "No GPU found";
        IntPtr gpu = gpus[0];

        // First probe exact valid mask from 0x507B4B59 (or fallback to points 0..127 with voltage > 0)
        var mask16 = new byte[16];
        int maskSz = GetValidCoreMask(gpu, fnMask, mask16);
        if (maskSz < 0) {
            for (int i = 0; i < 16; i++) mask16[i] = 0xFF;
        }
        sb.AppendLine(string.Format("CoreMask(sz=0x{0:X}): {1}", maskSz, BitConverter.ToString(mask16)));

        const int statusSz = 0x1C28;
        const int ctrlSz = 0x2420;
        IntPtr pStat = Marshal.AllocHGlobal(statusSz);
        IntPtr pCtrl = Marshal.AllocHGlobal(ctrlSz);
        try {
            // Read current Status (Freq kHz + Voltage uV)
            for (int i = 0; i < statusSz; i++) Marshal.WriteByte(pStat, i, 0);
            Marshal.WriteInt32(pStat, 0, (1 << 16) | statusSz);
            Marshal.Copy(mask16, 0, IntPtr.Add(pStat, 4), 16);
            int rcS = fnStatus(gpu, pStat);
            if (rcS != 0) return "GetStatus failed: " + rcS;

            // Read current Control (per-point delta kHz)
            for (int i = 0; i < ctrlSz; i++) Marshal.WriteByte(pCtrl, i, 0);
            Marshal.WriteInt32(pCtrl, 0, (1 << 16) | ctrlSz);
            Marshal.Copy(mask16, 0, IntPtr.Add(pCtrl, 4), 16);
            int rcC = fnGetCtrl(gpu, pCtrl);
            if (rcC != 0) return "GetControl failed: " + rcC;

            // Parse valid core points (where voltage uV is between 400,000 and 1,300,000 and freq > 100,000 kHz)
            var points = new List<int>();
            var freqsMhz = new double[128];
            var voltsMv = new double[128];
            var curDeltaMhz = new double[128];
            var baseFreqsMhz = new double[128];

            // Build exact active bitmask ONLY for the monotonic GPU Core V/F domain (points 0..124; stops before auxiliary domain points like pt[127]!)
            var exactMask = new byte[16];
            uint prevVoltUv = 0;
            for (int idx = 0; idx < 128; idx++) {
                int sOff = 0x48 + idx * 0x1C;
                int cOff = 0x44 + idx * 0x24;
                uint freqKhz = (uint)Marshal.ReadInt32(pStat, sOff);
                uint voltUv = (uint)Marshal.ReadInt32(pStat, sOff + 4);
                int deltaKhz = Marshal.ReadInt32(pCtrl, cOff + 0x14);
                if (idx > 0 && voltUv < prevVoltUv) break; // Stop strictly at end of GPU Core V/F table!
                if (voltUv >= 400000 && voltUv <= 1300000 && freqKhz >= 100000 && freqKhz <= 4500000) {
                    points.Add(idx);
                    prevVoltUv = voltUv;
                    freqsMhz[idx] = freqKhz / 1000.0;
                    voltsMv[idx] = voltUv / 1000.0;
                    curDeltaMhz[idx] = deltaKhz / 1000.0;
                    baseFreqsMhz[idx] = freqsMhz[idx] - curDeltaMhz[idx];
                    exactMask[idx / 8] |= (byte)(1 << (idx % 8));
                }
            }

            sb.AppendLine(string.Format("Valid Core V/F Points: {0} (Voltage {1:F1}mV .. {2:F1}mV | Base {3:F0}MHz .. {4:F0}MHz)",
                points.Count, voltsMv[points[0]], voltsMv[points[points.Count - 1]],
                baseFreqsMhz[points[0]], baseFreqsMhz[points[points.Count - 1]]));

            if (action == "dump") {
                foreach (int idx in points) {
                    if (idx % 4 == 0 || (voltsMv[idx] >= 840 && voltsMv[idx] <= 1060 && idx % 2 == 0) || idx == points[points.Count - 1]) {
                        sb.AppendLine(string.Format("  pt[{0,3}]: {1,6:F1} mV | Base {2,6:F0} MHz | Cur {3,6:F0} MHz | Delta {4:+0;-0;0} MHz",
                            idx, voltsMv[idx], baseFreqsMhz[idx], freqsMhz[idx], curDeltaMhz[idx]));
                    }
                }
                return sb.ToString();
            }

            // Re-read Control with exactMask ONLY (strict Read-Modify-Write)
            for (int i = 0; i < ctrlSz; i++) Marshal.WriteByte(pCtrl, i, 0);
            Marshal.WriteInt32(pCtrl, 0, (1 << 16) | ctrlSz);
            Marshal.Copy(exactMask, 0, IntPtr.Add(pCtrl, 4), 16);
            rcC = fnGetCtrl(gpu, pCtrl);
            if (rcC != 0) return "GetControl(exactMask) failed: " + rcC;

            // Compute desired per-point delta (in kHz)
            if (action == "reset") {
                foreach (int idx in points) {
                    Marshal.WriteInt32(pCtrl, 0x44 + idx * 0x24 + 0x14, 0);
                }
            }
            else if (action == "flat-uv") {
                // Find the point closest to TargetVoltageMv and compute the flat target frequency = baseFreq(targetMv) + lowShiftMhz
                int kneeIdx = points[0];
                double bestDiff = 1e9;
                foreach (int idx in points) {
                    double d = Math.Abs(voltsMv[idx] - targetMv);
                    if (d < bestDiff) { bestDiff = d; kneeIdx = idx; }
                }
                double flatFreqMhz = Math.Round((baseFreqsMhz[kneeIdx] + lowShiftMhz) / 15.0) * 15.0;
                sb.AppendLine(string.Format("Flat-UV Knee: pt[{0}] @ {1:F1}mV -> Base {2:F0}MHz + {3}MHz = FLAT TARGET {4:F0} MHz!",
                    kneeIdx, voltsMv[kneeIdx], baseFreqsMhz[kneeIdx], lowShiftMhz, flatFreqMhz));

                foreach (int idx in points) {
                    double desiredDeltaMhz;
                    if (voltsMv[idx] <= voltsMv[kneeIdx]) {
                        desiredDeltaMhz = lowShiftMhz;
                    } else {
                        // Flatten every higher-voltage point down to flatFreqMhz!
                        desiredDeltaMhz = flatFreqMhz - baseFreqsMhz[idx];
                    }
                    // Clamp safely to [-1000, +1000] MHz (RTX 5090 Blackwell hardware NVML/NvAPI limit)
                    desiredDeltaMhz = Math.Max(-1000.0, Math.Min(1000.0, desiredDeltaMhz));
                    int deltaKhz = (int)Math.Round(desiredDeltaMhz) * 1000;
                    Marshal.WriteInt32(pCtrl, 0x44 + idx * 0x24 + 0x14, deltaKhz);
                }
            }
            else if (action == "taper-oc") {
                // Sculpted Max-OC curve: higher shift (+lowShiftMhz) at <= taperStartMv where silicon has huge headroom,
                // smoothly tapering down to +highShiftMhz at top voltage (~1060 mV) so high-clock light spikes stay rock-solid!
                double maxMv = voltsMv[points[points.Count - 1]];
                sb.AppendLine(string.Format("Taper-OC Curve: <= {0}mV gets +{1}MHz, smoothly tapering to +{2}MHz at {3:F0}mV",
                    taperStartMv, lowShiftMhz, highShiftMhz, maxMv));
                foreach (int idx in points) {
                    double desiredDeltaMhz;
                    if (voltsMv[idx] <= taperStartMv) {
                        desiredDeltaMhz = lowShiftMhz;
                    } else {
                        double t = Math.Min(1.0, (voltsMv[idx] - taperStartMv) / Math.Max(10.0, maxMv - taperStartMv));
                        desiredDeltaMhz = lowShiftMhz + t * (highShiftMhz - lowShiftMhz);
                    }
                    desiredDeltaMhz = Math.Round(desiredDeltaMhz / 15.0) * 15.0;
                    int deltaKhz = (int)desiredDeltaMhz * 1000;
                    Marshal.WriteInt32(pCtrl, 0x44 + idx * 0x24 + 0x14, deltaKhz);
                }
            }

            // Apply VRAM & Power Limit FIRST (NVML before NvAPI so NVML never resets the custom per-point V/F curve!)
            sb.AppendLine(ApplyMemAndPower(action == "reset" ? 0 : memAbMhz, action == "reset" ? 0 : powerWatts));

            int rcSet = fnSetCtrl(gpu, pCtrl);
            sb.AppendLine("SetControl(0x0733E009) rc = " + rcSet);

            // Readback Status after apply to PROVE the curve actually changed on silicon!
            for (int i = 0; i < statusSz; i++) Marshal.WriteByte(pStat, i, 0);
            Marshal.WriteInt32(pStat, 0, (1 << 16) | statusSz);
            Marshal.Copy(exactMask, 0, IntPtr.Add(pStat, 4), 16);
            fnStatus(gpu, pStat);
            fnGetCtrl(gpu, pCtrl);

            sb.AppendLine("Verified Readback Sample Points:");
            foreach (int idx in points) {
                if (voltsMv[idx] >= 840 && (idx % 6 == 0 || idx == points[points.Count - 1])) {
                    double f = ((uint)Marshal.ReadInt32(pStat, 0x48 + idx * 0x1C)) / 1000.0;
                    double v = ((uint)Marshal.ReadInt32(pStat, 0x48 + idx * 0x1C + 4)) / 1000.0;
                    double d = Marshal.ReadInt32(pCtrl, 0x44 + idx * 0x24 + 0x14) / 1000.0;
                    sb.AppendLine(string.Format("  pt[{0,3}]: {1,6:F1} mV -> {2,6:F0} MHz (delta {3:+0;-0;0} MHz)", idx, v, f, d));
                }
            }
            return sb.ToString();
        } finally {
            Marshal.FreeHGlobal(pStat);
            Marshal.FreeHGlobal(pCtrl);
        }
    }
}
"@

Add-Type -TypeDefinition $code -Language CSharp
[BlackwellVfTuner]::Run($Action, $TargetVoltageMv, $LowShiftMhz, $HighShiftMhz, $TaperStartMv, $MemAfterburnerMhz, $PowerWatts)
