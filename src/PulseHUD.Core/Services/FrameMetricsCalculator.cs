using PulseHUD.Core.Models;

namespace PulseHUD.Core.Services;

/// <summary>
/// Lock-protected rolling calculator for FPS, Frame Time, 1% Low, 0.1% Low, and sparkline history.
/// </summary>
public sealed class FrameMetricsCalculator
{
    private readonly object _sync = new();
    private readonly double[] _frameTimesMs;
    private readonly double[] _gpuBusyMs;
    private readonly double[] _cpuBusyMs;
    private readonly long[] _timestampsTicks;
    private readonly float[] _sparklineBuffer;
    private int _writeIndex;
    private int _count;
    private int _sparkWriteIndex;
    private int _sparkCount;

    private string _activeProcessName = string.Empty;
    private int _activeProcessId;
    private string _presentMode = "Idle";
    private long _lastFrameTicks;

    public int WindowCapacity { get; }
    public int SparklineCapacity { get; }

    public FrameMetricsCalculator(int windowCapacity = 3000, int sparklineCapacity = 120)
    {
        WindowCapacity = Math.Max(60, windowCapacity);
        SparklineCapacity = Math.Max(20, sparklineCapacity);
        _frameTimesMs = new double[WindowCapacity];
        _gpuBusyMs = new double[WindowCapacity];
        _cpuBusyMs = new double[WindowCapacity];
        _timestampsTicks = new long[WindowCapacity];
        _sparklineBuffer = new float[SparklineCapacity];
    }

    public void AddFrame(
        double frameTimeMs,
        double gpuBusyMs,
        string processName,
        int processId,
        string presentMode,
        long timestampTicks,
        double cpuBusyMs = 0)
    {
        if (double.IsNaN(frameTimeMs) || double.IsInfinity(frameTimeMs) || frameTimeMs <= 0.05 || frameTimeMs > 5000.0)
        {
            return;
        }

        lock (_sync)
        {
            if (_activeProcessId != processId && processId > 0)
            {
                // Switched to a different game/process — reset rolling buffers for instant accuracy
                _count = 0;
                _writeIndex = 0;
                _sparkCount = 0;
                _sparkWriteIndex = 0;
            }

            _activeProcessId = processId;
            _activeProcessName = processName;
            if (!string.IsNullOrWhiteSpace(presentMode))
            {
                _presentMode = presentMode;
            }
            _lastFrameTicks = timestampTicks;

            _frameTimesMs[_writeIndex] = frameTimeMs;
            _gpuBusyMs[_writeIndex] = double.IsFinite(gpuBusyMs) && gpuBusyMs >= 0 ? gpuBusyMs : 0;
            _cpuBusyMs[_writeIndex] = double.IsFinite(cpuBusyMs) && cpuBusyMs >= 0 ? cpuBusyMs : 0;
            _timestampsTicks[_writeIndex] = timestampTicks;
            _writeIndex = (_writeIndex + 1) % WindowCapacity;
            if (_count < WindowCapacity) _count++;

            _sparklineBuffer[_sparkWriteIndex] = (float)frameTimeMs;
            _sparkWriteIndex = (_sparkWriteIndex + 1) % SparklineCapacity;
            if (_sparkCount < SparklineCapacity) _sparkCount++;
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            _count = 0;
            _writeIndex = 0;
            _sparkCount = 0;
            _sparkWriteIndex = 0;
            _activeProcessId = 0;
            _activeProcessName = string.Empty;
            _presentMode = "Idle";
            _lastFrameTicks = 0;
        }
    }

