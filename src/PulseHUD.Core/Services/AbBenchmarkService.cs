using PulseHUD.Core.Models;

namespace PulseHUD.Core.Services;

public sealed record BenchmarkRunResult(
    string Label,
    string ProfileName,
    int MemOffsetMhz,
    int DurationSeconds,
    int SampleCount,
    double AvgFps,
    double AvgOnePercentLowFps,
    double AvgFrameTimeMs,
    double AvgGpuClockMhz,
    double AvgGpuPowerWatts,
    double AvgGpuTempC
)
{
    public double FpsPer100Watts => AvgGpuPowerWatts > 1.0 ? (AvgFps / AvgGpuPowerWatts) * 100.0 : 0.0;
}

public sealed record AbComparisonResult(
    BenchmarkRunResult RunA,
    BenchmarkRunResult RunB,
    double FpsDeltaPct,
    double OnePctLowDeltaPct,
    double PowerDeltaWatts,
    double TempDeltaC,
    double EfficiencyDeltaPct,
    bool PossibleEccRegression,
    string SummaryVerdict
);

/// <summary>
/// Captures fixed-duration in-game PresentMon + NVML benchmark runs (Run A vs Run B)
/// to scientifically compare OC profiles and detect silent GDDR7 ECC performance regression.
/// </summary>
public sealed class AbBenchmarkService
{
    private readonly object _sync = new();
    private bool _isCapturing;
    private string _activeSlot = "A";
    private string _activeProfileName = "Stock";
    private int _activeMemOffsetMhz;
    private int _targetDurationSec = 15;
    private DateTimeOffset _startedAt;

    private readonly List<double> _fpsSamples = new();
    private readonly List<double> _lowSamples = new();
    private readonly List<double> _ftSamples = new();
    private readonly List<double> _clockSamples = new();
    private readonly List<double> _powerSamples = new();
    private readonly List<double> _tempSamples = new();

    public BenchmarkRunResult? RunA { get; private set; }
    public BenchmarkRunResult? RunB { get; private set; }
    public AbComparisonResult? LatestComparison { get; private set; }

    public bool IsCapturing { get { lock (_sync) return _isCapturing; } }

    public event Action<string>? StatusChanged;
    public event Action<BenchmarkRunResult>? RunCompleted;
    public event Action<AbComparisonResult>? ComparisonReady;

    public string StartNextRun(string profileName, int memOffsetMhz, int durationSeconds = 15)
    {
        string slot;
        lock (_sync)
        {
            if (_isCapturing) return _activeSlot;
            slot = (RunA == null || RunB != null) ? "A" : "B";
            if (slot == "A")
            {
                RunB = null;
                LatestComparison = null;
            }
            BeginCaptureLocked(slot, profileName, memOffsetMhz, durationSeconds);
        }
        StatusChanged?.Invoke($"Capturing Run {slot} ({profileName})...");
        return slot;
    }

    public void StartSlot(string slot, string profileName, int memOffsetMhz, int durationSeconds = 15)
    {
        lock (_sync)
        {
            BeginCaptureLocked(slot, profileName, memOffsetMhz, durationSeconds);
        }
        StatusChanged?.Invoke($"Capturing Run {slot} ({profileName})...");
    }

    public void Clear()
    {
        lock (_sync)
        {
            _isCapturing = false;
            RunA = null;
            RunB = null;
            LatestComparison = null;
        }
        StatusChanged?.Invoke("Benchmark cleared.");
    }

    public string? GetLiveProgressBanner(DateTimeOffset now)
    {
        lock (_sync)
        {
            if (!_isCapturing) return null;
            int remaining = Math.Max(0, _targetDurationSec - (int)(now - _startedAt).TotalSeconds);
            double curFps = _fpsSamples.Count > 0 ? _fpsSamples.Average() : 0;
            return $"BENCH RUN {_activeSlot} ({_activeProfileName}) · {remaining}s left · {curFps:F0} FPS avg";
        }
    }

