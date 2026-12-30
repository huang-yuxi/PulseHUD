using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PulseHUD.StressWorker;

/// <summary>
/// Multi-architecture CUDA Compute stress & Silent Data Corruption (SDC) verifier using nvcuda.dll directly
/// (zero CUDA Toolkit needed).
/// - On Ampere / Ada / Blackwell (sm_80+): runs Tensor Core FP16->FP32 MMA (mma.sync.aligned.m16n8k16).
/// - On Pascal / Volta / Turing (sm_61..sm_75): automatically falls back to a bit-exact FP32 FMA compute
///   SDC verifier (fma.rn.f32) so GTX 10-series & older GPUs get full CUDA compute stability verification.
/// </summary>
public sealed class CudaTensorStressRunner
{
    private const int CuDeviceAttributeComputeCapabilityMajor = 75;
    private const int CuDeviceAttributeComputeCapabilityMinor = 76;

    // Bit-exact FP32 FMA compute SDC verifier for Pascal (sm_61), Volta (sm_70), and Turing (sm_75) GPUs
    private const string PascalFp32FmaPtx = """
.version 6.0
.target sm_61
.address_size 64

.visible .entry cuda_fp32_verify(
    .param .u64 out_ptr,
    .param .u32 iters,
    .param .u32 seed
)
{
    .reg .pred %p<2>;
    .reg .b32 %r<10>;
    .reg .f32 %f<12>;
    .reg .b64 %rd<5>;

    ld.param.u64 %rd1, [out_ptr];
    ld.param.u32 %r1, [iters];
    ld.param.u32 %r2, [seed];

    mov.u32 %r3, %ctaid.x;
    mov.u32 %r4, %ntid.x;
    mov.u32 %r5, %tid.x;
    mad.lo.u32 %r6, %r3, %r4, %r5;
    and.b32 %r7, %r5, 31;

    xor.b32 %r8, %r7, %r2;
    and.b32 %r8, %r8, 31;
    cvt.rn.f32.u32 %f0, %r8;
    mul.f32 %f0, %f0, 0f3B800000;   // * 2^-8
    mov.f32 %f1, 0f3E800000;        // 0.25
    mov.f32 %f2, 0fBE800000;        // -0.25
    mov.f32 %f3, 0f3E000000;        // 0.125
    mov.f32 %f4, 0f3F780000;        // 0.96875 (exact binary fraction)
    mov.f32 %f5, 0f3E400000;        // 0.1875
    mov.f32 %f6, 0fBE400000;        // -0.1875
    mov.f32 %f7, 0f3D800000;        // 0.0625
    mov.f32 %f8, 0f3E800000;        // 0.25 (contractive damping -> strictly bounded in [-2, +2])

    mov.u32 %r9, 0;
$L_loop:
    fma.rn.f32 %f0, %f0, %f4, %f5;
    fma.rn.f32 %f1, %f1, %f4, %f6;
    fma.rn.f32 %f2, %f2, %f4, %f7;
    fma.rn.f32 %f3, %f3, %f4, %f5;
    fma.rn.f32 %f0, %f0, %f4, %f1;
    fma.rn.f32 %f1, %f1, %f4, %f2;
    fma.rn.f32 %f2, %f2, %f4, %f3;
    fma.rn.f32 %f3, %f3, %f4, %f0;
    mul.f32 %f0, %f0, %f8;
    mul.f32 %f1, %f1, %f8;
    mul.f32 %f2, %f2, %f8;
    mul.f32 %f3, %f3, %f8;

    add.u32 %r9, %r9, 1;
    setp.lt.u32 %p1, %r9, %r1;
    @%p1 bra $L_loop;

    add.f32 %f0, %f0, %f1;
    add.f32 %f2, %f2, %f3;
    add.f32 %f0, %f0, %f2;

    setp.ne.u32 %p1, %r7, 0;
    @%p1 bra $L_done;

    shr.u32 %r8, %r6, 5;
    mul.wide.u32 %rd3, %r8, 4;
    add.u64 %rd4, %rd1, %rd3;
    st.global.f32 [%rd4], %f0;

$L_done:
    ret;
}
""";
    // PTX sm_80 mma.sync.aligned.m16n8k16.row.col.f32.f16.f16.f32
    // JIT-compiled natively by NVIDIA driver 621.40 directly into Blackwell Tensor Core HMMA instructions!
    // Each warp performs deterministic chained FP16xFP16 -> FP32 matrix multiplies with bounded renormalization
    // (avoiding overflow/Inf while exercising all 4 FP32 accumulator registers + FP16 matrix inputs).
    private const string TensorMmaPtx = """
.version 7.8
.target sm_80
.address_size 64

.visible .entry tensor_mma_verify(
    .param .u64 out_ptr,
    .param .u32 iters,
    .param .u32 seed
)
{
    .reg .pred %p<2>;
    .reg .b32 %r<16>;
    .reg .f32 %d<8>;
    .reg .f32 %scale;
    .reg .b64 %rd<5>;

    ld.param.u64 %rd1, [out_ptr];
    ld.param.u32 %r1, [iters];
    ld.param.u32 %r2, [seed];

    // Global thread id = ctaid.x * ntid.x + tid.x
    mov.u32 %r3, %ctaid.x;
    mov.u32 %r4, %ntid.x;
    mov.u32 %r5, %tid.x;
    mad.lo.u32 %r6, %r3, %r4, %r5;

    // Lane id in warp (0..31)
    and.b32 %r7, %r5, 31;

    // Deterministic well-conditioned FP16 pairs packed into .b32 (half2):
    // 0x3400 = +0.25, 0xB400 = -0.25, 0x3000 = +0.125, 0xB000 = -0.125, 0x3600 = +0.375
    // Mix lane + seed so every lane & matrix fragment has distinct non-trivial FP16 patterns.
    xor.b32 %r8, %r7, %r2;
    and.b32 %r9, %r8, 1;
    setp.ne.b32 %p1, %r9, 0;
    selp.b32 %r10, 0x3400B400, 0x36003000, %p1;   // a0: (+0.25, -0.25) or (+0.375, +0.125)
    and.b32 %r9, %r8, 2;
    setp.ne.b32 %p1, %r9, 0;
    selp.b32 %r11, 0xB4003400, 0x3000B600, %p1;   // a1
    and.b32 %r9, %r8, 4;
    setp.ne.b32 %p1, %r9, 0;
    selp.b32 %r12, 0x3200B200, 0xB4003600, %p1;   // a2
    and.b32 %r9, %r8, 8;
    setp.ne.b32 %p1, %r9, 0;
    selp.b32 %r13, 0x34003400, 0xB0003200, %p1;   // a3

    // B fragments (b0, b1)
    and.b32 %r9, %r8, 16;
    setp.ne.b32 %p1, %r9, 0;
    selp.b32 %r14, 0x3400B000, 0x32003400, %p1;   // b0
    selp.b32 %r15, 0xB2003400, 0x3400B400, %p1;   // b1

    // Initial FP32 accumulators (d0..d3)
    cvt.rn.f32.u32 %d0, %r7;
    mul.f32 %d0, %d0, 0f3B800000;   // lane * 2^-8
    mov.f32 %d1, 0f3E800000;        // 0.25
    mov.f32 %d2, 0fBE800000;        // -0.25
    mov.f32 %d3, 0f3E000000;        // 0.125
    mov.f32 %scale, 0f3F780000;     // 0.96875 (exact binary fraction -> keeps accumulators bounded!)

    mov.u32 %r9, 0;
$L_loop:
    // 4 back-to-back Tensor Core HMMA instructions per iteration (high Tensor Core pipe occupancy!)
    mma.sync.aligned.m16n8k16.row.col.f32.f16.f16.f32
        {%d0, %d1, %d2, %d3},
        {%r10, %r11, %r12, %r13},
        {%r14, %r15},
        {%d0, %d1, %d2, %d3};

    mma.sync.aligned.m16n8k16.row.col.f32.f16.f16.f32
        {%d4, %d5, %d6, %d7},
        {%r11, %r12, %r13, %r10},
        {%r15, %r14},
        {%d3, %d2, %d1, %d0};

    // Decay + cross-mix accumulators (exact binary mul + fma -> 100% bit-deterministic across runs)
    fma.rn.f32 %d0, %d0, %scale, %d4;
    fma.rn.f32 %d1, %d1, %scale, %d5;
    fma.rn.f32 %d2, %d2, %scale, %d6;
    fma.rn.f32 %d3, %d3, %scale, %d7;

    // Re-dampen so values stay in well-conditioned [-16, +16] range forever
    mul.f32 %d0, %d0, 0f3F000000;
    mul.f32 %d1, %d1, 0f3F000000;
    mul.f32 %d2, %d2, 0f3F000000;
    mul.f32 %d3, %d3, 0f3F000000;

    add.u32 %r9, %r9, 1;
    setp.lt.u32 %p1, %r9, %r1;
    @%p1 bra $L_loop;

    // Reduce 4 accumulators per thread to 1 deterministic FP32 signature
    add.f32 %d0, %d0, %d1;
    add.f32 %d2, %d2, %d3;
    add.f32 %d0, %d0, %d2;

    // Write 1 float per warp (lane 0) -> compact fast verification buffer
    setp.ne.u32 %p1, %r7, 0;
    @%p1 bra $L_done;

    shr.u32 %r8, %r6, 5;            // warpIndex = globalTid / 32
    cvta.to.global.u64 %rd2, %rd1;
    mul.wide.u32 %rd3, %r8, 4;
    add.s64 %rd4, %rd2, %rd3;
    st.global.f32 [%rd4], %d0;

$L_done:
    ret;
}
""";

