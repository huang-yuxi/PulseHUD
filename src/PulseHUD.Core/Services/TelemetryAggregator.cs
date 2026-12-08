using System.Security.Principal;
using PulseHUD.Core.Config;
using PulseHUD.Core.Models;
using PulseHUD.Core.Providers;

namespace PulseHUD.Core.Services;

/// <summary>
/// Orchestrates all telemetry providers on low-overhead background loops and publishes
/// immutable TelemetrySnapshot updates for the overlay UI.
/// </summary>
public sealed class TelemetryAggregator : IDisposable
{
    private readonly NvmlGpuProvider _nvml;
    private readonly Win32SystemProvider _win32;
    private readonly LibreHardwareMonitorProvider _lhm;
    private readonly HWiNFOSharedMemoryProvider _hwinfo;
    private readonly PresentMonProvider _presentMon;
    private readonly GameDetector _gameDetector = new();

    private readonly object _configSync = new();
    private OverlayConfig _config;
    private volatile bool _detailedDrawerOpen;

    private readonly Queue<float> _powerHistory = new();
    private readonly Queue<float> _gpuTempHistory = new();
    private readonly Queue<float> _cpuTempHistory = new();
    private const int HistoryCapacity = 60;

    private GpuMetrics _latestGpu = GpuMetrics.Empty;
    private CpuMetrics _latestCpu = CpuMetrics.Empty;
    private MemoryAndIoMetrics _latestMemIo = MemoryAndIoMetrics.Empty;
    private IReadOnlyList<ExtraSensorReading> _latestExtraSensors = Array.Empty<ExtraSensorReading>();

    private volatile int _foregroundPid;
    private volatile string _foregroundProcName = string.Empty;
    private volatile bool _foregroundFullscreen;

    private CancellationTokenSource? _cts;
    private Task? _sensorLoopTask;
    private Task? _uiLoopTask;

    public bool IsElevated { get; }
    public TelemetrySnapshot CurrentSnapshot { get; private set; } = TelemetrySnapshot.Empty;
    public string PresentMonStatus => _presentMon.Status;

    public event Action<TelemetrySnapshot>? SnapshotUpdated;

    public TelemetryAggregator(OverlayConfig initialConfig, string? presentMonPath = null)
    {
        _config = initialConfig.Clone();
        IsElevated = CheckIsElevated();

        _nvml = new NvmlGpuProvider();
        _win32 = new Win32SystemProvider();
        _lhm = new LibreHardwareMonitorProvider();
        _hwinfo = new HWiNFOSharedMemoryProvider();

        _presentMon = new PresentMonProvider(
            getForegroundPid: () => _foregroundPid,
            isExcludedProcess: IsExcludedForPresentMon,
            customExePath: presentMonPath);
    }

    public void UpdateConfig(OverlayConfig config)
    {
        lock (_configSync)
        {
            _config = config.Clone();
        }
    }

    public void SetDetailedDrawerOpen(bool isOpen)
    {
        _detailedDrawerOpen = isOpen;
    }

    public void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();

        // Prime initial foreground + sensor data synchronously once
        PollForeground();
        PollHardwareSensorsOnce();