    public void RecordSnapshot(TelemetrySnapshot snap)
    {
        BenchmarkRunResult? completed = null;
        AbComparisonResult? comparison = null;

        lock (_sync)
        {
            if (!_isCapturing) return;

            if (snap.Frames.IsActive3D && snap.Frames.Fps > 0)
            {
                _fpsSamples.Add(snap.Frames.Fps);
                _lowSamples.Add(snap.Frames.OnePercentLowFps);
                _ftSamples.Add(snap.Frames.FrameTimeMs);
            }

            if (snap.Gpu.IsAvailable)
            {
                _clockSamples.Add(snap.Gpu.GraphicsClockMhz);
                _powerSamples.Add(snap.Gpu.PowerWatts);
                _tempSamples.Add(snap.Gpu.TemperatureC);
            }

            if ((snap.Timestamp - _startedAt).TotalSeconds >= _targetDurationSec)
            {
                _isCapturing = false;
                completed = new BenchmarkRunResult(
                    Label: _activeSlot,
                    ProfileName: _activeProfileName,
                    MemOffsetMhz: _activeMemOffsetMhz,
                    DurationSeconds: _targetDurationSec,
                    SampleCount: Math.Max(_fpsSamples.Count, _clockSamples.Count),
                    AvgFps: _fpsSamples.Count > 0 ? _fpsSamples.Average() : 0,
                    AvgOnePercentLowFps: _lowSamples.Count > 0 ? _lowSamples.Average() : 0,
                    AvgFrameTimeMs: _ftSamples.Count > 0 ? _ftSamples.Average() : 0,
                    AvgGpuClockMhz: _clockSamples.Count > 0 ? _clockSamples.Average() : 0,
                    AvgGpuPowerWatts: _powerSamples.Count > 0 ? _powerSamples.Average() : 0,
                    AvgGpuTempC: _tempSamples.Count > 0 ? _tempSamples.Average() : 0);

                if (_activeSlot == "A") RunA = completed;
                else RunB = completed;

                if (RunA != null && RunB != null)
                {
                    comparison = Compare(RunA, RunB);
                    LatestComparison = comparison;
                }
            }
        }

        if (completed != null)
        {
            RunCompleted?.Invoke(completed);
            StatusChanged?.Invoke($"Run {completed.Label} done: {completed.AvgFps:F1} FPS · {completed.AvgGpuPowerWatts:F0}W");
        }
        if (comparison != null)
        {
            ComparisonReady?.Invoke(comparison);
        }
    }

    public static AbComparisonResult Compare(BenchmarkRunResult a, BenchmarkRunResult b)
    {
        double fpsDelta = a.AvgFps > 0.1 ? ((b.AvgFps - a.AvgFps) / a.AvgFps) * 100.0 : 0.0;
        double lowDelta = a.AvgOnePercentLowFps > 0.1 ? ((b.AvgOnePercentLowFps - a.AvgOnePercentLowFps) / a.AvgOnePercentLowFps) * 100.0 : 0.0;
        double powerDelta = b.AvgGpuPowerWatts - a.AvgGpuPowerWatts;
        double tempDelta = b.AvgGpuTempC - a.AvgGpuTempC;
        double effDelta = a.FpsPer100Watts > 0.1 ? ((b.FpsPer100Watts - a.FpsPer100Watts) / a.FpsPer100Watts) * 100.0 : 0.0;

        bool eccRegression = b.MemOffsetMhz > a.MemOffsetMhz && a.AvgFps > 10 && fpsDelta < -0.8;

        string verdict;
        if (eccRegression)
        {
            verdict = $"⚠ Possible GDDR7 ECC Regression ({fpsDelta:+0.0;-0.0}% FPS at +{b.MemOffsetMhz} MHz VRAM — stick to +{a.MemOffsetMhz} MHz)";
        }
        else if (fpsDelta >= 1.0)
        {
            verdict = $"✓ Run B faster ({fpsDelta:+0.0;-0.0}% FPS · {lowDelta:+0.0;-0.0}% 1% Low · {powerDelta:+0;-0;0}W)";
        }
        else if (fpsDelta > -1.0 && powerDelta <= -25)
        {
            verdict = $"✓ Run B much more efficient ({fpsDelta:+0.0;-0.0}% FPS at {powerDelta:F0}W less power!)";
        }
        else
        {
            verdict = $"≈ Within margin ({fpsDelta:+0.0;-0.0}% FPS · {powerDelta:+0;-0;0}W · {tempDelta:+0.0;-0.0;0.0}°C)";
        }

        return new AbComparisonResult(a, b, fpsDelta, lowDelta, powerDelta, tempDelta, effDelta, eccRegression, verdict);
    }

    private void BeginCaptureLocked(string slot, string profileName, int memOffsetMhz, int durationSeconds)
    {
        _activeSlot = slot;
        _activeProfileName = profileName;
        _activeMemOffsetMhz = memOffsetMhz;
        _targetDurationSec = Math.Clamp(durationSeconds, 3, 60);
        _startedAt = DateTimeOffset.UtcNow;
        _isCapturing = true;

        _fpsSamples.Clear();
        _lowSamples.Clear();
        _ftSamples.Clear();
        _clockSamples.Clear();
        _powerSamples.Clear();
        _tempSamples.Clear();
    }
}