    public static StressStepOutcome RunTensorStressAndVerify(int durationSeconds, Action<string>? heartbeat = null)
    {
        var swTotal = Stopwatch.StartNew();
        IntPtr ctx = IntPtr.Zero, module = IntPtr.Zero, func = IntPtr.Zero, dOut = IntPtr.Zero;
        IntPtr pOut = IntPtr.Zero, pIters = IntPtr.Zero, pSeed = IntPtr.Zero, pParams = IntPtr.Zero;
        string deviceName = "NVIDIA CUDA GPU";

        try
        {
            Check(cuInit(0), "cuInit");
            Check(cuDeviceGet(out int dev, 0), "cuDeviceGet");

            var nameBuf = new byte[128];
            if (cuDeviceGetName(nameBuf, nameBuf.Length, dev) == 0)
            {
                int z = Array.IndexOf(nameBuf, (byte)0);
                deviceName = Encoding.ASCII.GetString(nameBuf, 0, z >= 0 ? z : nameBuf.Length).Trim();
            }

            int ccMajor = 8, ccMinor = 0;
            cuDeviceGetAttribute(out ccMajor, CuDeviceAttributeComputeCapabilityMajor, dev);
            cuDeviceGetAttribute(out ccMinor, CuDeviceAttributeComputeCapabilityMinor, dev);
            bool useTensorMma = ccMajor >= 8;

            Check(cuCtxCreate_v2(out ctx, 0, dev), "cuCtxCreate_v2");

            string selectedPtx = useTensorMma ? TensorMmaPtx : PascalFp32FmaPtx;
            string entryName = useTensorMma ? "tensor_mma_verify" : "cuda_fp32_verify";
            string modeLabel = useTensorMma ? "CudaTensorMma" : "CudaFp32Fma";

            byte[] ptx = Encoding.ASCII.GetBytes(selectedPtx + "\0");
            var handle = GCHandle.Alloc(ptx, GCHandleType.Pinned);
            try
            {
                Check(cuModuleLoadData(out module, handle.AddrOfPinnedObject()), $"cuModuleLoadData ({modeLabel} sm_{ccMajor}{ccMinor})");
            }
            finally
            {
                handle.Free();
            }

            Check(cuModuleGetFunction(out func, module, entryName), "cuModuleGetFunction");

            uint blocks = useTensorMma ? 2048u : 1024u;
            const uint threads = 256;
            int totalWarps = (int)((blocks * threads) / 32);
            int bufBytes = totalWarps * sizeof(float);
            uint itersPerLaunch = useTensorMma ? 12000u : 20000u;
            const uint fixedSeed = 0x5090A1u;

            Check(cuMemAlloc_v2(out dOut, (UIntPtr)bufBytes), "cuMemAlloc_v2");

            pOut = Marshal.AllocHGlobal(8);
            pIters = Marshal.AllocHGlobal(4);
            pSeed = Marshal.AllocHGlobal(4);
            pParams = Marshal.AllocHGlobal(IntPtr.Size * 3);
            Marshal.WriteInt64(pOut, dOut.ToInt64());
            Marshal.WriteInt32(pIters, (int)itersPerLaunch);
            Marshal.WriteInt32(pSeed, (int)fixedSeed);
            Marshal.WriteIntPtr(pParams, 0, pOut);
            Marshal.WriteIntPtr(pParams, IntPtr.Size, pIters);
            Marshal.WriteIntPtr(pParams, IntPtr.Size * 2, pSeed);

            var golden = new float[totalWarps];
            var current = new float[totalWarps];
            bool hasGolden = false;
            int sdcErrors = 0;
            int launches = 0;
            var launchTflops = new List<double>();
            var lastHb = Stopwatch.StartNew();

            // Tensor MMA: 2 * 4096 FLOPs per warp-iter; FP32 FMA: (8 FMAs * 2 + 4 muls = 20 FLOPs) per thread-iter
            double flopsPerLaunch = useTensorMma
                ? 2.0 * 4096.0 * itersPerLaunch * totalWarps
                : 20.0 * itersPerLaunch * (blocks * threads);

            heartbeat?.Invoke($"Initialized {modeLabel} (sm_{ccMajor}{ccMinor}) on {deviceName} ({totalWarps} warps)");

            int targetSec = Math.Max(4, durationSeconds);
            while (swTotal.Elapsed.TotalSeconds < targetSec)
            {
                var swLaunch = Stopwatch.StartNew();
                Check(cuLaunchKernel(func, blocks, 1, 1, threads, 1, 1, 0, IntPtr.Zero, pParams, IntPtr.Zero), "cuLaunchKernel");
                Check(cuCtxSynchronize(), "cuCtxSynchronize");
                swLaunch.Stop();

                launches++;
                double tflops = swLaunch.Elapsed.TotalSeconds > 0.0001
                    ? (flopsPerLaunch / 1e12) / swLaunch.Elapsed.TotalSeconds
                    : 0;
                if (launches > 2 && tflops > 0) launchTflops.Add(tflops);

                // Read back all 16,384 warp signatures and check bit-exact determinism + zero NaN/Inf
                var gc = GCHandle.Alloc(current, GCHandleType.Pinned);
                try
                {
                    Check(cuMemcpyDtoH_v2(gc.AddrOfPinnedObject(), dOut, (UIntPtr)bufBytes), "cuMemcpyDtoH_v2");
                }
                finally
                {
                    gc.Free();
                }

                if (!hasGolden)
                {
                    for (int i = 0; i < totalWarps; i++)
                    {
                        float v = current[i];
                        if (float.IsNaN(v) || float.IsInfinity(v) || Math.Abs(v) > 1000f)
                        {
                            sdcErrors++;
                        }
                    }
                    Array.Copy(current, golden, totalWarps);
                    hasGolden = true;
                }
                else
                {
                    for (int i = 0; i < totalWarps; i++)
                    {
                        if (BitConverter.SingleToInt32Bits(current[i]) != BitConverter.SingleToInt32Bits(golden[i]))
                        {
                            sdcErrors++;
                        }
                    }
                }

                if (sdcErrors > 0)
                {
                    heartbeat?.Invoke($"{modeLabel} SDC DETECTED: {sdcErrors} mismatched warp outputs on launch {launches} (sample[0]={current[0]})!");
                    break;
                }

                if (lastHb.ElapsedMilliseconds >= 500)
                {
                    double med = ComputeMedian(launchTflops);
                    heartbeat?.Invoke($"{modeLabel} · {swTotal.Elapsed.TotalSeconds:F1}/{targetSec}s · {med:F2} TFLOPS · SDC errors=0");
                    lastHb.Restart();
                }
            }

            double medianTflops = ComputeMedian(launchTflops);
            double cv = ComputeCvPercent(launchTflops);

            return new StressStepOutcome(
                Passed: sdcErrors == 0 && launches >= 3,
                Mode: modeLabel,
                Score: medianTflops,
                BandwidthGbPerSec: 0,
                MinTrialBandwidthGbPerSec: 0,
                CvPercent: cv,
                ChecksumErrors: sdcErrors,
                FramesCompleted: launches,
                ElapsedSeconds: swTotal.Elapsed.TotalSeconds,
                AdapterName: deviceName,
                ErrorMessage: sdcErrors > 0 ? $"CUDA Compute Silent Data Corruption ({sdcErrors} bit mismatches)" : string.Empty);
        }
        catch (Exception ex)
        {
            return new StressStepOutcome(
                Passed: false,
                Mode: "CudaTensorMma",
                Score: 0,
                BandwidthGbPerSec: 0,
                MinTrialBandwidthGbPerSec: 0,
                CvPercent: 0,
                ChecksumErrors: 0,
                FramesCompleted: 0,
                ElapsedSeconds: swTotal.Elapsed.TotalSeconds,
                AdapterName: deviceName,
                ErrorMessage: ex.Message);
        }
        finally
        {
            if (pParams != IntPtr.Zero) Marshal.FreeHGlobal(pParams);
            if (pSeed != IntPtr.Zero) Marshal.FreeHGlobal(pSeed);
            if (pIters != IntPtr.Zero) Marshal.FreeHGlobal(pIters);
            if (pOut != IntPtr.Zero) Marshal.FreeHGlobal(pOut);
            if (dOut != IntPtr.Zero) { try { cuMemFree_v2(dOut); } catch { } }
            if (module != IntPtr.Zero) { try { cuModuleUnload(module); } catch { } }
            if (ctx != IntPtr.Zero) { try { cuCtxDestroy_v2(ctx); } catch { } }
        }
    }

