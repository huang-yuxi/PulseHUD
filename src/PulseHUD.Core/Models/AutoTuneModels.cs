namespace PulseHUD.Core.Models;

public enum AutoTuneMode
{
    VramSweepOnly = 0,
    QuickTwoBand = 1,
    FullTwoBand = 2
}

public enum AutoTuneStage
{
    Idle = 0,
    ThermalPreSoak = 1,
    VramSweep = 2,
    BandCappedSearch = 3,
    BandUncappedSearch = 4,
    WarmShootout = 5,
    Completed = 6,
    PausedAfterHardReboot = 7,
    Aborted = 8,
    Failed = 9
}

public sealed record WorkerStepResult(
    bool Passed,
    string Mode,
    double Score,
    double BandwidthGbPerSec,
    double MinTrialBandwidthGbPerSec,
    double CvPercent,
    int ChecksumErrors,
    int FramesCompleted,
    double ElapsedSeconds,
    int ExitCode,
    bool TdrDetected,
    bool TimedOut,
    int PeakGpuClockMhz,
    double AvgGpuClockMhz,
    double AvgGpuPowerW,
    double PeakGpuTempC,
    int ObservedPstate,
    string ErrorMessage,
    int PeakMemClockMhz = 0
);

public sealed record VramSweepPoint(
    int AfterburnerMemMhz,
    double EffectiveGbps,
    double MedianBandwidthGbPerSec,
    double MinTrialBandwidthGbPerSec,
    double CvPercent,
    int ChecksumErrors,
    double GpuTempC,
    double GpuPowerW,
    bool Passed,
    bool IsEccRegressed,
    string Note,
    int PeakMemClockMhz = 0,
    int PeakCoreClockMhz = 0
);

public sealed record BandSearchResult(
    string BandName,
    int ClockCeilingMhz,
    int MaxPassedCoreOffsetMhz,
    int RecommendedCoreOffsetMhz,
    int AppliedSafetyMarginMhz,
    int MemOffsetMhz,
    int PeakClockReachedMhz,
    string UpperFailureType,
    int ProbesExecuted,
    bool StoppedByHardReboot = false
);

public sealed record ShootoutRow(
    string ProfileName,
    int CoreOffsetMhz,
    int MemOffsetMhz,
    int ClockCeilingMhz,
    double GraphicsScore,
    double ScoreVsStockPct,
    double VramBandwidthGbPerSec,
    double AvgGpuClockMhz,
    int PeakGpuClockMhz,
    double AvgPowerW,
    double PeakTempC,
    double ScorePer100W,
    bool ClockAssertionPassed,
    string Note,
    double TensorTflops = 0
);

public sealed record ExternalValidationRecord(
    DateTimeOffset Timestamp,
    string ProfileName,
    string TargetAppName,
    int CoreOffsetMhz,
    int MemOffsetMhz,
    int ClockCeilingMhz,
    double DurationSeconds,
    double AvgFps,
    double OnePercentLowFps,
    double AvgGpuClockMhz,
    int PeakGpuClockMhz,
    double AvgPowerW,
    double PeakTempC,
    bool Passed,
    bool TdrDetected,
    string Note
);

public sealed record AutoTuneLogEntry(DateTimeOffset Timestamp, string Stage, string Message, string Level = "info");

public sealed class AutoTuneStateSnapshot
{
    public string RunId { get; set; } = string.Empty;
    public string BootSessionId { get; set; } = string.Empty;
    public AutoTuneMode Mode { get; set; } = AutoTuneMode.QuickTwoBand;
    public AutoTuneStage Stage { get; set; } = AutoTuneStage.Idle;
    public bool IsRunning { get; set; }
    public double ProgressPct { get; set; }
    public string CurrentAction { get; set; } = "Ready";
    public string StatusBanner { get; set; } = "Idle — select a mode to begin.";

    // Pending candidate flushed atomically BEFORE applying OC so a hard reboot knows what crashed
    public bool IsTestingCandidate { get; set; }
    public string PendingBandName { get; set; } = string.Empty;
    public int PendingCoreOffsetMhz { get; set; }
    public int PendingMemOffsetMhz { get; set; }
    public int PendingClockCeilingMhz { get; set; }
    public int LastSafeCoreOffsetMhz { get; set; }

    public int BestVramOffsetMhz { get; set; }
    public double BestVramBandwidthGbPerSec { get; set; }
    public double ShootoutDriftPct { get; set; }
    public int ConsecutiveHardReboots { get; set; }

    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    // Assisted External Validator (3DMark Speed Way / Port Royal / Real Games)
    public bool IsExternalValidationArmed { get; set; }
    public string ExternalValidationProfileName { get; set; } = string.Empty;
    public DateTimeOffset? ExternalValidationStartedAt { get; set; }

    public List<VramSweepPoint> VramPoints { get; set; } = new();
    public List<BandSearchResult> BandResults { get; set; } = new();
    public List<ShootoutRow> ShootoutRows { get; set; } = new();
    public List<ExternalValidationRecord> ExternalValidations { get; set; } = new();
    public List<AutoTuneLogEntry> Logs { get; set; } = new();
}
