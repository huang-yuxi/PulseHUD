using PulseHUD.Core.Models;
using PulseHUD.Core.Services;
using Xunit;

namespace PulseHUD.Core.Tests;

public class FrameMetricsCalculatorTests
{
    [Fact]
    public void Steady120Fps_ComputesAccurateAverageAndLows()
    {
        var calc = new FrameMetricsCalculator(windowCapacity: 500, sparklineCapacity: 60);
        long t0 = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc).Ticks;

        // 120 frames at 8.333ms (120 FPS)
        for (int i = 0; i < 120; i++)
        {
            long ts = t0 + TimeSpan.FromMilliseconds(i * 8.333).Ticks;
            calc.AddFrame(8.333, 6.2, "Cyberpunk2077.exe", 4242, "Hardware: Independent Flip", ts);
        }

        long now = t0 + TimeSpan.FromMilliseconds(120 * 8.333 + 5).Ticks;
        var snap = calc.ComputeSnapshot(now);

        Assert.True(snap.IsActive3D);
        Assert.InRange(snap.Fps, 119.5, 120.5);
        Assert.InRange(snap.AverageFps, 119.5, 120.5);
        Assert.InRange(snap.OnePercentLowFps, 119.5, 120.5);
        Assert.InRange(snap.PointOnePercentLowFps, 119.5, 120.5);
        Assert.InRange(snap.GpuBusyMs, 6.1, 6.3);
        Assert.Equal("Cyberpunk2077.exe", snap.ActiveProcessName);
        Assert.Equal(60, snap.FrameTimeHistory.Count);
        Assert.Equal(AlertSeverity.Normal, snap.FramePacingSeverity);
    }

    [Fact]
    public void StutterSpikes_LowerOnePercentLowAndTriggerAlert()
    {
        var calc = new FrameMetricsCalculator(windowCapacity: 500, sparklineCapacity: 120);
        long t0 = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc).Ticks;

        // 98 smooth frames at 10ms (100 FPS) + 2 severe 40ms spikes (25 FPS)
        for (int i = 0; i < 98; i++)
        {
            long ts = t0 + TimeSpan.FromMilliseconds(i * 10).Ticks;
            calc.AddFrame(10.0, 8.0, "Game.exe", 1001, "Hardware: Independent Flip", ts);
        }
        calc.AddFrame(40.0, 12.0, "Game.exe", 1001, "Hardware: Independent Flip", t0 + TimeSpan.FromMilliseconds(990).Ticks);
        calc.AddFrame(40.0, 12.0, "Game.exe", 1001, "Hardware: Independent Flip", t0 + TimeSpan.FromMilliseconds(1030).Ticks);

        var snap = calc.ComputeSnapshot(t0 + TimeSpan.FromMilliseconds(1040).Ticks, spikeMultiplier: 2.2);

        Assert.True(snap.IsActive3D);
        Assert.True(snap.OnePercentLowFps < 35.0, $"Expected 1% low < 35 FPS, got {snap.OnePercentLowFps}");
        Assert.Equal(AlertSeverity.Critical, snap.FramePacingSeverity);
    }

    [Fact]
    public void IdleTimeout_ReturnsEmptyMetrics()
    {
        var calc = new FrameMetricsCalculator();
        long t0 = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc).Ticks;
        calc.AddFrame(8.0, 5.0, "Game.exe", 1001, "Composed: Flip", t0);

        var snap = calc.ComputeSnapshot(t0 + TimeSpan.FromSeconds(3.0).Ticks, idleTimeoutSeconds: 2.0);
        Assert.False(snap.IsActive3D);
        Assert.Equal(0, snap.Fps);
    }

    [Fact]
    public void ProcessSwitch_ResetsHistoryCleanly()
    {
        var calc = new FrameMetricsCalculator();
        long t0 = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc).Ticks;

        for (int i = 0; i < 30; i++)
            calc.AddFrame(16.67, 10.0, "GameA.exe", 100, "Flip", t0 + i * 10000);

        calc.AddFrame(5.0, 4.0, "GameB.exe", 200, "Independent Flip", t0 + 400000);
        var snap = calc.ComputeSnapshot(t0 + 410000);

        Assert.Equal("GameB.exe", snap.ActiveProcessName);
        Assert.Equal(200, snap.ActiveProcessId);
        Assert.InRange(snap.Fps, 199.0, 201.0);
        Assert.Single(snap.FrameTimeHistory);
    }

    [Fact]
    public void ClassifyBottleneck_DistinguishesGpuCpuCappedAndBalanced()
    {
        // GPU-bound: FrameTime 10ms, GPUBusy 9.5ms (95%), CPUBusy 4.2ms
        Assert.Equal(BottleneckKind.GpuBound,
            FrameMetricsCalculator.ClassifyBottleneck(frameTimeMs: 10.0, gpuBusyMs: 9.5, cpuBusyMs: 4.2));

        // CPU-bound: FrameTime 10ms, GPUBusy 5.5ms (55%), CPUBusy 8.6ms (86%)
        Assert.Equal(BottleneckKind.CpuBound,
            FrameMetricsCalculator.ClassifyBottleneck(frameTimeMs: 10.0, gpuBusyMs: 5.5, cpuBusyMs: 8.6));

        // FPS-capped (e.g. 240Hz cap): FrameTime 4.17ms, GPUBusy 2.4ms (57%), CPUBusy 2.0ms (48%)
        Assert.Equal(BottleneckKind.FpsCapped,
            FrameMetricsCalculator.ClassifyBottleneck(frameTimeMs: 4.17, gpuBusyMs: 2.4, cpuBusyMs: 2.0));

        // Balanced: FrameTime 10ms, GPUBusy 8.2ms, CPUBusy 7.5ms
        Assert.Equal(BottleneckKind.Balanced,
            FrameMetricsCalculator.ClassifyBottleneck(frameTimeMs: 10.0, gpuBusyMs: 8.2, cpuBusyMs: 7.5));

        // Fallback when CPUBusy is NA (0): uses maxCpuCoreLoadPct
        Assert.Equal(BottleneckKind.CpuBound,
            FrameMetricsCalculator.ClassifyBottleneck(frameTimeMs: 10.0, gpuBusyMs: 6.0, cpuBusyMs: 0, maxCpuCoreLoadPct: 82.0));
        Assert.Equal(BottleneckKind.FpsCapped,
            FrameMetricsCalculator.ClassifyBottleneck(frameTimeMs: 4.17, gpuBusyMs: 2.2, cpuBusyMs: 0, maxCpuCoreLoadPct: 35.0));
    }
}
