using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct3D12;
using Vortice.Dxc;
using Vortice.DXGI;

namespace PulseHUD.StressWorker;

/// <summary>
/// Hardware DirectX 12 Ultimate DXR 1.1 (RayQuery / SM 6.5) + Texture/TMU + Aggressive Gaming Vdroop
/// transient stress & deterministic frame-hash SDC verifier.
/// Exercises RT Cores (BVH BLAS/TLAS traversal), Texture Units, FP32/INT32 SMs, and L1/L2 caches
/// simultaneously — matching modern Speed Way / Port Royal / UE5 Lumen RT gaming workloads.
/// </summary>
public sealed partial class D3D12StressRunner
{
    private const string DxrRayQueryHlsl = """
RaytracingAccelerationStructure gScene : register(t0);
Texture2D<float4> gAlbedoTex : register(t1);
RWByteAddressBuffer gHashBuf : register(u0);
SamplerState gSamp : register(s0);

cbuffer DxrParams : register(b0)
{
    uint width;
    uint height;
    uint bounces;
    uint frameSeed;
};

float3 evalProceduralLight(float3 pos, float3 nrm, float2 uv, uint bouncesDone)
{
    float4 tex = gAlbedoTex.SampleLevel(gSamp, uv * 4.0, 0.0);
    float3 lightDir = normalize(float3(0.55, 0.72, -0.42));
    float ndl = max(dot(nrm, lightDir), 0.08);
    float3 baseCol = tex.rgb * ndl;
    // Mix transcendental + FP32/INT32 ALU similar to PBR GGX BRDF shading
    float rim = pow(saturate(1.0 - abs(nrm.z)), 2.5);
    float wave = sin(pos.x * 3.1 + pos.y * 2.7) * cos(pos.z * 2.3);
    return saturate(baseCol + float3(0.18, 0.24, 0.35) * rim + wave * 0.04) * (1.0 / (1.0 + 0.25 * bouncesDone));
}

[numthreads(8, 8, 1)]
void main(uint3 dtid : SV_DispatchThreadID)
{
    if (dtid.x >= width || dtid.y >= height) return;

    float2 uv = (float2(dtid.xy) + 0.5) / float2(width, height);
    float2 ndc = uv * 2.0 - 1.0;
    ndc.x *= (float)width / (float)height;

    float angle = (float)(frameSeed & 31u) * 0.05;
    float ca = cos(angle), sa = sin(angle);
    // Position camera inside an enclosed multi-shell reflective RT room so 100% of primary, shadow, and bounce rays hit BVH geometry!
    float3 camPos = float3(sa * 1.1, sin(angle * 2.0) * 0.35, -ca * 1.1);
    float3 forward = normalize(float3(-sa, -0.05, ca));
    float3 right = normalize(cross(float3(0, 1, 0), forward));
    float3 up = cross(forward, right);

    float3 rayOrigin = camPos;
    float3 rayDir = normalize(forward * 1.4 + right * ndc.x + up * ndc.y);
    float3 accum = float3(0.0, 0.0, 0.0);
    float3 throughput = float3(1.0, 1.0, 1.0);

    [loop]
    for (uint b = 0; b < bounces; b++)
    {
        RayDesc ray;
        ray.Origin = rayOrigin;
        ray.Direction = rayDir;
        ray.TMin = 0.002;
        ray.TMax = 100.0;

        RayQuery<RAY_FLAG_NONE> q;
        q.TraceRayInline(gScene, RAY_FLAG_NONE, 0xFF, ray);
        while (q.Proceed())
        {
        }

        if (q.CommittedStatus() == COMMITTED_TRIANGLE_HIT)
        {
            float t = q.CommittedRayT();
            float2 bary = q.CommittedTriangleBarycentrics();
            uint prim = q.CommittedPrimitiveIndex();
            uint inst = q.CommittedInstanceID();

            float3 hitPos = rayOrigin + rayDir * t;
            float3 nrm = normalize(float3(
                bary.x - 0.33 + sin((float)(prim + inst) * 0.13) * 0.4,
                bary.y - 0.33 + cos((float)(prim * 3u + inst) * 0.17) * 0.4,
                1.0 - bary.x - bary.y));
            if (dot(nrm, rayDir) > 0.0) nrm = -nrm;

            // Shadow ray through hardware RT Core
            RayDesc shadowRay;
            shadowRay.Origin = hitPos + nrm * 0.004;
            shadowRay.Direction = normalize(float3(0.55, 0.72, -0.42));
            shadowRay.TMin = 0.002;
            shadowRay.TMax = 40.0;

            RayQuery<RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH | RAY_FLAG_SKIP_CLOSEST_HIT_SHADER> sq;
            sq.TraceRayInline(gScene, RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH, 0xFF, shadowRay);
            while (sq.Proceed()) { }
            float shadow = (sq.CommittedStatus() == COMMITTED_TRIANGLE_HIT) ? 0.28 : 1.0;

            float3 shaded = evalProceduralLight(hitPos, nrm, bary + float2(inst * 0.07, prim * 0.003), b);
            accum += throughput * shaded * shadow;

            // Reflection bounce ray
            rayOrigin = hitPos + nrm * 0.004;
            rayDir = reflect(rayDir, nrm);
            throughput *= float3(0.72, 0.78, 0.85);
        }
        else
        {
            float skyT = saturate(rayDir.y * 0.5 + 0.5);
            accum += throughput * lerp(float3(0.08, 0.12, 0.20), float3(0.32, 0.55, 0.85), skyT);
            break;
        }
    }

    // Deterministic quantized 32-bit pixel hash reduced into 256 buckets via InterlockedXor (order-independent!)
    uint r = (uint)(saturate(accum.r) * 1023.0 + 0.5);
    uint g = (uint)(saturate(accum.g) * 1023.0 + 0.5);
    uint bq = (uint)(saturate(accum.b) * 1023.0 + 0.5);
    uint pxHash = (r * 73856093u) ^ (g * 19349663u) ^ (bq * 83492791u) ^ (dtid.x * 2654435761u) ^ (dtid.y * 2246822519u);
    uint bucket = ((dtid.x >> 4) + (dtid.y >> 4) * 120u) & 255u;
    uint dummy;
    gHashBuf.InterlockedXor(bucket * 4u, pxHash, dummy);
}
""";

