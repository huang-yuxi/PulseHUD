using System.Runtime.InteropServices;
using System.Text;

namespace PulseHUD.Core.Services;

/// <summary>
/// Minimal GPU load generator using the CUDA Driver API (nvcuda.dll ships with the NVIDIA driver).
/// Runs a short PTX FMA spin kernel in ~10-30 ms launches (well under the 2 s WDDM TDR limit).
/// All CUDA calls happen on one dedicated thread because CUDA contexts are thread-bound.
/// </summary>
public sealed class CudaLoadGenerator : IDisposable
{
    private const string SpinPtx = """
.version 7.0
.target sm_52
.address_size 64

.visible .entry spin(
    .param .u64 out_ptr,
    .param .u32 iters
)
{
    .reg .pred %p<2>;
    .reg .f32 %f<4>;
    .reg .b32 %r<5>;
    .reg .b64 %rd<5>;

    ld.param.u64 %rd1, [out_ptr];
    ld.param.u32 %r1, [iters];
    mov.u32 %r2, %tid.x;
    cvt.rn.f32.u32 %f1, %r2;
    mov.f32 %f2, 0f3F7FFFFF;
    mov.f32 %f3, 0f3C23D70A;
    mov.u32 %r3, 0;
$L_loop:
    fma.rn.f32 %f1, %f1, %f2, %f3;
    add.u32 %r3, %r3, 1;
    setp.lt.u32 %p1, %r3, %r1;
    @%p1 bra $L_loop;
    cvta.to.global.u64 %rd2, %rd1;
    mul.wide.u32 %rd3, %r2, 4;
    add.s64 %rd4, %rd2, %rd3;
    st.global.f32 [%rd4], %f1;
    ret;
}
""";

    public enum LoadLevel
    {
        /// <summary>One warp: keeps the GPU at its top boost bin without hitting the power limit.</summary>
        Light,
        /// <summary>Thousands of warps: heavy ALU load that drives power up.</summary>
        Heavy
    }

    private Thread? _thread;
    private volatile bool _stop;
    private volatile LoadLevel _level = LoadLevel.Light;
    private readonly ManualResetEventSlim _ready = new(false);

    public string? Error { get; private set; }
    public long LaunchCount;

    public bool Start(LoadLevel level)
    {
        _level = level;
        _stop = false;
        _thread = new Thread(Worker) { IsBackground = true, Name = "CudaLoad" };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(15));
        return Error == null;
    }

    public void SetLevel(LoadLevel level) => _level = level;

    public void Stop()
    {
        _stop = true;
        _thread?.Join(TimeSpan.FromSeconds(5));
        _thread = null;
    }

    private void Worker()
    {
        IntPtr ctx = IntPtr.Zero, module = IntPtr.Zero, func = IntPtr.Zero, dOut = IntPtr.Zero;
        IntPtr pOut = IntPtr.Zero, pIters = IntPtr.Zero, pParams = IntPtr.Zero;
        try
        {
            Check(cuInit(0), "cuInit");
            Check(cuDeviceGet(out int dev, 0), "cuDeviceGet");
            Check(cuCtxCreate_v2(out ctx, 0, dev), "cuCtxCreate");

            byte[] ptx = Encoding.ASCII.GetBytes(SpinPtx + "\0");
            var handle = GCHandle.Alloc(ptx, GCHandleType.Pinned);
            try
            {
                Check(cuModuleLoadData(out module, handle.AddrOfPinnedObject()), "cuModuleLoadData (PTX JIT)");
            }
            finally
            {
                handle.Free();
            }

            Check(cuModuleGetFunction(out func, module, "spin"), "cuModuleGetFunction");
            Check(cuMemAlloc_v2(out dOut, (UIntPtr)(4 * 1024)), "cuMemAlloc");

            pOut = Marshal.AllocHGlobal(8);
            pIters = Marshal.AllocHGlobal(4);
            pParams = Marshal.AllocHGlobal(IntPtr.Size * 2);
            Marshal.WriteInt64(pOut, dOut.ToInt64());
            Marshal.WriteIntPtr(pParams, 0, pOut);
            Marshal.WriteIntPtr(pParams, IntPtr.Size, pIters);

            _ready.Set();

            while (!_stop)
            {
                bool heavy = _level == LoadLevel.Heavy;
                uint blocks = heavy ? 1360u : 1u;
                uint threads = heavy ? 256u : 32u;
                uint iters = heavy ? 400_000u : 8_000_000u;
                Marshal.WriteInt32(pIters, (int)iters);

                Check(cuLaunchKernel(func, blocks, 1, 1, threads, 1, 1, 0, IntPtr.Zero, pParams, IntPtr.Zero), "cuLaunchKernel");
                Check(cuCtxSynchronize(), "cuCtxSynchronize");
                Interlocked.Increment(ref LaunchCount);
            }
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            _ready.Set();
        }
        finally
        {
            if (dOut != IntPtr.Zero) cuMemFree_v2(dOut);
            if (module != IntPtr.Zero) cuModuleUnload(module);
            if (ctx != IntPtr.Zero) cuCtxDestroy_v2(ctx);
            if (pOut != IntPtr.Zero) Marshal.FreeHGlobal(pOut);
            if (pIters != IntPtr.Zero) Marshal.FreeHGlobal(pIters);
            if (pParams != IntPtr.Zero) Marshal.FreeHGlobal(pParams);
        }
    }

    private static void Check(int rc, string what)
    {
        if (rc != 0) throw new InvalidOperationException($"{what} failed (CUresult {rc})");
    }

    public void Dispose()
    {
        Stop();
        _ready.Dispose();
    }

    [DllImport("nvcuda.dll")] private static extern int cuInit(uint flags);
    [DllImport("nvcuda.dll")] private static extern int cuDeviceGet(out int device, int ordinal);
    [DllImport("nvcuda.dll")] private static extern int cuCtxCreate_v2(out IntPtr ctx, uint flags, int dev);
    [DllImport("nvcuda.dll")] private static extern int cuCtxDestroy_v2(IntPtr ctx);
    [DllImport("nvcuda.dll")] private static extern int cuCtxSynchronize();
    [DllImport("nvcuda.dll")] private static extern int cuModuleLoadData(out IntPtr module, IntPtr image);
    [DllImport("nvcuda.dll")] private static extern int cuModuleUnload(IntPtr module);
    [DllImport("nvcuda.dll", CharSet = CharSet.Ansi)] private static extern int cuModuleGetFunction(out IntPtr func, IntPtr module, string name);
    [DllImport("nvcuda.dll")] private static extern int cuMemAlloc_v2(out IntPtr dptr, UIntPtr bytesize);
    [DllImport("nvcuda.dll")] private static extern int cuMemFree_v2(IntPtr dptr);
    [DllImport("nvcuda.dll")]
    private static extern int cuLaunchKernel(
        IntPtr f, uint gridX, uint gridY, uint gridZ,
        uint blockX, uint blockY, uint blockZ,
        uint sharedMemBytes, IntPtr stream, IntPtr kernelParams, IntPtr extra);
}