    public FrameMetrics ComputeSnapshot(
        long nowTicks,
        double idleTimeoutSeconds = 2.0,
        double spikeMultiplier = 2.2,
        double gpuUtilizationFallbackPct = 0,
        double maxCpuCoreLoadFallbackPct = 0)
    {
        double[] recentFrames;
        double[] recentGpuBusy;
        double[] recentCpuBusy;
        float[] sparkline;
        string procName;
        int procId;
        string presentMode;
        long lastTicks;

        lock (_sync)
        {
            if (_count == 0 || (nowTicks - _lastFrameTicks) > TimeSpan.FromSeconds(idleTimeoutSeconds).Ticks)
            {
                return FrameMetrics.Empty;
            }

            // Collect frames: 30s rolling for Session Avg FPS, 10s for 1%/0.1% Lows, 1s for Instant FPS
            long thirtySecCutoff = nowTicks - TimeSpan.FromSeconds(30.0).Ticks;
            long tenSecCutoff = nowTicks - TimeSpan.FromSeconds(10.0).Ticks;
            long oneSecCutoff = nowTicks - TimeSpan.FromSeconds(1.0).Ticks;

            var avgWindowList = new List<double>(_count);
            var lowWindowList = new List<double>(Math.Min(_count, 1500));
            var oneSecFrames = new List<double>(Math.Min(_count, 360));
            var oneSecGpuBusy = new List<double>(Math.Min(_count, 360));
            var oneSecCpuBusy = new List<double>(Math.Min(_count, 360));

            for (int i = 0; i < _count; i++)
            {
                int idx = (_writeIndex - 1 - i + WindowCapacity) % WindowCapacity;
                long ts = _timestampsTicks[idx];
                if (ts < thirtySecCutoff && avgWindowList.Count >= 60)
                {
                    break;
                }
                double ft = _frameTimesMs[idx];
                avgWindowList.Add(ft);

                if (ts >= tenSecCutoff || lowWindowList.Count < 60)
                {
                    lowWindowList.Add(ft);
                }

                if (ts >= oneSecCutoff)
                {
                    oneSecFrames.Add(ft);
                    if (_gpuBusyMs[idx] > 0) oneSecGpuBusy.Add(_gpuBusyMs[idx]);
                    if (_cpuBusyMs[idx] > 0) oneSecCpuBusy.Add(_cpuBusyMs[idx]);
                }
            }

            if (oneSecFrames.Count == 0 && avgWindowList.Count > 0)
            {
                int fallbackCount = Math.Min(avgWindowList.Count, 30);
                for (int i = 0; i < fallbackCount; i++)
                {
                    oneSecFrames.Add(avgWindowList[i]);
                }
            }

            recentFrames = lowWindowList.ToArray();
            recentGpuBusy = oneSecGpuBusy.ToArray();
            recentCpuBusy = oneSecCpuBusy.ToArray();

            sparkline = new float[_sparkCount];
            int oldestSpark = (_sparkWriteIndex - _sparkCount + SparklineCapacity) % SparklineCapacity;
            for (int i = 0; i < _sparkCount; i++)
            {
                sparkline[i] = _sparklineBuffer[(oldestSpark + i) % SparklineCapacity];
            }

            procName = _activeProcessName;
            procId = _activeProcessId;
            presentMode = _presentMode;
            lastTicks = _lastFrameTicks;

            // Compute current 1s FPS, 30s rolling Avg FPS, and GPU/CPU busy
            double curFtMs = oneSecFrames.Average();
            double fps = curFtMs > 0 ? 1000.0 / curFtMs : 0;
            double avgWindowFtMs = avgWindowList.Count > 0 ? avgWindowList.Average() : curFtMs;
            double avgFps = avgWindowFtMs > 0 ? 1000.0 / avgWindowFtMs : fps;
            double avgGpuBusyMs = recentGpuBusy.Length > 0 ? recentGpuBusy.Average() : 0;
            double avgCpuBusyMs = recentCpuBusy.Length > 0 ? recentCpuBusy.Average() : 0;

            double gpuBusyPct = avgGpuBusyMs > 0 && curFtMs > 0
                ? Math.Clamp((avgGpuBusyMs / curFtMs) * 100.0, 0.0, 100.0)
                : Math.Clamp(gpuUtilizationFallbackPct, 0.0, 100.0);

            var bottleneck = ClassifyBottleneck(
                frameTimeMs: curFtMs,
                gpuBusyMs: avgGpuBusyMs,
                cpuBusyMs: avgCpuBusyMs,
                gpuUtilFallbackPct: gpuUtilizationFallbackPct,
                maxCpuCoreLoadPct: maxCpuCoreLoadFallbackPct);

            // 1% Low = 99th percentile frame time; 0.1% Low = 99.9th percentile frame time
            Array.Sort(recentFrames);
            double p99Ft = Percentile(recentFrames, 0.99);
            double p999Ft = Percentile(recentFrames, 0.999);
            double medianFt = Percentile(recentFrames, 0.50);

            double onePctLow = p99Ft > 0 ? 1000.0 / p99Ft : fps;
            double pointOnePctLow = p999Ft > 0 ? 1000.0 / p999Ft : onePctLow;

            // Detect recent frametime stutter spike in last 10 frames
            var severity = AlertSeverity.Normal;
            if (medianFt > 0 && sparkline.Length >= 5)
            {
                int tail = Math.Min(10, sparkline.Length);
                double maxRecent = 0;
                for (int i = sparkline.Length - tail; i < sparkline.Length; i++)
                {
                    if (sparkline[i] > maxRecent) maxRecent = sparkline[i];
                }
                if (maxRecent >= medianFt * (spikeMultiplier * 1.4) && maxRecent > 25.0)
                    severity = AlertSeverity.Critical;
                else if (maxRecent >= medianFt * spikeMultiplier && maxRecent > 18.0)
                    severity = AlertSeverity.Warning;
            }

            _ = lastTicks;
            return new FrameMetrics(
                Fps: fps,
                AverageFps: avgFps,
                OnePercentLowFps: onePctLow,
                PointOnePercentLowFps: pointOnePctLow,
                FrameTimeMs: curFtMs,
                GpuBusyMs: avgGpuBusyMs,
                CpuBusyMs: avgCpuBusyMs,
                GpuBusyPct: gpuBusyPct,
                Bottleneck: bottleneck,
                PresentMode: presentMode,
                ActiveProcessName: procName,
                ActiveProcessId: procId,
                IsActive3D: true,
                FrameTimeHistory: sparkline,
                FramePacingSeverity: severity
            );
        }
    }