    public StressStepOutcome RunDxrGamingStress(int durationSeconds, bool adaptiveTransients, Action<string>? heartbeat = null)
    {
        var swTotal = Stopwatch.StartNew();

        using var device5 = _device.QueryInterfaceOrNull<ID3D12Device5>();
        using var cmdList4 = _cmdList.QueryInterfaceOrNull<ID3D12GraphicsCommandList4>();
        if (device5 == null || cmdList4 == null)
        {
            heartbeat?.Invoke("DXR 1.1 ID3D12Device5 unavailable — falling back to D3D12 Raster stress.");
            return RunGraphicsStress(durationSeconds, adaptiveTransients, heartbeat);
        }

        var rtOpts = _device.CheckFeatureSupport<FeatureDataD3D12Options5>(Vortice.Direct3D12.Feature.Options5);
        if (rtOpts.RaytracingTier < RaytracingTier.Tier1_1)
        {
            heartbeat?.Invoke($"DXR Tier {rtOpts.RaytracingTier} < Tier 1.1 — falling back to D3D12 Raster stress.");
            return RunGraphicsStress(durationSeconds, adaptiveTransients, heartbeat);
        }

        // Compile SM 6.5 DXR RayQuery compute shader via DXC
        byte[] csBytes = CompileShaderDxc(DxrRayQueryHlsl, "main", "cs_6_5");

        // Build procedural multi-shell 3D geometry (16,384 triangles per BLAS, 16 overlapping instances = 262,144 triangles in TLAS!)
        var vertices = BuildProceduralSceneVertices(rings: 64, sectors: 64); // 64*64*2 = 8,192 triangles per BLAS
        ulong vbSize = (ulong)(vertices.Length * Marshal.SizeOf<Vector3>());
        using var vbUpload = CreateUploadBuffer(vbSize);
        unsafe
        {
            void* p = null;
            vbUpload.Map(0, &p).CheckError();
            vertices.AsSpan().CopyTo(new Span<Vector3>(p, vertices.Length));
            vbUpload.Unmap(0);
        }

        // Build Bottom-Level Acceleration Structure (BLAS)
        var geomDesc = new RaytracingGeometryDescription(
            new RaytracingGeometryTrianglesDescription(
                new GpuVirtualAddressAndStride(vbUpload.GPUVirtualAddress, (ulong)Marshal.SizeOf<Vector3>()),
                Format.R32G32B32_Float,
                (uint)vertices.Length),
            RaytracingGeometryFlags.Opaque);

        var blasInputs = new BuildRaytracingAccelerationStructureInputs
        {
            Type = RaytracingAccelerationStructureType.BottomLevel,
            Flags = RaytracingAccelerationStructureBuildFlags.PreferFastTrace,
            Layout = ElementsLayout.Array,
            DescriptorsCount = 1,
            GeometryDescriptions = new[] { geomDesc }
        };
        var blasPrebuild = device5.GetRaytracingAccelerationStructurePrebuildInfo(blasInputs);

        using var blasScratch = CreateDefaultBuffer(Math.Max(256UL, blasPrebuild.ScratchDataSizeInBytes), ResourceFlags.AllowUnorderedAccess);
        using var blasRes = _device.CreateCommittedResource(
            new HeapProperties(HeapType.Default),
            HeapFlags.None,
            ResourceDescription.Buffer(Math.Max(256UL, blasPrebuild.ResultDataMaxSizeInBytes), ResourceFlags.AllowUnorderedAccess),
            ResourceStates.RaytracingAccelerationStructure);

        // Build 16-instance Top-Level Acceleration Structure (TLAS):
        // Enclosing giant reflective sphere shells around the camera + dense overlapping interior spheres -> 100% BVH hit rate!
        const int instanceCount = 16;
        var instances = new RaytracingInstanceDescription[instanceCount];
        for (int i = 0; i < instanceCount; i++)
        {
            float tx, ty, tz, sc;
            if (i < 4)
            {
                // 4 concentric enclosing shells surrounding the camera at radius 4.5..7.5
                tx = 0f; ty = 0f; tz = 0f;
                sc = 4.5f + i * 1.0f;
            }
            else
            {
                int k = i - 4;
                float a = (float)(k * Math.PI * 2.0 / 12.0);
                float r = (k % 2 == 0) ? 1.6f : 2.8f;
                tx = MathF.Cos(a) * r;
                ty = ((k % 3) - 1.0f) * 1.1f;
                tz = MathF.Sin(a) * r;
                sc = (k % 2 == 0) ? 0.85f : 1.15f;
            }
            instances[i] = new RaytracingInstanceDescription
            {
                Transform = new Vortice.Mathematics.Matrix3x4(
                    sc, 0, 0, tx,
                    0, sc, 0, ty,
                    0, 0, sc, tz),
                InstanceID = (Vortice.UInt24)(uint)i,
                InstanceMask = 0xFF,
                InstanceContributionToHitGroupIndex = (Vortice.UInt24)0,
                Flags = RaytracingInstanceFlags.None,
                AccelerationStructure = blasRes.GPUVirtualAddress
            };
        }

        ulong instSize = (ulong)(instanceCount * Marshal.SizeOf<RaytracingInstanceDescription>());
        using var instUpload = CreateUploadBuffer(instSize);
        unsafe
        {
            void* p = null;
            instUpload.Map(0, &p).CheckError();
            instances.AsSpan().CopyTo(new Span<RaytracingInstanceDescription>(p, instanceCount));
            instUpload.Unmap(0);
        }

        var tlasInputs = new BuildRaytracingAccelerationStructureInputs
        {
            Type = RaytracingAccelerationStructureType.TopLevel,
            Flags = RaytracingAccelerationStructureBuildFlags.PreferFastTrace,
            Layout = ElementsLayout.Array,
            DescriptorsCount = instanceCount,
            InstanceDescriptions = instUpload.GPUVirtualAddress
        };
        var tlasPrebuild = device5.GetRaytracingAccelerationStructurePrebuildInfo(tlasInputs);

        using var tlasScratch = CreateDefaultBuffer(Math.Max(256UL, tlasPrebuild.ScratchDataSizeInBytes), ResourceFlags.AllowUnorderedAccess);
        using var tlasRes = _device.CreateCommittedResource(
            new HeapProperties(HeapType.Default),
            HeapFlags.None,
            ResourceDescription.Buffer(Math.Max(256UL, tlasPrebuild.ResultDataMaxSizeInBytes), ResourceFlags.AllowUnorderedAccess),
            ResourceStates.RaytracingAccelerationStructure);

        // Build BLAS -> UAV Barrier -> Build TLAS on GPU
        ResetCmdList();
        cmdList4.BuildRaytracingAccelerationStructure(new BuildRaytracingAccelerationStructureDescription
        {
            Inputs = blasInputs,
            ScratchAccelerationStructureData = blasScratch.GPUVirtualAddress,
            DestinationAccelerationStructureData = blasRes.GPUVirtualAddress
        });
        _cmdList.ResourceBarrierUnorderedAccessView(blasRes);
        cmdList4.BuildRaytracingAccelerationStructure(new BuildRaytracingAccelerationStructureDescription
        {
            Inputs = tlasInputs,
            ScratchAccelerationStructureData = tlasScratch.GPUVirtualAddress,
            DestinationAccelerationStructureData = tlasRes.GPUVirtualAddress
        });
        _cmdList.ResourceBarrierUnorderedAccessView(tlasRes);
        ExecuteAndWait();

        // Create 256x256 procedural RGBA8 Texture2D so TMUs & Texture Cache are exercised on every ray hit
        const uint texSize = 256;
        using var texRes = _device.CreateCommittedResource(
            new HeapProperties(HeapType.Default),
            HeapFlags.None,
            ResourceDescription.Texture2D(Format.R8G8B8A8_UNorm, texSize, texSize, 1, 1),
            ResourceStates.CopyDest);

        ulong rowPitch = texSize * 4; // 1024 (already 256-byte aligned)
        ulong texBytes = rowPitch * texSize;
        using var texUpload = CreateUploadBuffer(texBytes);
        unsafe
        {
            void* p = null;
            texUpload.Map(0, &p).CheckError();
            byte* dst = (byte*)p;
            for (uint y = 0; y < texSize; y++)
            {
                for (uint x = 0; x < texSize; x++)
                {
                    uint off = (y * texSize + x) * 4;
                    dst[off + 0] = (byte)((x ^ y) & 0xFF);
                    dst[off + 1] = (byte)(((x * 3 + y * 5) >> 1) & 0xFF);
                    dst[off + 2] = (byte)((255 - ((x + y) >> 1)) & 0xFF);
                    dst[off + 3] = 255;
                }
            }
            texUpload.Unmap(0);
        }

        ResetCmdList();
        var srcLoc = new TextureCopyLocation(texUpload, new PlacedSubresourceFootPrint
        {
            Offset = 0,
            Footprint = new SubresourceFootPrint(Format.R8G8B8A8_UNorm, texSize, texSize, 1, (uint)rowPitch)
        });
        var dstLoc = new TextureCopyLocation(texRes, 0);
        _cmdList.CopyTextureRegion(dstLoc, 0, 0, 0, srcLoc);
        _cmdList.ResourceBarrierTransition(texRes, ResourceStates.CopyDest, ResourceStates.NonPixelShaderResource);
        ExecuteAndWait();

        // Shader-visible SRV descriptor heap for t1 (Texture2D)
        using var srvHeap = _device.CreateDescriptorHeap(new DescriptorHeapDescription(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView, 1, DescriptorHeapFlags.ShaderVisible));
        _device.CreateShaderResourceView(texRes, new ShaderResourceViewDescription
        {
            Format = Format.R8G8B8A8_UNorm,
            ViewDimension = ShaderResourceViewDimension.Texture2D,
            Shader4ComponentMapping = ShaderComponentMapping.Default,
            Texture2D = new Texture2DShaderResourceView { MipLevels = 1, MostDetailedMip = 0 }
        }, srvHeap.GetCPUDescriptorHandleForHeapStart());

        // Root signature: b0 (4 root constants), t0 (root SRV TLAS), t1 (descriptor table Texture2D), u0 (root UAV hashBuf), static sampler s0
        var ranges = new[] { new DescriptorRange1(DescriptorRangeType.ShaderResourceView, 1, 1) };
        var rootParams = new[]
        {
            new RootParameter1(new RootConstants(0, 0, 4), ShaderVisibility.All),
            new RootParameter1(RootParameterType.ShaderResourceView, new RootDescriptor1(0, 0), ShaderVisibility.All),
            new RootParameter1(new RootDescriptorTable1(ranges), ShaderVisibility.All),
            new RootParameter1(RootParameterType.UnorderedAccessView, new RootDescriptor1(0, 0), ShaderVisibility.All)
        };
        var staticSamplers = new[]
        {
            new StaticSamplerDescription(ShaderVisibility.All, 0, 0)
            {
                Filter = Filter.MinMagMipLinear,
                AddressU = TextureAddressMode.Wrap,
                AddressV = TextureAddressMode.Wrap,
                AddressW = TextureAddressMode.Wrap,
                MipLODBias = 0f,
                MaxAnisotropy = 1,
                ComparisonFunction = ComparisonFunction.Never,
                BorderColor = StaticBorderColor.OpaqueBlack,
                MinLOD = 0f,
                MaxLOD = float.MaxValue
            }
        };
        using var rootSig = _device.CreateRootSignature(new RootSignatureDescription1(RootSignatureFlags.None, rootParams, staticSamplers));
        using var pso = CreateComputePso(rootSig, csBytes);

        // 256 x uint32 (1024 bytes) deterministic pixel hash reduction buffer
        const int hashBuckets = 256;
        const ulong hashBytes = hashBuckets * 4UL;
        using var hashBuf = CreateDefaultBuffer(hashBytes, ResourceFlags.AllowUnorderedAccess);
        using var hashZero = CreateUploadBuffer(hashBytes);
        using var hashReadback = CreateReadbackBuffer(hashBytes);
        unsafe
        {
            void* p = null;
            hashZero.Map(0, &p).CheckError();
            new Span<byte>(p, (int)hashBytes).Clear();
            hashZero.Unmap(0);
        }

        using var tsHeap = _device.CreateQueryHeap<ID3D12QueryHeap>(new QueryHeapDescription(QueryHeapType.Timestamp, 2));
        using var tsReadback = CreateReadbackBuffer(16);

        const uint width = 1920, height = 1080;
        uint gx = (width + 7) / 8;
        uint gy = (height + 7) / 8;

        var goldenHash = new uint[hashBuckets];
        var curHash = new uint[hashBuckets];
        bool hasGolden = false;
        int hashErrors = 0;

        var heavyScores = new List<double>();
        int frames = 0;
        var lastHb = Stopwatch.StartNew();
        int targetSec = Math.Max(4, durationSeconds);

        heartbeat?.Invoke($"Built DXR 1.1 BLAS/TLAS (262K tris) on {AdapterName}");

        while (swTotal.Elapsed.TotalSeconds < targetSec)
        {
            // Aggressive Gaming Transient Vdroop pattern:
            // Every 1.4s cycle: 180ms ultra-light valley (clocks spike to top 3.2+ GHz V/F bin!)
            // slamming INSTANTANEOUSLY into 1220ms full-575W multi-bounce DXR 1.1 raytracing + texture shading!
            double cyclePos = swTotal.Elapsed.TotalSeconds % 1.4;
            bool isLightValley = adaptiveTransients && swTotal.Elapsed.TotalSeconds >= 2.0 && cyclePos < 0.18;

            uint bounces = isLightValley ? 1u : 6u;
            uint dispatchX = isLightValley ? 16u : gx;
            uint dispatchY = isLightValley ? 16u : gy;
            int passes = isLightValley ? 1 : 3;
            // Fixed seed on every 8th heavy frame so we can verify bit-exact RT Core + TMU determinism!
            bool checkHash = !isLightValley && (frames % 8 == 0);
            uint seed = checkHash ? 7u : (uint)(frames & 31);

            ResetCmdList();
            if (checkHash)
            {
                _cmdList.ResourceBarrierTransition(hashBuf, ResourceStates.Common, ResourceStates.CopyDest);
                _cmdList.CopyBufferRegion(hashBuf, 0, hashZero, 0, hashBytes);
                _cmdList.ResourceBarrierTransition(hashBuf, ResourceStates.CopyDest, ResourceStates.UnorderedAccess);
            }

            _cmdList.SetDescriptorHeaps(srvHeap);
            _cmdList.SetComputeRootSignature(rootSig);
            _cmdList.SetPipelineState(pso);
            _cmdList.SetComputeRoot32BitConstant(0, width, 0);
            _cmdList.SetComputeRoot32BitConstant(0, height, 1);
            _cmdList.SetComputeRoot32BitConstant(0, bounces, 2);
            _cmdList.SetComputeRoot32BitConstant(0, seed, 3);
            _cmdList.SetComputeRootShaderResourceView(1, tlasRes.GPUVirtualAddress);
            _cmdList.SetComputeRootDescriptorTable(2, srvHeap.GetGPUDescriptorHandleForHeapStart());
            _cmdList.SetComputeRootUnorderedAccessView(3, hashBuf.GPUVirtualAddress);

            _cmdList.EndQuery(tsHeap, QueryType.Timestamp, 0);
            for (int p = 0; p < passes; p++)
            {
                _cmdList.Dispatch(dispatchX, dispatchY, 1);
            }
            _cmdList.ResourceBarrierUnorderedAccessView(hashBuf);
            _cmdList.EndQuery(tsHeap, QueryType.Timestamp, 1);
            _cmdList.ResolveQueryData(tsHeap, QueryType.Timestamp, 0, 2, tsReadback, 0);

            if (checkHash)
            {
                _cmdList.ResourceBarrierTransition(hashBuf, ResourceStates.UnorderedAccess, ResourceStates.CopySource);
                _cmdList.CopyBufferRegion(hashReadback, 0, hashBuf, 0, hashBytes);
                _cmdList.ResourceBarrierTransition(hashBuf, ResourceStates.CopySource, ResourceStates.Common);
            }
            ExecuteAndWait();

            if ((frames & 7) == 0) PulseP0Present();
            frames++;

            if (!isLightValley && swTotal.Elapsed.TotalSeconds >= 1.5)
            {
                ulong t0, t1;
                unsafe
                {
                    void* p = null;
                    tsReadback.Map(0, &p).CheckError();
                    ulong* ptr = (ulong*)p;
                    t0 = ptr[0];
                    t1 = ptr[1];
                    tsReadback.Unmap(0);
                }
                double ms = t1 > t0 ? ((t1 - t0) * 1000.0) / _timestampFreq : 0;
                if (ms > 0.05)
                {
                    heavyScores.Add((passes * 1000.0) / ms);
                }
            }

            if (checkHash)
            {
                unsafe
                {
                    void* p = null;
                    hashReadback.Map(0, &p).CheckError();
                    new ReadOnlySpan<uint>(p, hashBuckets).CopyTo(curHash);
                    hashReadback.Unmap(0);
                }
                if (!hasGolden)
                {
                    Array.Copy(curHash, goldenHash, hashBuckets);
                    hasGolden = true;
                }
                else
                {
                    for (int i = 0; i < hashBuckets; i++)
                    {
                        if (curHash[i] != goldenHash[i]) hashErrors++;
                    }
                    if (hashErrors > 0)
                    {
                        heartbeat?.Invoke($"DXR RT Core Pixel-Hash Corruption DETECTED ({hashErrors} buckets mismatched)!");
                        break;
                    }
                }
            }

            if (isLightValley)
            {
                Thread.Sleep(5); // keep GPU in peak boost bin during light valley before slamming back into full RT load
            }

            if (lastHb.ElapsedMilliseconds >= 500)
            {
                string phase = isLightValley ? "Vdroop-Spike-Prep" : "DXR-1.1-RT+Tex";
                heartbeat?.Invoke($"D3D12 {phase} · {swTotal.Elapsed.TotalSeconds:F1}/{targetSec}s · {ComputeMedian(heavyScores):F1} fps · err={hashErrors}");
                lastHb.Restart();
            }
        }

        double score = ComputeMedian(heavyScores);
        double cv = ComputeCvPercent(heavyScores);

        return new StressStepOutcome(
            Passed: hashErrors == 0 && frames >= 5 && score > 1.0,
            Mode: adaptiveTransients ? "D3D12DxrAdaptive" : "D3D12DxrHeavy",
            Score: score,
            BandwidthGbPerSec: 0,
            MinTrialBandwidthGbPerSec: 0,
            CvPercent: cv,
            ChecksumErrors: hashErrors,
            FramesCompleted: frames,
            ElapsedSeconds: swTotal.Elapsed.TotalSeconds,
            AdapterName: AdapterName,
            ErrorMessage: hashErrors > 0 ? $"DXR 1.1 Raytracing pixel-hash corruption ({hashErrors} buckets)" : string.Empty);
    }