    private static void Check(int rc, string call)
    {
        if (rc != 0) throw new InvalidOperationException($"{call} failed with CUDA error {rc}");
    }

    private static double ComputeMedian(List<double> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToArray();
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 0 ? (sorted[mid - 1] + sorted[mid]) / 2.0 : sorted[mid];
    }

    private static double ComputeCvPercent(List<double> values)
    {
        if (values.Count < 2) return 0;
        double avg = values.Average();
        if (avg <= 0.001) return 0;
        double variance = values.Sum(v => (v - avg) * (v - avg)) / values.Count;
        return (Math.Sqrt(variance) / avg) * 100.0;
    }

    [DllImport("nvcuda.dll")] private static extern int cuInit(uint flags);
    [DllImport("nvcuda.dll")] private static extern int cuDeviceGet(out int device, int ordinal);
    [DllImport("nvcuda.dll")] private static extern int cuDeviceGetName([Out] byte[] name, int len, int device);
    [DllImport("nvcuda.dll")] private static extern int cuDeviceGetAttribute(out int pi, int attrib, int device);
    [DllImport("nvcuda.dll")] private static extern int cuCtxCreate_v2(out IntPtr ctx, uint flags, int device);
    [DllImport("nvcuda.dll")] private static extern int cuCtxDestroy_v2(IntPtr ctx);
    [DllImport("nvcuda.dll")] private static extern int cuModuleLoadData(out IntPtr module, IntPtr image);
    [DllImport("nvcuda.dll")] private static extern int cuModuleUnload(IntPtr module);
    [DllImport("nvcuda.dll")] private static extern int cuModuleGetFunction(out IntPtr func, IntPtr module, string name);
    [DllImport("nvcuda.dll")] private static extern int cuMemAlloc_v2(out IntPtr dptr, UIntPtr byteSize);
    [DllImport("nvcuda.dll")] private static extern int cuMemFree_v2(IntPtr dptr);
    [DllImport("nvcuda.dll")] private static extern int cuMemcpyDtoH_v2(IntPtr dstHost, IntPtr srcDevice, UIntPtr byteCount);
    [DllImport("nvcuda.dll")] private static extern int cuLaunchKernel(
        IntPtr f,
        uint gridDimX, uint gridDimY, uint gridDimZ,
        uint blockDimX, uint blockDimY, uint blockDimZ,
        uint sharedMemBytes, IntPtr hStream,
        IntPtr kernelParams, IntPtr extra);
    [DllImport("nvcuda.dll")] private static extern int cuCtxSynchronize();
}