    /// <summary>
    /// Classifies real-time frame limiter using Intel PresentMon's GPU Busy vs CPU Busy vs FrameTime methodology.
    /// </summary>
    public static BottleneckKind ClassifyBottleneck(
        double frameTimeMs,
        double gpuBusyMs,
        double cpuBusyMs,
        double gpuUtilFallbackPct = 0,
        double maxCpuCoreLoadPct = 0)
    {
        if (frameTimeMs <= 0.1) return BottleneckKind.None;

        if (gpuBusyMs > 0.05)
        {
            double gpuRatio = gpuBusyMs / frameTimeMs;
            double cpuRatio = cpuBusyMs > 0.05 ? cpuBusyMs / frameTimeMs : 0;

            if (gpuRatio >= 0.88)
                return BottleneckKind.GpuBound;

            if (cpuBusyMs > 0.05)
            {
                if (cpuRatio >= 0.78 || (cpuBusyMs > gpuBusyMs * 1.15 && gpuRatio < 0.84))
                    return BottleneckKind.CpuBound;
                if (gpuRatio < 0.76 && cpuRatio < 0.72)
                    return BottleneckKind.FpsCapped;
                return gpuBusyMs >= cpuBusyMs * 1.15 ? BottleneckKind.GpuBound : BottleneckKind.Balanced;
            }

            // Fallback when PresentMon CPUBusy is NA
            if (gpuRatio <= 0.76)
                return maxCpuCoreLoadPct >= 65.0 ? BottleneckKind.CpuBound : BottleneckKind.FpsCapped;

            return BottleneckKind.Balanced;
        }

        // Fallback when GPUBusy is unavailable (e.g., older driver / v1 metrics)
        if (gpuUtilFallbackPct >= 92.0) return BottleneckKind.GpuBound;
        if (gpuUtilFallbackPct > 0 && gpuUtilFallbackPct <= 75.0)
            return maxCpuCoreLoadPct >= 65.0 ? BottleneckKind.CpuBound : BottleneckKind.FpsCapped;

        return BottleneckKind.Balanced;
    }

    internal static double Percentile(double[] sortedAscending, double p)
    {
        if (sortedAscending.Length == 0) return 0;
        if (sortedAscending.Length == 1) return sortedAscending[0];

        double position = p * (sortedAscending.Length - 1);
        int lower = (int)Math.Floor(position);
        int upper = (int)Math.Ceiling(position);
        if (lower == upper) return sortedAscending[lower];

        double weight = position - lower;
        return sortedAscending[lower] + (sortedAscending[upper] - sortedAscending[lower]) * weight;
    }
}
