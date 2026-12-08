namespace PulseHUD.Core.Models;

public sealed record SessionSamplePoint(
    double ElapsedSeconds,
    float Fps,
    float OnePercentLowFps,
    float FrameTimeMs,
    float GpuPowerWatts,
    float CpuPowerWatts,
    float GpuTempC,
    float CpuTempC,
    int GpuClockMhz,
    float VramUsedGb,
    BottleneckKind Bottleneck,
    bool IsStutter,
    int CpuClockMhz = 0
);

public sealed record GameSessionSummary(
    string SessionId,
    string GameName,
    int ProcessId,
    string OcProfileName,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    double DurationSeconds,
    double AvgFps,
    double OnePercentLowFps,
    double PointOnePercentLowFps,
    double MinFps,
    double MaxFps,
    int StutterCount,
    double AvgGpuPowerWatts,
    double PeakGpuPowerWatts,
    double AvgCpuPowerWatts,
    double PeakCpuPowerWatts,
    double TotalEnergyWh,
    double AvgGpuTempC,
    double PeakGpuTempC,
    double AvgCpuTempC,
    double PeakCpuTempC,
    double AvgGpuClockMhz,
    double PeakVramGb,
    double GpuBoundPct,
    double CpuBoundPct,
    double FpsCappedPct,
    List<SessionSamplePoint> Timeline,
    double PeakGpuClockMhz = 0,
    double AvgCpuClockMhz = 0,
    double PeakCpuClockMhz = 0
)
{
    public string FormattedDuration
    {
        get
        {
            var ts = TimeSpan.FromSeconds(Math.Max(0, DurationSeconds));
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}h {ts.Minutes:D2}m {ts.Seconds:D2}s"
                : $"{ts.Minutes}m {ts.Seconds:D2}s";
        }
    }

    public string DisplayTitle => $"{GameName} · {FormattedDuration} · {StartedAt.LocalDateTime:MMM d HH:mm}";
}
