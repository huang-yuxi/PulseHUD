namespace PulseHUD.Core.Models;

public enum AlertSeverity
{
    Normal = 0,
    Warning = 1,
    Critical = 2
}

public enum HudLayoutMode
{
    MinimalBar = 0,
    CornerBlock = 1,
    GraphHud = 2
}

public enum AnchorCorner
{
    TopLeft = 0,
    TopCenter = 1,
    TopRight = 2,
    BottomLeft = 3,
    BottomRight = 4,
    Custom = 5
}

public enum BottleneckKind
{
    None = 0,
    GpuBound = 1,
    CpuBound = 2,
    Balanced = 3,
    FpsCapped = 4
}

public sealed record FrameMetrics(
    double Fps,
    double AverageFps,
    double OnePercentLowFps,
    double PointOnePercentLowFps,
    double FrameTimeMs,
    double GpuBusyMs,
    double CpuBusyMs,
    double GpuBusyPct,
    BottleneckKind Bottleneck,
    string PresentMode,
    string ActiveProcessName,
    int ActiveProcessId,
    bool IsActive3D,
    IReadOnlyList<float> FrameTimeHistory,
    AlertSeverity FramePacingSeverity = AlertSeverity.Normal
)
{
    public string BottleneckShortLabel => Bottleneck switch
    {
        BottleneckKind.GpuBound => "GPU",
        BottleneckKind.CpuBound => "CPU",
        BottleneckKind.Balanced => "BAL",
        BottleneckKind.FpsCapped => "CAP",
        _ => string.Empty
    };

    public string BottleneckDetailLabel => Bottleneck switch
    {
        BottleneckKind.GpuBound => $"GPU-Bound ({GpuBusyPct:F0}% · OC helps)",
        BottleneckKind.CpuBound => $"CPU-Bound (GPU {GpuBusyPct:F0}% · Smart UV ideal)",
        BottleneckKind.Balanced => $"Balanced (GPU {GpuBusyPct:F0}%)",
        BottleneckKind.FpsCapped => $"FPS-Capped / Sync (GPU {GpuBusyPct:F0}%)",
        _ => "Idle"
    };

    public static readonly FrameMetrics Empty = new(
        0, 0, 0, 0, 0, 0, 0, 0,
        BottleneckKind.None,
        "Idle",
        string.Empty,
        0,
        false,
        Array.Empty<float>(),
        AlertSeverity.Normal);
}

public sealed record GpuMetrics(
    string Name,
    double UtilizationPct,
    double MemoryControllerPct,
    double VramUsedMb,
    double VramTotalMb,
    double TemperatureC,
    double? HotspotTempC,
    double PowerWatts,
    double PowerLimitWatts,
    int GraphicsClockMhz,
    int MemoryClockMhz,
    int FanSpeedPct,
    string ThrottleReason,
    bool IsAvailable,
    AlertSeverity TempSeverity = AlertSeverity.Normal,
    AlertSeverity VramSeverity = AlertSeverity.Normal
)
{
    public double VramUsedGb => VramUsedMb / 1024.0;
    public double VramTotalGb => VramTotalMb / 1024.0;
    public double VramPct => VramTotalMb > 0 ? (VramUsedMb / VramTotalMb) * 100.0 : 0.0;

    public static readonly GpuMetrics Empty = new(
        "No NVIDIA GPU",
        0, 0, 0, 0, 0, null, 0, 0, 0, 0, 0,
        "None",
        false);
}

public sealed record CpuMetrics(
    string Name,
    double TotalLoadPct,
    float[] PerCoreLoadsPct,
    double? PackageTempC,
    float[] PerCoreTempsC,
    double? PackagePowerWatts,
    double? AvgClockMhz,
    double? MaxClockMhz,
    string TempSource,
    AlertSeverity TempSeverity = AlertSeverity.Normal
)
{
    public static readonly CpuMetrics Empty = new(
        "CPU",
        0,
        Array.Empty<float>(),
        null,
        Array.Empty<float>(),
        null,
        null,
        null,
        "Unavailable");
}

public sealed record ProcessUsage(string Name, int Pid, double CpuPct, double MemoryMb);

public sealed record MemoryAndIoMetrics(
    double RamUsedGb,
    double RamTotalGb,
    double RamLoadPct,
    double DiskReadMbPerSec,
    double DiskWriteMbPerSec,
    double NetRecvMbps,
    double NetSendMbps,
    IReadOnlyList<ProcessUsage> TopProcesses
)
{
    public static readonly MemoryAndIoMetrics Empty = new(
        0, 0, 0, 0, 0, 0, 0,
        Array.Empty<ProcessUsage>());
}

public sealed record ExtraSensorReading(
    string Id,
    string Source,
    string Group,
    string Name,
    double Value,
    string Unit
)
{
    public string FormattedValue => Unit switch
    {
        "°C" or "C" => $"{Value:F0}°C",
        "W" => $"{Value:F1}W",
        "%" => $"{Value:F0}%",
        "MHz" => $"{Value:F0}MHz",
        "RPM" => $"{Value:F0}RPM",
        "V" => $"{Value:F3}V",
        "A" => $"{Value:F1}A",
        "GB" => $"{Value:F1}GB",
        _ => $"{Value:F1}{Unit}"
    };
}

public sealed record TelemetrySnapshot(
    DateTimeOffset Timestamp,
    FrameMetrics Frames,
    GpuMetrics Gpu,
    CpuMetrics Cpu,
    MemoryAndIoMetrics MemoryIo,
    IReadOnlyList<float> PowerHistory,
    IReadOnlyList<float> GpuTempHistory,
    IReadOnlyList<float> CpuTempHistory,
    IReadOnlyList<ExtraSensorReading> ExtraSensors,
    string ForegroundProcessName,
    int ForegroundProcessId,
    bool IsGameDetected,
    bool PresentMonRunning,
    bool IsElevated
)
{
    public static readonly TelemetrySnapshot Empty = new(
        DateTimeOffset.UtcNow,
        FrameMetrics.Empty,
        GpuMetrics.Empty,
        CpuMetrics.Empty,
        MemoryAndIoMetrics.Empty,
        Array.Empty<float>(),
        Array.Empty<float>(),
        Array.Empty<float>(),
        Array.Empty<ExtraSensorReading>(),
        string.Empty,
        0,
        false,
        false,
        false);
}