        _presentMon.Start();
        _sensorLoopTask = Task.Run(() => SensorLoopAsync(_cts.Token));
        _uiLoopTask = Task.Run(() => UiPublishLoopAsync(_cts.Token));
    }

    private OverlayConfig GetConfigSnapshot()
    {
        lock (_configSync) return _config;
    }

    private bool IsExcludedForPresentMon(string processName)
    {
        var cfg = GetConfigSnapshot();
        var normalized = GameDetector.NormalizeProcessName(processName);
        foreach (var inc in cfg.AlwaysGameProcessInclusions)
        {
            if (string.Equals(GameDetector.NormalizeProcessName(inc), normalized, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        foreach (var exc in cfg.NonGameProcessExclusions)
        {
            if (string.Equals(GameDetector.NormalizeProcessName(exc), normalized, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private async Task SensorLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                PollHardwareSensorsOnce();
            }
            catch { }

            int delayMs = Math.Clamp(GetConfigSnapshot().SensorRefreshMs, 250, 5000);
            try { await Task.Delay(delayMs, ct); } catch (OperationCanceledException) { break; }
        }
    }

    private async Task UiPublishLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                PollForeground();
                var cfg = GetConfigSnapshot();
                double maxCoreLoad = _latestCpu.PerCoreLoadsPct.Length > 0 ? _latestCpu.PerCoreLoadsPct.Max() : _latestCpu.TotalLoadPct;
                var frames = _presentMon.GetSnapshot(
                    spikeMultiplier: cfg.Thresholds.FrameTimeSpikeMultiplier,
                    gpuUtilizationFallbackPct: _latestGpu.IsAvailable ? _latestGpu.UtilizationPct : 0,
                    maxCpuCoreLoadFallbackPct: maxCoreLoad);

                bool isGame = _gameDetector.IsForegroundGame(
                    _foregroundProcName,
                    _foregroundPid,
                    _foregroundFullscreen,
                    frames,
                    cfg);

                var snapshot = new TelemetrySnapshot(
                    Timestamp: DateTimeOffset.UtcNow,
                    Frames: frames,
                    Gpu: _latestGpu,
                    Cpu: _latestCpu,
                    MemoryIo: _latestMemIo,
                    PowerHistory: _powerHistory.ToArray(),
                    GpuTempHistory: _gpuTempHistory.ToArray(),
                    CpuTempHistory: _cpuTempHistory.ToArray(),
                    ExtraSensors: _latestExtraSensors,
                    ForegroundProcessName: _foregroundProcName,
                    ForegroundProcessId: _foregroundPid,
                    IsGameDetected: isGame,
                    PresentMonRunning: _presentMon.IsRunning,
                    IsElevated: IsElevated);

                CurrentSnapshot = snapshot;
                SnapshotUpdated?.Invoke(snapshot);
            }
            catch { }

            int delayMs = Math.Clamp(GetConfigSnapshot().FrameUiRefreshMs, 50, 1000);
            try { await Task.Delay(delayMs, ct); } catch (OperationCanceledException) { break; }
        }
    }

    private void PollForeground()
    {
        var fg = _win32.GetForegroundApp();
        _foregroundPid = fg.ProcessId;
        _foregroundProcName = fg.ProcessName;
        _foregroundFullscreen = fg.IsFullscreen;
    }

    public void PollHardwareSensorsOnce()
    {
        var cfg = GetConfigSnapshot();
        var gpu = _nvml.Poll();
        var (cpuTotal, perCore) = _win32.PollCpuLoad();
        var memIo = _win32.PollMemoryAndIo(includeTopProcesses: _detailedDrawerOpen);

        // Dual thermal backend: prefer HWiNFO64 Shared Memory if active, seamlessly fallback to LibreHardwareMonitor
        var hwBatch = _hwinfo.TryPoll();
        ThermalSensorBatch? lhmBatch = null;
        if (hwBatch == null || !hwBatch.CpuPackageTempC.HasValue || !hwBatch.CpuPackagePowerWatts.HasValue)
        {
            lhmBatch = _lhm.Poll();
        }

        double? cpuTemp = hwBatch?.CpuPackageTempC ?? lhmBatch?.CpuPackageTempC;
        float[] coreTemps = (hwBatch?.PerCoreTempsC.Length > 0 ? hwBatch.PerCoreTempsC : lhmBatch?.PerCoreTempsC) ?? Array.Empty<float>();
        double? cpuPower = hwBatch?.CpuPackagePowerWatts ?? lhmBatch?.CpuPackagePowerWatts;
        double? nativeCpuClock = _win32.PollCpuClockMhz();
        double? avgClock = hwBatch?.AvgCpuClockMhz ?? lhmBatch?.AvgCpuClockMhz ?? nativeCpuClock;
        double? maxClock = hwBatch?.MaxCpuClockMhz ?? lhmBatch?.MaxCpuClockMhz ?? nativeCpuClock;
        string tempSource = hwBatch?.CpuPackageTempC.HasValue == true
            ? "HWiNFO64"
            : (lhmBatch?.CpuPackageTempC.HasValue == true ? "LibreHardwareMonitor" : "Unavailable");

        if (hwBatch?.GpuHotspotTempC.HasValue == true)
        {
            gpu = gpu with { HotspotTempC = hwBatch.GpuHotspotTempC };
        }

        gpu = AlertEvaluator.WithAlerts(gpu, cfg.Thresholds);

        var cpu = AlertEvaluator.WithAlerts(new CpuMetrics(
            Name: _win32.CpuName,
            TotalLoadPct: cpuTotal,
            PerCoreLoadsPct: perCore,
            PackageTempC: cpuTemp,
            PerCoreTempsC: coreTemps,
            PackagePowerWatts: cpuPower,
            AvgClockMhz: avgClock,
            MaxClockMhz: maxClock,
            TempSource: tempSource), cfg.Thresholds);

        // Merge extra sensors for Settings Sensor Browser & Custom Pinning
        var extras = new List<ExtraSensorReading>();
        if (gpu.IsAvailable)
        {
            extras.Add(new ExtraSensorReading("NVML:GPU:Clock", "NVML", gpu.Name, "Graphics Clock", gpu.GraphicsClockMhz, "MHz"));
            extras.Add(new ExtraSensorReading("NVML:GPU:MemClock", "NVML", gpu.Name, "Memory Clock", gpu.MemoryClockMhz, "MHz"));
            extras.Add(new ExtraSensorReading("NVML:GPU:Fan", "NVML", gpu.Name, "Fan Speed", gpu.FanSpeedPct, "%"));
            extras.Add(new ExtraSensorReading("NVML:GPU:Power", "NVML", gpu.Name, "Board Power", gpu.PowerWatts, "W"));
            extras.Add(new ExtraSensorReading("NVML:GPU:VRAM", "NVML", gpu.Name, "VRAM Used", gpu.VramUsedGb, "GB"));
        }
        if (hwBatch != null) extras.AddRange(hwBatch.ExtraSensors);
        if (lhmBatch != null) extras.AddRange(lhmBatch.ExtraSensors);

        PushHistory(_powerHistory, (float)(gpu.PowerWatts + (cpu.PackagePowerWatts ?? 0)));
        PushHistory(_gpuTempHistory, (float)gpu.TemperatureC);
        PushHistory(_cpuTempHistory, (float)(cpu.PackageTempC ?? 0));

        _latestGpu = gpu;
        _latestCpu = cpu;
        _latestMemIo = memIo;
        _latestExtraSensors = extras;
    }

    private static void PushHistory(Queue<float> queue, float value)
    {
        queue.Enqueue(value);
        while (queue.Count > HistoryCapacity) queue.Dequeue();
    }

    private static bool CheckIsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        _presentMon.Dispose();
        _nvml.Dispose();
        _win32.Dispose();
        _lhm.Dispose();
        _hwinfo.Dispose();
        _cts?.Dispose();
    }
}
