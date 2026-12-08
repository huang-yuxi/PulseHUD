using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PulseHUD.Core.Config;
using PulseHUD.Core.Models;

namespace PulseHUD.Core.Services;

/// <summary>
/// Tracks active gaming sessions at 1 Hz and emits a complete GameSessionSummary
/// only when the game process actually exits (never on brief Alt-Tabs).
/// </summary>
public sealed class SessionRecorder
{
    private const int MaxStoredSessions = 30;
    private const int MaxTimelinePoints = 14400; // 4 hours at 1 Hz

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();
    private readonly Func<int, bool> _isProcessAlive;
    private readonly string _sessionsDirectory;

    private bool _isRecording;
    private int _activePid;
    private string _activeGameName = string.Empty;
    private string _activeOcProfile = "Stock";
    private DateTimeOffset _startedAt;
    private DateTimeOffset _lastSampleAt = DateTimeOffset.MinValue;
    private readonly List<SessionSamplePoint> _samples = new();
    private readonly List<double> _allFrameTimes = new();

    public string SessionsDirectory => _sessionsDirectory;
    public bool IsRecording { get { lock (_sync) return _isRecording; } }

    public event Action<GameSessionSummary>? SessionCompleted;

    public SessionRecorder(string? customSessionsDirectory = null, Func<int, bool>? isProcessAlive = null)
    {
        _isProcessAlive = isProcessAlive ?? DefaultIsProcessAlive;
        if (!string.IsNullOrWhiteSpace(customSessionsDirectory))
        {
            _sessionsDirectory = customSessionsDirectory;
        }
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            _sessionsDirectory = Path.Combine(appData, "PulseHUD", "sessions");
        }
    }

    public void RecordSnapshot(TelemetrySnapshot snap, OverlayConfig config)
    {
        GameSessionSummary? finished = null;
        DateTimeOffset now = snap.Timestamp;

        lock (_sync)
        {
            if (_isRecording)
            {
                bool activeStillAlive = _isProcessAlive(_activePid);
                bool switchedToAnotherGame = snap.IsGameDetected &&
                                             snap.ForegroundProcessId > 0 &&
                                             snap.ForegroundProcessId != _activePid &&
                                             !activeStillAlive;

                if (!activeStillAlive || switchedToAnotherGame)
                {
                    finished = FinalizeLocked(now, config.MinSessionSummarySeconds);
                }
                else
                {
                    // Update OC profile label if user changed OC mid-session
                    if (!string.IsNullOrWhiteSpace(config.ActiveOcProfileName))
                    {
                        _activeOcProfile = config.ActiveOcProfileName;
                    }

                    // Sample at 1 Hz (skip adding idle frames while Alt-Tabbed, keep alive until exit)
                    if ((now - _lastSampleAt).TotalSeconds >= 0.95)
                    {
                        bool inGameNow = snap.IsGameDetected || snap.Frames.IsActive3D;
                        if (inGameNow)
                        {
                            AppendSampleLocked(snap, now);
                            _lastSampleAt = now;
                        }
                    }
                }
            }

            if (!_isRecording && snap.IsGameDetected && snap.ForegroundProcessId > 0 &&
                !string.IsNullOrWhiteSpace(snap.ForegroundProcessName))
            {
                StartNewSessionLocked(snap, config, now);
            }
        }

        if (finished != null)
        {
            SaveSession(finished);
            SessionCompleted?.Invoke(finished);
        }
    }

    /// <summary>
    /// Returns a live snapshot of the currently recording session (if any), for previewing in UI.
    /// </summary>
    public GameSessionSummary? PeekActiveSession()
    {
        lock (_sync)
        {
            if (!_isRecording || _samples.Count == 0) return null;
            return BuildSummaryLocked(DateTimeOffset.UtcNow);
        }
    }

    public List<GameSessionSummary> LoadRecentSessions()
    {
        var list = new List<GameSessionSummary>();
        try
        {
            if (!Directory.Exists(_sessionsDirectory)) return list;
            foreach (var file in Directory.GetFiles(_sessionsDirectory, "*.json")
                                          .OrderByDescending(File.GetLastWriteTimeUtc)
                                          .Take(MaxStoredSessions))
            {
                try
                {
                    var json = File.ReadAllText(file);
                    var item = JsonSerializer.Deserialize<GameSessionSummary>(json, JsonOptions);
                    if (item != null) list.Add(item);
                }
                catch { }
            }
        }
        catch { }

        return list.OrderByDescending(s => s.StartedAt).ToList();
    }

    public static void ExportToCsv(GameSessionSummary session, string outputPath)
    {
        var sb = new StringBuilder();
        sb.AppendLine("ElapsedSeconds,FPS,OnePercentLowFPS,FrameTimeMs,GpuPowerW,CpuPowerW,GpuTempC,CpuTempC,GpuClockMHz,CpuClockMHz,VramUsedGB,Bottleneck,IsStutter");
        foreach (var pt in session.Timeline)
        {
            sb.AppendLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0:F1},{1:F1},{2:F1},{3:F2},{4:F1},{5:F1},{6:F1},{7:F1},{8},{9},{10:F2},{11},{12}",
                pt.ElapsedSeconds, pt.Fps, pt.OnePercentLowFps, pt.FrameTimeMs,
                pt.GpuPowerWatts, pt.CpuPowerWatts, pt.GpuTempC, pt.CpuTempC,
                pt.GpuClockMhz, pt.CpuClockMhz, pt.VramUsedGb, pt.Bottleneck, pt.IsStutter ? 1 : 0));
        }
        File.WriteAllText(outputPath, sb.ToString(), Encoding.UTF8);
    }

    private void StartNewSessionLocked(TelemetrySnapshot snap, OverlayConfig config, DateTimeOffset now)
    {
        _isRecording = true;
        // Prefer PresentMon's active 3D rendering PID when available so launchers/wrappers don't spoof process exit
        bool useFramePid = snap.Frames.IsActive3D && snap.Frames.ActiveProcessId > 0 && !string.IsNullOrWhiteSpace(snap.Frames.ActiveProcessName);
        _activePid = useFramePid ? snap.Frames.ActiveProcessId : snap.ForegroundProcessId;
        _activeGameName = GameDetector.NormalizeProcessName(useFramePid ? snap.Frames.ActiveProcessName : snap.ForegroundProcessName);
        _activeOcProfile = string.IsNullOrWhiteSpace(config.ActiveOcProfileName) ? "Stock" : config.ActiveOcProfileName;
        _startedAt = now;
        _lastSampleAt = now;
        _samples.Clear();
        _allFrameTimes.Clear();
        AppendSampleLocked(snap, now);
    }

    private void AppendSampleLocked(TelemetrySnapshot snap, DateTimeOffset now)
    {
        if (_samples.Count >= MaxTimelinePoints)
        {
            // Keep bounded by dropping every second oldest sample when > 4 hours
            for (int i = _samples.Count - 2; i >= 0; i -= 2)
                _samples.RemoveAt(i);
        }

        double elapsed = Math.Max(0, (now - _startedAt).TotalSeconds);
        bool isStutter = snap.Frames.FramePacingSeverity != AlertSeverity.Normal;

        if (snap.Frames.IsActive3D && snap.Frames.FrameTimeMs > 0.1)
        {
            _allFrameTimes.Add(snap.Frames.FrameTimeMs);
        }

        _samples.Add(new SessionSamplePoint(
            ElapsedSeconds: elapsed,
            Fps: snap.Frames.IsActive3D ? (float)snap.Frames.Fps : 0f,
            OnePercentLowFps: snap.Frames.IsActive3D ? (float)snap.Frames.OnePercentLowFps : 0f,
            FrameTimeMs: snap.Frames.IsActive3D ? (float)snap.Frames.FrameTimeMs : 0f,
            GpuPowerWatts: snap.Gpu.IsAvailable ? (float)snap.Gpu.PowerWatts : 0f,
            CpuPowerWatts: (float)(snap.Cpu.PackagePowerWatts ?? 0),
            GpuTempC: snap.Gpu.IsAvailable ? (float)snap.Gpu.TemperatureC : 0f,
            CpuTempC: (float)(snap.Cpu.PackageTempC ?? 0),
            GpuClockMhz: snap.Gpu.IsAvailable ? snap.Gpu.GraphicsClockMhz : 0,
            VramUsedGb: snap.Gpu.IsAvailable ? (float)snap.Gpu.VramUsedGb : 0f,
            Bottleneck: snap.Frames.IsActive3D ? snap.Frames.Bottleneck : BottleneckKind.None,
            IsStutter: isStutter,
            CpuClockMhz: (int)Math.Round(snap.Cpu.AvgClockMhz ?? snap.Cpu.MaxClockMhz ?? 0)));
    }

    private GameSessionSummary? FinalizeLocked(DateTimeOffset endedAt, int minSeconds)
    {
        _isRecording = false;
        double duration = (endedAt - _startedAt).TotalSeconds;
        if (duration < Math.Max(5, minSeconds) || _samples.Count < 3)
        {
            _samples.Clear();
            _allFrameTimes.Clear();
            return null;
        }

        var summary = BuildSummaryLocked(endedAt);
        _samples.Clear();
        _allFrameTimes.Clear();
        return summary;
    }

    private GameSessionSummary BuildSummaryLocked(DateTimeOffset endedAt)
    {
        double duration = Math.Max(1.0, (endedAt - _startedAt).TotalSeconds);
        var fpsPoints = _samples.Where(s => s.Fps > 0.5f).ToList();

        double avgFps = fpsPoints.Count > 0 ? fpsPoints.Average(s => (double)s.Fps) : 0;
        double minFps = fpsPoints.Count > 0 ? fpsPoints.Min(s => (double)s.Fps) : 0;
        double maxFps = fpsPoints.Count > 0 ? fpsPoints.Max(s => (double)s.Fps) : 0;

        double onePctLow = 0, pointOnePctLow = 0;
        if (_allFrameTimes.Count > 0)
        {
            var sorted = _allFrameTimes.ToArray();
            Array.Sort(sorted);
            double p99 = FrameMetricsCalculator.Percentile(sorted, 0.99);
            double p999 = FrameMetricsCalculator.Percentile(sorted, 0.999);
            onePctLow = p99 > 0 ? 1000.0 / p99 : avgFps;
            pointOnePctLow = p999 > 0 ? 1000.0 / p999 : onePctLow;
        }
        else if (fpsPoints.Count > 0)
        {
            onePctLow = fpsPoints.Average(s => (double)s.OnePercentLowFps);
            pointOnePctLow = onePctLow;
        }

        int stutters = _samples.Count(s => s.IsStutter);
        double avgGpuPwr = _samples.Average(s => (double)s.GpuPowerWatts);
        double peakGpuPwr = _samples.Max(s => (double)s.GpuPowerWatts);

        var cpuPwrPts = _samples.Where(s => s.CpuPowerWatts > 0.1f).ToList();
        double avgCpuPwr = cpuPwrPts.Count > 0 ? cpuPwrPts.Average(s => (double)s.CpuPowerWatts) : 0;
        double peakCpuPwr = cpuPwrPts.Count > 0 ? cpuPwrPts.Max(s => (double)s.CpuPowerWatts) : 0;

        // Total energy in Watt-hours (GPU + CPU average power * hours)
        double totalEnergyWh = (avgGpuPwr + avgCpuPwr) * (duration / 3600.0);

        double avgGpuTemp = _samples.Average(s => (double)s.GpuTempC);
        double peakGpuTemp = _samples.Max(s => (double)s.GpuTempC);

        var cpuTempPts = _samples.Where(s => s.CpuTempC > 0.1f).ToList();
        double avgCpuTemp = cpuTempPts.Count > 0 ? cpuTempPts.Average(s => (double)s.CpuTempC) : 0;
        double peakCpuTemp = cpuTempPts.Count > 0 ? cpuTempPts.Max(s => (double)s.CpuTempC) : 0;

        var clkPts = _samples.Where(s => s.GpuClockMhz > 0).ToList();
        double avgClock = clkPts.Count > 0 ? clkPts.Average(s => (double)s.GpuClockMhz) : 0;
        double peakGpuClock = clkPts.Count > 0 ? clkPts.Max(s => (double)s.GpuClockMhz) : 0;

        var cpuClkPts = _samples.Where(s => s.CpuClockMhz > 0).ToList();
        double avgCpuClock = cpuClkPts.Count > 0 ? cpuClkPts.Average(s => (double)s.CpuClockMhz) : 0;
        double peakCpuClock = cpuClkPts.Count > 0 ? cpuClkPts.Max(s => (double)s.CpuClockMhz) : 0;

        double peakVram = _samples.Max(s => (double)s.VramUsedGb);

        var bnPts = _samples.Where(s => s.Bottleneck != BottleneckKind.None).ToList();
        double gpuBoundPct = bnPts.Count > 0 ? (bnPts.Count(s => s.Bottleneck == BottleneckKind.GpuBound) * 100.0 / bnPts.Count) : 0;
        double cpuBoundPct = bnPts.Count > 0 ? (bnPts.Count(s => s.Bottleneck == BottleneckKind.CpuBound) * 100.0 / bnPts.Count) : 0;
        double capPct = bnPts.Count > 0 ? (bnPts.Count(s => s.Bottleneck == BottleneckKind.FpsCapped) * 100.0 / bnPts.Count) : 0;

        return new GameSessionSummary(
            SessionId: $"{_startedAt.UtcDateTime:yyyyMMdd_HHmmss}_{SanitizeFileName(_activeGameName)}",
            GameName: _activeGameName,
            ProcessId: _activePid,
            OcProfileName: _activeOcProfile,
            StartedAt: _startedAt,
            EndedAt: endedAt,
            DurationSeconds: duration,
            AvgFps: avgFps,
            OnePercentLowFps: onePctLow,
            PointOnePercentLowFps: pointOnePctLow,
            MinFps: minFps,
            MaxFps: maxFps,
            StutterCount: stutters,
            AvgGpuPowerWatts: avgGpuPwr,
            PeakGpuPowerWatts: peakGpuPwr,
            AvgCpuPowerWatts: avgCpuPwr,
            PeakCpuPowerWatts: peakCpuPwr,
            TotalEnergyWh: totalEnergyWh,
            AvgGpuTempC: avgGpuTemp,
            PeakGpuTempC: peakGpuTemp,
            AvgCpuTempC: avgCpuTemp,
            PeakCpuTempC: peakCpuTemp,
            AvgGpuClockMhz: avgClock,
            PeakVramGb: peakVram,
            GpuBoundPct: gpuBoundPct,
            CpuBoundPct: cpuBoundPct,
            FpsCappedPct: capPct,
            Timeline: _samples.ToList(),
            PeakGpuClockMhz: peakGpuClock,
            AvgCpuClockMhz: avgCpuClock,
            PeakCpuClockMhz: peakCpuClock);
    }

    private void SaveSession(GameSessionSummary summary)
    {
        try
        {
            Directory.CreateDirectory(_sessionsDirectory);
            string path = Path.Combine(_sessionsDirectory, $"{summary.SessionId}.json");
            File.WriteAllText(path, JsonSerializer.Serialize(summary, JsonOptions));

            // Prune oldest files beyond MaxStoredSessions
            var files = Directory.GetFiles(_sessionsDirectory, "*.json")
                                 .OrderByDescending(File.GetLastWriteTimeUtc)
                                 .Skip(MaxStoredSessions)
                                 .ToList();
            foreach (var old in files)
            {
                try { File.Delete(old); } catch { }
            }
        }
        catch { }
    }

    private static bool DefaultIsProcessAlive(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var p = Process.GetProcessById(pid);
            try
            {
                return !p.HasExited;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Anti-cheat (Vanguard, EAC, BattlEye, Ricochet) strips PROCESS_QUERY_INFORMATION
                // even from Administrators. Reaching this point means GetProcessById found the PID
                // in the live OS process table, so the game is still running.
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
        }
        catch (ArgumentException)
        {
            // PID no longer exists in the OS process table -> game exited
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(clean) ? "game" : clean;
    }
}