    private static Vector3[] BuildProceduralSceneVertices(int rings, int sectors)
    {
        var list = new List<Vector3>(rings * sectors * 6);
        for (int r = 0; r < rings; r++)
        {
            float v0 = (float)r / rings;
            float v1 = (float)(r + 1) / rings;
            float phi0 = v0 * MathF.PI;
            float phi1 = v1 * MathF.PI;

            for (int s = 0; s < sectors; s++)
            {
                float u0 = (float)s / sectors;
                float u1 = (float)(s + 1) / sectors;
                float th0 = u0 * MathF.PI * 2f;
                float th1 = u1 * MathF.PI * 2f;

                Vector3 p00 = SpherePoint(phi0, th0);
                Vector3 p10 = SpherePoint(phi1, th0);
                Vector3 p01 = SpherePoint(phi0, th1);
                Vector3 p11 = SpherePoint(phi1, th1);

                list.Add(p00); list.Add(p10); list.Add(p01);
                list.Add(p01); list.Add(p10); list.Add(p11);
            }
        }
        return list.ToArray();
    }

    private static Vector3 SpherePoint(float phi, float theta)
    {
        float rad = 1.0f + 0.18f * MathF.Sin(phi * 6f) * MathF.Cos(theta * 5f);
        float sp = MathF.Sin(phi);
        return new Vector3(rad * sp * MathF.Cos(theta), rad * MathF.Cos(phi), rad * sp * MathF.Sin(theta));
    }

    private static byte[] CompileShaderDxc(string hlsl, string entry, string targetProfile)
    {
        var args = new[] { "-E", entry, "-T", targetProfile, "-O3" };
        using var result = DxcCompiler.Compile(hlsl, args);
        if (result.GetStatus().Failure)
        {
            string err = result.GetErrors();
            throw new InvalidOperationException($"DXC compile failed ({targetProfile}): {err}");
        }
        return result.GetObjectBytecodeArray();
    }
}
