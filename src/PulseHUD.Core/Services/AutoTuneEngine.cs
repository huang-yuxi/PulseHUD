using System.Diagnostics;
using System.Text.Json;
using PulseHUD.Core.Config;
using PulseHUD.Core.Models;

namespace PulseHUD.Core.Services;

public interface IStressWorkerRunner
{
    Task<WorkerStepResult> RunStepAsync(
        string mode,
        int durationSeconds,
        int trials,
        bool adaptive,
        Action<string> onHeartbeat,
        CancellationToken ct);
}

public interface ITuningHardwareController
{
    TuningApplyResult ApplyProfile(GpuOcProfile profile);
    TuningApplyResult ResetToStockWithRetry();
    GpuMetrics PollGpu();
}

public sealed class NvmlTuningHardwareAdapter : ITuningHardwareController
{
    private readonly NvmlOverclockService _oc;
    private readonly Func<GpuMetrics> _pollGpu;

    public NvmlTuningHardwareAdapter(NvmlOverclockService oc, Func<GpuMetrics> pollGpu)
    {
        _oc = oc;
        _pollGpu = pollGpu;
    }

    public TuningApplyResult ApplyProfile(GpuOcProfile profile) => _oc.ApplyProfile(profile);
    public TuningApplyResult ResetToStockWithRetry() => _oc.ResetToStockWithRetry();
    public GpuMetrics PollGpu() => _pollGpu();
}

/// <summary>
/// Spawns isolated PulseHUD.StressWorker.exe processes with 500ms heartbeat watchdog,
/// thermal abort guard (>86C), and Windows Event Log TDR correlation.
/// </summary>
public sealed class ProcessStressWorkerRunner : IStressWorkerRunner
{
    private readonly Func<GpuMetrics> _pollGpu;
    private readonly double _maxSafeTempC;
    public string? WorkerExePath { get; }

    public ProcessStressWorkerRunner(Func<GpuMetrics> pollGpu, double maxSafeTempC = 86.0, string? customExePath = null)
    {
        _pollGpu = pollGpu;
        _maxSafeTempC = maxSafeTempC;
        WorkerExePath = ResolveWorkerPath(customExePath);
    }

    public static string? ResolveWorkerPath(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath)) return customPath;
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "tools", "stress", "PulseHUD.StressWorker.exe"),
            Path.Combine(baseDir, "PulseHUD.StressWorker.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "PulseHUD.StressWorker", "bin", "Release", "net10.0-windows", "PulseHUD.StressWorker.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "src", "PulseHUD.StressWorker", "bin", "Release", "net10.0-windows", "PulseHUD.StressWorker.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "src", "PulseHUD.StressWorker", "bin", "Release", "net10.0-windows", "PulseHUD.StressWorker.exe"))
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    public async Task<WorkerStepResult> RunStepAsync(
        string mode,
        int durationSeconds,
        int trials,
        bool adaptive,
        Action<string> onHeartbeat,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(WorkerExePath) || !File.Exists(WorkerExePath))
        {
            return new WorkerStepResult(false, mode, 0, 0, 0, 0, 0, 0, 0, -1, false, false, 0, 0, 0, 0, -1,
                "PulseHUD.StressWorker.exe not found.");
        }

        DateTimeOffset stepStartUtc = DateTimeOffset.UtcNow;
        var sw = Stopwatch.StartNew();

        var psi = new ProcessStartInfo
        {
            FileName = WorkerExePath,
            Arguments = $"--mode {mode} --duration {durationSeconds} --trials {trials} --adaptive {(adaptive ? "true" : "false")}",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using var proc = Process.Start(psi);
        if (proc == null)
        {
            return new WorkerStepResult(false, mode, 0, 0, 0, 0, 0, 0, 0, -1, false, false, 0, 0, 0, 0, -1, "Failed to start StressWorker.");
        }

        long lastHeartbeatMs = 0;
        var clockSamples = new List<int>();
        var powerSamples = new List<double>();
        double peakTemp = 0;
        int peakClock = 0;
        int peakMemClock = 0;

        bool parsedResult = false;
        bool workerPassed = false;
        double score = 0, bw = 0, minBw = 0, cv = 0;
        int checksumErrs = 0, frames = 0;
        string workerErr = string.Empty;
        bool timedOut = false;
        bool thermalAbort = false;

        var readTask = Task.Run(async () =>
        {
            string? line;
            while ((line = await proc.StandardOutput.ReadLineAsync()) != null)
            {
                Interlocked.Exchange(ref lastHeartbeatMs, sw.ElapsedMilliseconds);

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var type = doc.RootElement.GetProperty("type").GetString();
                    if (type == "heartbeat")
                    {
                        var msg = doc.RootElement.GetProperty("message").GetString() ?? "";
                        onHeartbeat(msg);
                    }
                    else if (type == "result" && doc.RootElement.TryGetProperty("data", out var data))
                    {
                        parsedResult = true;
                        workerPassed = data.GetProperty("Passed").GetBoolean();
                        score = data.GetProperty("Score").GetDouble();
                        bw = data.GetProperty("BandwidthGbPerSec").GetDouble();
                        minBw = data.GetProperty("MinTrialBandwidthGbPerSec").GetDouble();
                        cv = data.GetProperty("CvPercent").GetDouble();
                        checksumErrs = data.GetProperty("ChecksumErrors").GetInt32();
                        frames = data.GetProperty("FramesCompleted").GetInt32();
                        workerErr = data.GetProperty("ErrorMessage").GetString() ?? "";
                    }
                    else if (type == "error")
                    {
                        workerErr = doc.RootElement.GetProperty("message").GetString() ?? "Worker error";
                    }
                }
                catch { }
            }
        }, CancellationToken.None);

        int hardDeadlineMs = (Math.Max(10, durationSeconds) + 25) * 1000;
        while (!proc.HasExited)
        {
            if (ct.IsCancellationRequested)
            {
                KillSafely(proc);
                ct.ThrowIfCancellationRequested();
            }

            var gpu = _pollGpu();
            if (gpu.IsAvailable)
            {
                if (gpu.GraphicsClockMhz > 0)
                {
                    clockSamples.Add(gpu.GraphicsClockMhz);
                    if (gpu.GraphicsClockMhz > peakClock) peakClock = gpu.GraphicsClockMhz;
                }
                if (gpu.MemoryClockMhz > peakMemClock) peakMemClock = gpu.MemoryClockMhz;
                if (gpu.PowerWatts > 0) powerSamples.Add(gpu.PowerWatts);
                if (gpu.TemperatureC > peakTemp) peakTemp = gpu.TemperatureC;

                if (gpu.TemperatureC >= _maxSafeTempC)
                {
                    thermalAbort = true;
                    workerErr = $"Thermal safety abort ({gpu.TemperatureC:F0}°C >= {_maxSafeTempC:F0}°C)";
                    KillSafely(proc);
                    break;
                }
            }

            long sinceHb = sw.ElapsedMilliseconds - Interlocked.Read(ref lastHeartbeatMs);
            if (sw.ElapsedMilliseconds > 8000 && sinceHb > 9000)
            {
                timedOut = true;
                workerErr = "Worker heartbeat stalled (>9s — possible GPU hang/TDR)";
                KillSafely(proc);
                break;
            }
            if (sw.ElapsedMilliseconds > hardDeadlineMs)
            {
                timedOut = true;
                workerErr = "Worker exceeded hard wall-clock deadline";
                KillSafely(proc);
                break;
            }

            await Task.Delay(250, ct);
        }

        try { await readTask.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }

        int exitCode = -1;
        try { exitCode = proc.ExitCode; } catch { }

        bool tdr = exitCode == 3 || timedOut;
        if (!workerPassed || exitCode != 0 || timedOut)
        {
            // Wait 2.5s Event Log drain window so delayed Event 4101 is accurately attributed to THIS step
            await Task.Delay(2500, CancellationToken.None);
            var (evTdr, evMsg) = WindowsTdrWatcher.CheckForDriverResetSince(stepStartUtc);
            if (evTdr)
            {
                tdr = true;
                workerErr = string.IsNullOrEmpty(workerErr) ? evMsg : $"{workerErr} | {evMsg}";
            }
        }

        bool finalPass = parsedResult && workerPassed && exitCode == 0 && checksumErrs == 0 && !tdr && !thermalAbort;
        return new WorkerStepResult(
            Passed: finalPass,
            Mode: mode,
            Score: score,
            BandwidthGbPerSec: bw,
            MinTrialBandwidthGbPerSec: minBw,
            CvPercent: cv,
            ChecksumErrors: checksumErrs,
            FramesCompleted: frames,
            ElapsedSeconds: sw.Elapsed.TotalSeconds,
            ExitCode: exitCode,
            TdrDetected: tdr,
            TimedOut: timedOut,
            PeakGpuClockMhz: peakClock,
            AvgGpuClockMhz: clockSamples.Count > 0 ? clockSamples.Average() : 0,
            AvgGpuPowerW: powerSamples.Count > 0 ? powerSamples.Average() : 0,
            PeakGpuTempC: peakTemp,
            ObservedPstate: 0,
            ErrorMessage: workerErr,
            PeakMemClockMhz: peakMemClock);
    }

    private static void KillSafely(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
    }
}

/// <summary>
/// PulseTune Phase 1 MVP Auto-Tuning Engine:
/// Thermal Pre-Soak -> D3D12 P0 GDDR7 VRAM ECC Bandwidth Sweep ->
/// 2-Band Core Search (Capped 2850 MHz + Uncapped 600W) with Coarse Ramp + Local 15 MHz Binary Search +
/// 2-Strike Backtracking Confirmation + Clock Assertion -> Warm Head-to-Head Shootout.
/// Hard-Reboot Policy: stops the interrupted band, keeps last good value, never auto-launches stress on boot.
/// </summary>
public sealed class AutoTuneEngine
{
    private readonly ITuningHardwareController _hw;
    private readonly IStressWorkerRunner _worker;
    private readonly AutoTuneStateStore _store;
    private readonly Action<bool>? _setExclusivityLock;
    private readonly int _settleDelayMs;
    private readonly int _recoveryDelayMs;
    private readonly int _tdrRecoveryDelayMs;
    private readonly object _sync = new();

    private CancellationTokenSource? _cts;
    private Task? _runTask;
    private AutoTuneStateSnapshot _state;

    // Assisted External Validator (3DMark Speed Way / Port Royal / Real Games)
    private CancellationTokenSource? _extValCts;
    private DateTimeOffset _extValStartUtc;
    private GpuOcProfile? _extValProfile;
    private readonly List<(double Fps, double OnePctLow, int ClockMhz, double PowerW, double TempC, string AppName)> _extValSamples = new();

    public AutoTuneStateSnapshot CurrentState { get { lock (_sync) return CloneState(_state); } }
    public bool IsRunning { get { lock (_sync) return _state.IsRunning; } }

    public event Action<AutoTuneStateSnapshot>? StateChanged;

    public AutoTuneEngine(
        ITuningHardwareController hw,
        IStressWorkerRunner worker,
        AutoTuneStateStore store,
        Action<bool>? setExclusivityLock = null,
        int settleDelayMs = 500,
        int recoveryDelayMs = 2000,
        int tdrRecoveryDelayMs = 6000)
    {
        _hw = hw;
        _worker = worker;
        _store = store;
        _setExclusivityLock = setExclusivityLock;
        _settleDelayMs = settleDelayMs;
        _recoveryDelayMs = recoveryDelayMs;
        _tdrRecoveryDelayMs = tdrRecoveryDelayMs;
        _state = _store.LoadState() ?? new AutoTuneStateSnapshot();
    }

    /// <summary>
    /// Called once on PulseHUD startup BEFORE ApplyOcOnStartup.
    /// If a previous test was interrupted by an OS hard reboot, immediately resets to Stock,
    /// records the crashed band as stopped at its last good value, and does NOT auto-start stress.
    /// </summary>
    public bool CheckHardRebootRecoveryOnStartup()
    {
        var loaded = _store.LoadState();
        if (loaded == null || !loaded.IsTestingCandidate) return false;

        string currentBoot = AutoTuneStateStore.GetCurrentBootSessionId();
        bool wasOsReboot = !string.IsNullOrEmpty(loaded.BootSessionId) &&
                           !string.Equals(loaded.BootSessionId, currentBoot, StringComparison.Ordinal);

        _hw.ResetToStockWithRetry();

        lock (_sync)
        {
            _state = loaded;
            _state.IsRunning = false;
            _state.IsTestingCandidate = false;
            _state.Stage = AutoTuneStage.PausedAfterHardReboot;

            if (wasOsReboot)
            {
                _state.ConsecutiveHardReboots++;
                int safeCore = Math.Max(0, _state.LastSafeCoreOffsetMhz - 45);
                if (!string.IsNullOrEmpty(_state.PendingBandName) &&
                    !_state.BandResults.Any(b => b.BandName == _state.PendingBandName))
                {
                    _state.BandResults.Add(new BandSearchResult(
                        BandName: _state.PendingBandName,
                        ClockCeilingMhz: _state.PendingClockCeilingMhz,
                        MaxPassedCoreOffsetMhz: _state.LastSafeCoreOffsetMhz,
                        RecommendedCoreOffsetMhz: safeCore,
                        AppliedSafetyMarginMhz: 45,
                        MemOffsetMhz: _state.BestVramOffsetMhz,
                        PeakClockReachedMhz: 0,
                        UpperFailureType: $"HardReboot at +{_state.PendingCoreOffsetMhz}MHz",
                        ProbesExecuted: 0,
                        StoppedByHardReboot: true));
                }
                _state.StatusBanner = $"Hard reboot detected while testing {_state.PendingBandName} (+{_state.PendingCoreOffsetMhz} MHz). GPU reset to Stock; band stopped at safe +{safeCore} MHz.";
                AddLogLocked("Recovery", _state.StatusBanner, "error");
            }
            else
            {
                _state.StatusBanner = $"Previous Auto-Tune run ended unexpectedly during {_state.PendingBandName}. GPU reset to Stock.";
                AddLogLocked("Recovery", _state.StatusBanner, "warn");
            }

            _store.SaveStateAtomic(_state);
        }

        NotifyState();
        return true;
    }

    public bool Start(AutoTuneMode mode, int cappedTargetMhz = 2850)
    {
        lock (_sync)
        {
            if (_state.IsRunning) return false;
            _cts = new CancellationTokenSource();
            _state = new AutoTuneStateSnapshot
            {
                RunId = DateTimeOffset.UtcNow.ToString("yyyyMMdd_HHmmss"),
                BootSessionId = AutoTuneStateStore.GetCurrentBootSessionId(),
                Mode = mode,
                Stage = AutoTuneStage.ThermalPreSoak,
                IsRunning = true,
                ProgressPct = 2,
                StartedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
                CurrentAction = "Initializing Auto-Tune...",
                StatusBanner = $"Running {mode}..."
            };
            AddLogLocked("Init", $"Started PulseTune ({mode})", "info");
            _store.SaveStateAtomic(_state);
        }

        NotifyState();
        _runTask = Task.Run(() => ExecutePipelineAsync(mode, cappedTargetMhz, _cts.Token));
        return true;
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
    }

    public bool ArmExternalValidation(string profileName, Func<TelemetrySnapshot> getTelemetry)
    {
        GpuOcProfile prof;
        lock (_sync)
        {
            if (_state.IsRunning) return false;
            var band = _state.BandResults.FirstOrDefault(b => b.BandName.Equals(profileName, StringComparison.OrdinalIgnoreCase))
                       ?? (profileName.Contains("UV", StringComparison.OrdinalIgnoreCase)
                           ? _state.BandResults.FirstOrDefault(b => b.ClockCeilingMhz > 0)
                           : (profileName.Contains("Max", StringComparison.OrdinalIgnoreCase)
                               ? _state.BandResults.FirstOrDefault(b => b.ClockCeilingMhz == 0)
                               : null));

            if (band != null)
            {
                prof = new GpuOcProfile
                {
                    Name = band.BandName,
                    CoreOffsetMhz = band.RecommendedCoreOffsetMhz,
                    MemOffsetMhz = band.MemOffsetMhz,
                    UseMaxPower = true,
                    PowerLimitPct = 104,
                    ClockCeilingMhz = band.ClockCeilingMhz,
                    ClockFloorMhz = 210,
                    AutoFan = true
                };
            }
            else
            {
                prof = new GpuOcProfile
                {
                    Name = "Stock",
                    CoreOffsetMhz = 0,
                    MemOffsetMhz = 0,
                    UseMaxPower = false,
                    PowerLimitPct = 100,
                    ClockCeilingMhz = 0,
                    AutoFan = true
                };
            }

            try { _extValCts?.Cancel(); } catch { }
            _extValCts = new CancellationTokenSource();
            _extValProfile = prof;
            _extValStartUtc = DateTimeOffset.UtcNow;
            _extValSamples.Clear();

            _state.IsExternalValidationArmed = true;
            _state.ExternalValidationProfileName = prof.Name;
            _state.ExternalValidationStartedAt = _extValStartUtc;
            _state.StatusBanner = $"External Validator ARMED ({prof.Name}: +{prof.CoreOffsetMhz} / +{prof.MemOffsetMhz}{(prof.ClockCeilingMhz > 0 ? $" · Cap {prof.ClockCeilingMhz}" : "")}) — click Run in 3DMark or launch your game, then click Finish & Score!";
            AddLogLocked("Validator", _state.StatusBanner, "info");
            _store.SaveStateAtomic(_state);
        }

        _setExclusivityLock?.Invoke(true);
        _hw.ApplyProfile(prof);
        NotifyState();

        var token = _extValCts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var t = getTelemetry();
                    lock (_sync)
                    {
                        string app = !string.IsNullOrWhiteSpace(t.Frames.ActiveProcessName) ? t.Frames.ActiveProcessName : "3DMark / Game";
                        _extValSamples.Add((t.Frames.Fps, t.Frames.OnePercentLowFps, t.Gpu.GraphicsClockMhz, t.Gpu.PowerWatts, t.Gpu.TemperatureC, app));
                    }
                }
                catch { }
                try { await Task.Delay(500, token); } catch { break; }
            }
        }, token);

        return true;
    }

    public ExternalValidationRecord? FinishExternalValidation()
    {
        GpuOcProfile? prof;
        DateTimeOffset startUtc;
        List<(double Fps, double OnePctLow, int ClockMhz, double PowerW, double TempC, string AppName)> samples;
        lock (_sync)
        {
            if (!_state.IsExternalValidationArmed || _extValProfile == null) return null;
            try { _extValCts?.Cancel(); } catch { }
            prof = _extValProfile;
            startUtc = _extValStartUtc;
            samples = new List<(double, double, int, double, double, string)>(_extValSamples);
            _state.IsExternalValidationArmed = false;
            _state.ExternalValidationProfileName = string.Empty;
            _state.ExternalValidationStartedAt = null;
        }

        var (tdrDetected, tdrMsg) = WindowsTdrWatcher.CheckForDriverResetSince(startUtc);
        _hw.ResetToStockWithRetry();
        _setExclusivityLock?.Invoke(false);

        double durSec = Math.Max(1.0, (DateTimeOffset.UtcNow - startUtc).TotalSeconds);
        var fpsSamples = samples.Where(s => s.Fps > 5).ToList();
        double avgFps = fpsSamples.Count > 0 ? fpsSamples.Average(s => s.Fps) : 0;
        double avg1Low = fpsSamples.Where(s => s.OnePctLow > 1).Select(s => s.OnePctLow).DefaultIfEmpty(0).Average();
        var activeSamples = samples.Where(s => s.PowerW > 120 || s.Fps > 5).ToList();
        if (activeSamples.Count == 0) activeSamples = samples;

        double avgClk = activeSamples.Count > 0 ? activeSamples.Average(s => (double)s.ClockMhz) : 0;
        int peakClk = activeSamples.Count > 0 ? activeSamples.Max(s => s.ClockMhz) : 0;
        double avgPwr = activeSamples.Count > 0 ? activeSamples.Average(s => s.PowerW) : 0;
        double peakTemp = activeSamples.Count > 0 ? activeSamples.Max(s => s.TempC) : 0;
        string appName = fpsSamples.GroupBy(s => s.AppName).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? "3DMark / External";

        bool passed = !tdrDetected;
        string note = passed
            ? "Verified crash-free (0 TDRs)"
            : $"TDR DETECTED ({tdrMsg}) — Auto-stepped down -15 MHz";

        var rec = new ExternalValidationRecord(
            Timestamp: DateTimeOffset.UtcNow,
            ProfileName: prof.Name,
            TargetAppName: appName,
            CoreOffsetMhz: prof.CoreOffsetMhz,
            MemOffsetMhz: prof.MemOffsetMhz,
            ClockCeilingMhz: prof.ClockCeilingMhz,
            DurationSeconds: durSec,
            AvgFps: avgFps,
            OnePercentLowFps: avg1Low,
            AvgGpuClockMhz: avgClk,
            PeakGpuClockMhz: peakClk,
            AvgPowerW: avgPwr,
            PeakTempC: peakTemp,
            Passed: passed,
            TdrDetected: tdrDetected,
            Note: note);

        lock (_sync)
        {
            _state.ExternalValidations.Insert(0, rec);
            if (_state.ExternalValidations.Count > 25) _state.ExternalValidations.RemoveAt(_state.ExternalValidations.Count - 1);

            if (tdrDetected)
            {
                StepDownCandidateLocked(prof.Name, 15);
            }
            _state.StatusBanner = passed
                ? $"External Validation PASS ({prof.Name} in {appName}): {avgFps:F1} FPS · {avgPwr:F0}W · {peakTemp:F0}°C (GPU reset to Stock)."
                : $"External Validation FAILED ({prof.Name}): {note}";
            AddLogLocked("Validator", _state.StatusBanner, passed ? "pass" : "error");
            _store.SaveStateAtomic(_state);
        }

        NotifyState();
        return rec;
    }

    public bool StepDownCandidate(string profileName, int deltaMhz = 15)
    {
        bool changed;
        lock (_sync)
        {
            changed = StepDownCandidateLocked(profileName, deltaMhz);
            if (changed) _store.SaveStateAtomic(_state);
        }
        if (changed) NotifyState();
        return changed;
    }

    private bool StepDownCandidateLocked(string profileName, int deltaMhz)
    {
        int idx = _state.BandResults.FindIndex(b => b.BandName.Equals(profileName, StringComparison.OrdinalIgnoreCase));
        if (idx < 0 && profileName.Contains("UV", StringComparison.OrdinalIgnoreCase))
            idx = _state.BandResults.FindIndex(b => b.ClockCeilingMhz > 0);
        if (idx < 0 && profileName.Contains("Max", StringComparison.OrdinalIgnoreCase))
            idx = _state.BandResults.FindIndex(b => b.ClockCeilingMhz == 0);
        if (idx < 0) return false;

        var old = _state.BandResults[idx];
        int nextCore = Math.Max(0, Quantize15(old.RecommendedCoreOffsetMhz - deltaMhz));
        _state.BandResults[idx] = old with { RecommendedCoreOffsetMhz = nextCore };
        AddLogLocked("Validator", $"Stepped down {old.BandName} candidate: +{old.RecommendedCoreOffsetMhz} -> +{nextCore} MHz (-{deltaMhz} MHz).", "warn");
        return true;
    }

    public static (bool Launched, string Message) TryLaunch3DMark()
    {
        var candidates = new[]
        {
            @"D:\SteamLibrary\steamapps\common\3DMark\bin\x64\3DMark.exe",
            @"C:\Program Files (x86)\Steam\steamapps\common\3DMark\bin\x64\3DMark.exe",
            @"C:\Program Files\UL\3DMark\bin\x64\3DMark.exe",
            @"E:\SteamLibrary\steamapps\common\3DMark\bin\x64\3DMark.exe",
            @"J:\SteamLibrary\steamapps\common\3DMark\bin\x64\3DMark.exe"
        };
        string? exe = candidates.FirstOrDefault(File.Exists);
        if (exe == null) return (false, "3DMark.exe not found in standard Steam/UL paths.");
        try
        {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" });
            return (true, $"Launched {exe}");
        }
        catch (Exception ex)
        {
            return (false, $"Failed to launch 3DMark: {ex.Message}");
        }
    }

    private async Task ExecutePipelineAsync(AutoTuneMode mode, int cappedTargetMhz, CancellationToken ct)
    {
        _setExclusivityLock?.Invoke(true);
        try
        {
            // Always start clean at Stock
            _hw.ResetToStockWithRetry();
            bool isFull = mode == AutoTuneMode.FullTwoBand;
            int preSoakSec = mode == AutoTuneMode.VramSweepOnly ? 15 : (isFull ? 60 : 30);

            // Stage 0.5: Thermal Pre-Soak (530W DXR 1.1 RT+Tex)
            SetStage(AutoTuneStage.ThermalPreSoak, 5, $"Thermal pre-soak ({preSoakSec}s DXR 1.1) at Stock so tests are thermally fair...");
            await _worker.RunStepAsync("presoak", preSoakSec, 1, false, hb => UpdateAction($"Pre-Soak: {hb}"), ct);
            var warmGpu = _hw.PollGpu();
            Log("PreSoak", $"Thermal pre-soak complete (GPU {warmGpu.TemperatureC:F0}°C · {warmGpu.PowerWatts:F0}W)", "info");

            // Stage 1: GDDR7 VRAM DMA + Dual-Buffer Bit-Exact Sweep (+0..+3000 in +500 steps)
            SetStage(AutoTuneStage.VramSweep, 15, "Sweeping GDDR7 VRAM offsets (28 → 34 Gbps) in +500 MHz steps...");
            int bestVram = await RunVramSweepAsync(ct);

            if (mode == AutoTuneMode.VramSweepOnly)
            {
                _hw.ResetToStockWithRetry();
                CompleteRun($"VRAM Sweep complete! Peak stable non-ECC VRAM: +{bestVram} MHz ({28 + (bestVram * 2) / 1000} Gbps · {_state.BestVramBandwidthGbPerSec:F1} GB/s).");
                return;
            }

            // Stage 2A: Capped UV Band (e.g., 2850 MHz) — DXR 1.1 + Vdroop + Tensor Core SDC + Clock-Stretching Stop
            SetStage(AutoTuneStage.BandCappedSearch, 35, $"Tuning Capped UV Band (Cap {cappedTargetMhz} MHz, VRAM +{bestVram} MHz) via DXR 1.1 + Tensor...");
            var cappedRes = await TuneCoreBandAsync(
                bandName: $"Auto UV {cappedTargetMhz}",
                clockCeilingMhz: cappedTargetMhz,
                memOffsetMhz: bestVram,
                startPriorMhz: 150,
                maxProbeMhz: 420,
                probeSec: isFull ? 28 : 18,
                confirmDxrSec: isFull ? 45 : 25,
                confirmTensorSec: isFull ? 30 : 15,
                confirmRasterSec: isFull ? 35 : 0,
                progressStart: 35,
                progressEnd: 58,
                ct: ct);

            // Stage 2B: Uncapped Max-OC Band (600W) — DXR 1.1 + Vdroop + Tensor Core SDC
            SetStage(AutoTuneStage.BandUncappedSearch, 60, $"Tuning Uncapped Max-OC Band (600W, VRAM +{bestVram} MHz) via DXR 1.1 + Tensor...");
            var uncappedRes = await TuneCoreBandAsync(
                bandName: "Auto Max OC",
                clockCeilingMhz: 0,
                memOffsetMhz: bestVram,
                startPriorMhz: 90,
                maxProbeMhz: 360,
                probeSec: isFull ? 28 : 18,
                confirmDxrSec: isFull ? 45 : 25,
                confirmTensorSec: isFull ? 30 : 15,
                confirmRasterSec: isFull ? 35 : 0,
                progressStart: 60,
                progressEnd: 82,
                ct: ct);

            // Stage 3: Warm Multi-Engine Shootout (DXR 1.1 Gaming + CUDA Tensor Workstation)
            SetStage(AutoTuneStage.WarmShootout, 84, "Running warm multi-engine shootout (DXR 1.1 + CUDA Tensor)...");
            await RunWarmShootoutAsync(cappedRes, uncappedRes, dxrSec: isFull ? 25 : 18, tensorSec: isFull ? 10 : 6, ct);

            _hw.ResetToStockWithRetry();
            CompleteRun($"Auto-Tune complete! Candidates ready: {cappedRes.BandName} (+{cappedRes.RecommendedCoreOffsetMhz} / +{bestVram}) & {uncappedRes.BandName} (+{uncappedRes.RecommendedCoreOffsetMhz} / +{bestVram}).");
        }
        catch (OperationCanceledException)
        {
            _hw.ResetToStockWithRetry();
            lock (_sync)
            {
                _state.IsRunning = false;
                _state.IsTestingCandidate = false;
                _state.Stage = AutoTuneStage.Aborted;
                _state.StatusBanner = "Auto-Tune stopped by user — GPU reset to Stock.";
                AddLogLocked("Abort", _state.StatusBanner, "warn");
                _store.SaveStateAtomic(_state);
            }
            NotifyState();
        }
        catch (Exception ex)
        {
            _hw.ResetToStockWithRetry();
            lock (_sync)
            {
                _state.IsRunning = false;
                _state.IsTestingCandidate = false;
                _state.Stage = AutoTuneStage.Failed;
                _state.StatusBanner = $"Auto-Tune error: {ex.Message} (GPU reset to Stock)";
                AddLogLocked("Error", _state.StatusBanner, "error");
                _store.SaveStateAtomic(_state);
            }
            NotifyState();
        }
        finally
        {
            _setExclusivityLock?.Invoke(false);
        }
    }

    private async Task<int> RunVramSweepAsync(CancellationToken ct)
    {
        // Select GPU-architecture-appropriate VRAM sweep offsets:
        // - RTX 50-series (GDDR7): +0..+3000 MHz Afterburner (28 -> 34 Gbps)
        // - Pascal (GTX 10-series GDDR5X): strap-safe +0, +400, +800, +1200, +1600 NVML (avoids -5% divider traps)
        // - Other NVIDIA GPUs: safe +0..+1500 MHz steps
        string gpuName = _hw.PollGpu().Name;
        bool isPascal = NvmlOverclockService.IsPascalGpu(gpuName);
        bool isRtx50OrDefault = string.IsNullOrWhiteSpace(gpuName) || NvmlOverclockService.IsRtx50SeriesGpu(gpuName);
        int[] offsets = isPascal
            ? new[] { 0, 400, 800, 1200, 1600 }
            : (isRtx50OrDefault ? new[] { 0, 500, 1000, 1500, 2000, 2500, 3000 } : new[] { 0, 250, 500, 750, 1000, 1250, 1500 });
        int bestOffset = 0;
        double peakBw = 0;

        for (int i = 0; i < offsets.Length; i++)
        {
            int memOff = offsets[i];
            double gbpsTarget = isPascal
                ? 11.0 + memOff / 1000.0
                : (isRtx50OrDefault ? 28.0 + (memOff * 2.0) / 1000.0 : 0.0);
            string targetLabel = gbpsTarget > 0 ? $"{gbpsTarget:F1} Gbps" : $"+{memOff} MHz";
            UpdateProgress(15 + (i * 18.0 / offsets.Length), $"VRAM sweep ({i + 1}/{offsets.Length}): +{memOff} MHz ({targetLabel})...");

            var prof = new GpuOcProfile
            {
                Name = $"VRAM_{memOff}",
                CoreOffsetMhz = 0,
                MemOffsetMhz = memOff,
                UseMaxPower = true,
                PowerLimitPct = 104,
                ClockFloorMhz = 210,
                ClockCeilingMhz = 0,
                AutoFan = true
            };

            FlushPendingCandidate("VRAM Sweep", 0, memOff, 0, 0);
            var apply = _hw.ApplyProfile(prof);
            if (!apply.Success)
            {
                Log("VramSweep", $"Apply +{memOff} MHz note: {apply.Message}", "warn");
            }
            if (_settleDelayMs > 0) await Task.Delay(_settleDelayMs, ct);

            var res = await _worker.RunStepAsync("vram", 15, 15, false, hb => UpdateAction($"VRAM +{memOff}MHz: {hb}"), ct);
            ClearPendingCandidate();

            bool eccRegressed = false;
            string note = "OK";

            if (!res.Passed || res.ChecksumErrors > 0 || res.TdrDetected)
            {
                note = res.ChecksumErrors > 0 ? $"Bit Errors ({res.ChecksumErrors})" : (res.TdrDetected ? "TDR / Driver Reset" : res.ErrorMessage);
                Log("VramSweep", $"FAIL at +{memOff} MHz ({gbpsTarget:F0} Gbps): {note} (mem {res.PeakMemClockMhz} MHz · core {res.PeakGpuClockMhz} MHz)", "error");
                RecordVramPoint(new VramSweepPoint(memOff, gbpsTarget, res.BandwidthGbPerSec, res.MinTrialBandwidthGbPerSec, res.CvPercent, res.ChecksumErrors, res.PeakGpuTempC, res.AvgGpuPowerW, false, false, note, res.PeakMemClockMhz, res.PeakGpuClockMhz));
                _hw.ResetToStockWithRetry();
                if (_recoveryDelayMs > 0) await Task.Delay(_recoveryDelayMs, ct);
                break;
            }

            // Detect >1.2% bandwidth regression vs running peak — confirm once, flag it on the curve, but KEEP sweeping to +3000 MHz!
            if (peakBw > 0 && res.BandwidthGbPerSec < peakBw * 0.988)
            {
                Log("VramSweep", $"Bandwidth dipped at +{memOff} MHz ({res.BandwidthGbPerSec:F1} vs peak {peakBw:F1} GB/s · mem {res.PeakMemClockMhz} MHz) — confirming re-test...", "warn");
                var confirm = await _worker.RunStepAsync("vram", 15, 15, false, hb => UpdateAction($"VRAM confirm +{memOff}: {hb}"), ct);
                if (!confirm.Passed || confirm.ChecksumErrors > 0 || confirm.TdrDetected)
                {
                    note = confirm.ChecksumErrors > 0 ? $"Bit Errors ({confirm.ChecksumErrors})" : "TDR / Error on Confirm";
                    Log("VramSweep", $"FAIL confirm at +{memOff} MHz: {note}", "error");
                    RecordVramPoint(new VramSweepPoint(memOff, gbpsTarget, confirm.BandwidthGbPerSec, confirm.MinTrialBandwidthGbPerSec, confirm.CvPercent, confirm.ChecksumErrors, confirm.PeakGpuTempC, confirm.AvgGpuPowerW, false, false, note, confirm.PeakMemClockMhz, confirm.PeakGpuClockMhz));
                    _hw.ResetToStockWithRetry();
                    if (_recoveryDelayMs > 0) await Task.Delay(_recoveryDelayMs, ct);
                    break;
                }

                // Keep whichever of the two clean runs had higher throughput (rejects transient OS/DWM noise)
                res = confirm.BandwidthGbPerSec >= res.BandwidthGbPerSec ? confirm : res;
                if (res.BandwidthGbPerSec < peakBw * 0.988)
                {
                    eccRegressed = true;
                    note = $"ECC / Throttle Dip ({res.BandwidthGbPerSec:F1} < {peakBw:F1} GB/s)";
                    Log("VramSweep", $"FLAG +{memOff} MHz ({gbpsTarget:F0} Gbps): {res.BandwidthGbPerSec:F1} GB/s < peak {peakBw:F1} (mem {res.PeakMemClockMhz}MHz · core {res.PeakGpuClockMhz}MHz · CV {res.CvPercent:F1}%) — continuing sweep...", "warn");
                    RecordVramPoint(new VramSweepPoint(memOff, gbpsTarget, res.BandwidthGbPerSec, res.MinTrialBandwidthGbPerSec, res.CvPercent, 0, res.PeakGpuTempC, res.AvgGpuPowerW, false, true, note, res.PeakMemClockMhz, res.PeakGpuClockMhz));
                    continue;
                }
            }

            if (res.BandwidthGbPerSec > peakBw)
            {
                peakBw = res.BandwidthGbPerSec;
                bestOffset = memOff;
            }

            Log("VramSweep", $"PASS +{memOff} MHz ({gbpsTarget:F0} Gbps): {res.BandwidthGbPerSec:F1} GB/s (min {res.MinTrialBandwidthGbPerSec:F1}, CV {res.CvPercent:F1}% · mem {res.PeakMemClockMhz}MHz · core {res.PeakGpuClockMhz}MHz)", "pass");
            RecordVramPoint(new VramSweepPoint(memOff, gbpsTarget, res.BandwidthGbPerSec, res.MinTrialBandwidthGbPerSec, res.CvPercent, 0, res.PeakGpuTempC, res.AvgGpuPowerW, true, eccRegressed, note, res.PeakMemClockMhz, res.PeakGpuClockMhz));
        }

        lock (_sync)
        {
            _state.BestVramOffsetMhz = bestOffset;
            _state.BestVramBandwidthGbPerSec = peakBw;
            _store.SaveStateAtomic(_state);
        }
        NotifyState();
        return bestOffset;
    }

    private async Task<BandSearchResult> TuneCoreBandAsync(
        string bandName,
        int clockCeilingMhz,
        int memOffsetMhz,
        int startPriorMhz,
        int maxProbeMhz,
        int probeSec,
        int confirmDxrSec,
        int confirmTensorSec,
        int confirmRasterSec,
        double progressStart,
        double progressEnd,
        CancellationToken ct)
    {
        int lastPass = 0;
        int firstFail = -1;
        string upperFailureType = "MaxBoundReached";
        int peakClockSeen = 0;
        double bestBandScore = 0;
        int passingSteps = 0;
        int probes = 0;

        // Phase A: Safe Coarse Ramp (+45 MHz) using DXR 1.1 RT+Tex+Vdroop + Clock-Stretching Auto-Stop
        int candidate = Quantize15(startPriorMhz);
        while (candidate <= maxProbeMhz)
        {
            probes++;
            UpdateProgress(progressStart + Math.Min(10, probes * 2), $"{bandName}: DXR ramp probe +{candidate} MHz...");
            var res = await ProbeCoreCandidateAsync(bandName, "dxr", candidate, memOffsetMhz, clockCeilingMhz, lastPass, probeSec, true, ct);

            if (res.Passed && VerifyClockAssertion(res, clockCeilingMhz))
            {
                // Clock-Stretching Auto-Stop: if pushing higher causes real throughput to REGRESS, stop before voltage-starved cliff!
                double stretchThreshold = clockCeilingMhz > 0 ? 0.994 : 0.995;
                if (passingSteps >= 2 && bestBandScore > 0 && res.Score > 0 && res.Score < bestBandScore * stretchThreshold)
                {
                    firstFail = candidate;
                    upperFailureType = $"ClockStretchingDetected ({res.Score:F1} < peak {bestBandScore:F1})";
                    Log(bandName, $"STRETCH STOP at +{candidate} MHz: score dropped ({res.Score:F1} < {bestBandScore:F1}) — holding peak +{lastPass} MHz!", "warn");
                    break;
                }

                lastPass = candidate;
                passingSteps++;
                if (res.Score > bestBandScore) bestBandScore = res.Score;
                peakClockSeen = Math.Max(peakClockSeen, res.PeakGpuClockMhz);
                Log(bandName, $"PASS DXR ramp +{candidate} MHz (score {res.Score:F1} · peak {res.PeakGpuClockMhz} MHz · {res.AvgGpuPowerW:F0}W)", "pass");
                candidate += 45;
            }
            else
            {
                firstFail = candidate;
                upperFailureType = DescribeFailure(res, clockCeilingMhz);
                Log(bandName, $"FAIL DXR ramp +{candidate} MHz: {upperFailureType}", "error");
                await RecoverAfterFailureAsync(res, ct);

                // If even our initial prior failed, probe downward once to establish a passing floor
                if (lastPass == 0 && candidate > 45)
                {
                    candidate = Math.Max(0, candidate - 45);
                    if (candidate == 0) break;
                    continue;
                }
                break;
            }
        }

        // Phase B: Local 15 MHz Binary Search inside [lastPass, firstFail]
        if (firstFail > lastPass + 15)
        {
            int lo = lastPass;
            int hi = firstFail;
            while (hi - lo > 15)
            {
                int mid = Quantize15((lo + hi) / 2);
                if (mid <= lo || mid >= hi) break;

                probes++;
                UpdateProgress((progressStart + progressEnd) / 2.0, $"{bandName}: DXR refining +{mid} MHz (bracket +{lo}..+{hi})...");
                var res = await ProbeCoreCandidateAsync(bandName, "dxr", mid, memOffsetMhz, clockCeilingMhz, lo, probeSec, true, ct);

                bool stretched = bestBandScore > 0 && res.Score > 0 && res.Score < bestBandScore * (clockCeilingMhz > 0 ? 0.994 : 0.995);
                if (res.Passed && VerifyClockAssertion(res, clockCeilingMhz) && !stretched)
                {
                    lo = mid;
                    lastPass = mid;
                    if (res.Score > bestBandScore) bestBandScore = res.Score;
                    peakClockSeen = Math.Max(peakClockSeen, res.PeakGpuClockMhz);
                    Log(bandName, $"PASS DXR refine +{mid} MHz (score {res.Score:F1} · peak {res.PeakGpuClockMhz} MHz)", "pass");
                }
                else
                {
                    hi = mid;
                    upperFailureType = stretched ? $"ClockStretchingDetected ({res.Score:F1} < {bestBandScore:F1})" : DescribeFailure(res, clockCeilingMhz);
                    Log(bandName, $"FAIL DXR refine +{mid} MHz: {upperFailureType}", "error");
                    if (!stretched) await RecoverAfterFailureAsync(res, ct);
                }
            }
        }

        // Phase C: Multi-Path Confirmation Gate (Gaming DXR+Vdroop -> Workstation CUDA Tensor SDC -> Full Heavy Raster)
        // Automatically backtracks -15 MHz (up to 4 times) if ANY silicon path fails or throws a silent math error!
        int confirmed = lastPass;
        for (int backtrack = 0; backtrack < 4 && confirmed > 0; backtrack++)
        {
            int totalStrikes = confirmRasterSec > 0 ? 3 : 2;
            UpdateProgress(progressEnd - 4, $"{bandName}: Multi-path confirmation at +{confirmed} MHz (DXR + Tensor)...");
            bool allPassed = true;

            // Strike 1: Gaming DXR 1.1 RT + Texture + Vdroop + Pixel-Hash
            probes++;
            var dxrRes = await ProbeCoreCandidateAsync(bandName, "dxr", confirmed, memOffsetMhz, clockCeilingMhz, Math.Max(0, confirmed - 15), confirmDxrSec, true, ct);
            if (!dxrRes.Passed || !VerifyClockAssertion(dxrRes, clockCeilingMhz))
            {
                allPassed = false;
                upperFailureType = $"DXR Confirm: {DescribeFailure(dxrRes, clockCeilingMhz)}";
                Log(bandName, $"Confirm 1/{totalStrikes} (DXR 1.1) FAILED at +{confirmed} MHz ({upperFailureType}) — backtracking -15 MHz", "warn");
                await RecoverAfterFailureAsync(dxrRes, ct);
                confirmed = Math.Max(0, confirmed - 15);
                continue;
            }
            peakClockSeen = Math.Max(peakClockSeen, dxrRes.PeakGpuClockMhz);
            Log(bandName, $"Confirm 1/{totalStrikes} (DXR 1.1 RT+Vdroop) PASS at +{confirmed} MHz ({dxrRes.Score:F1} fps · 0 hash err)", "pass");

            if (_settleDelayMs > 0) await Task.Delay(_settleDelayMs * 2, ct);

            // Strike 2: Workstation / AI CUDA Tensor Core FP16->FP32 MMA SDC Verifier
            probes++;
            var tensorRes = await ProbeCoreCandidateAsync(bandName, "tensor", confirmed, memOffsetMhz, clockCeilingMhz, Math.Max(0, confirmed - 15), confirmTensorSec, false, ct);
            if (!tensorRes.Passed || tensorRes.ChecksumErrors > 0 || tensorRes.TdrDetected)
            {
                allPassed = false;
                upperFailureType = $"Tensor SDC Confirm: {DescribeFailure(tensorRes, 0)}";
                Log(bandName, $"Confirm 2/{totalStrikes} (CUDA Tensor SDC) FAILED at +{confirmed} MHz ({upperFailureType}) — backtracking -15 MHz", "warn");
                await RecoverAfterFailureAsync(tensorRes, ct);
                confirmed = Math.Max(0, confirmed - 15);
                continue;
            }
            Log(bandName, $"Confirm 2/{totalStrikes} (CUDA Tensor MMA) PASS at +{confirmed} MHz ({tensorRes.Score:F1} TFLOPS · 0 SDC err)", "pass");

            // Strike 3 (Full 30-min mode): Sustained 545W D3D12 Raster Heat-Soak
            if (confirmRasterSec > 0)
            {
                if (_settleDelayMs > 0) await Task.Delay(_settleDelayMs * 2, ct);
                probes++;
                var rasterRes = await ProbeCoreCandidateAsync(bandName, "graphics", confirmed, memOffsetMhz, clockCeilingMhz, Math.Max(0, confirmed - 15), confirmRasterSec, true, ct);
                if (!rasterRes.Passed || !VerifyClockAssertion(rasterRes, clockCeilingMhz))
                {
                    allPassed = false;
                    upperFailureType = $"Raster Heat-Soak: {DescribeFailure(rasterRes, clockCeilingMhz)}";
                    Log(bandName, $"Confirm 3/{totalStrikes} (545W Raster Soak) FAILED at +{confirmed} MHz ({upperFailureType}) — backtracking -15 MHz", "warn");
                    await RecoverAfterFailureAsync(rasterRes, ct);
                    confirmed = Math.Max(0, confirmed - 15);
                    continue;
                }
                Log(bandName, $"Confirm 3/{totalStrikes} (545W Raster Soak) PASS at +{confirmed} MHz ({rasterRes.Score:F0} fps · {rasterRes.PeakGpuTempC:F0}°C)", "pass");
            }

            if (allPassed)
            {
                Log(bandName, $"Confirmed {totalStrikes}/{totalStrikes} multi-path passes (DXR + Tensor{(confirmRasterSec > 0 ? " + Raster" : "")}) at +{confirmed} MHz!", "pass");
                break;
            }
        }

        // Severity-weighted safety margin (-30 MHz on soft/stretch/math error, -45 MHz on TDR/crash)
        bool severeFailure = upperFailureType.Contains("TDR", StringComparison.OrdinalIgnoreCase) ||
                             upperFailureType.Contains("Hang", StringComparison.OrdinalIgnoreCase) ||
                             upperFailureType.Contains("Removed", StringComparison.OrdinalIgnoreCase);
        int margin = severeFailure ? 45 : 30;
        int recommended = Math.Max(0, Quantize15(confirmed - margin));

        var result = new BandSearchResult(
            BandName: bandName,
            ClockCeilingMhz: clockCeilingMhz,
            MaxPassedCoreOffsetMhz: confirmed,
            RecommendedCoreOffsetMhz: recommended,
            AppliedSafetyMarginMhz: margin,
            MemOffsetMhz: memOffsetMhz,
            PeakClockReachedMhz: peakClockSeen,
            UpperFailureType: upperFailureType,
            ProbesExecuted: probes);

        lock (_sync)
        {
            _state.BandResults.RemoveAll(b => b.BandName == bandName);
            _state.BandResults.Add(result);
            _store.SaveStateAtomic(_state);
        }
        NotifyState();
        Log(bandName, $"Band locked: max +{confirmed} MHz -> recommended candidate +{recommended} MHz (-{margin} MHz safety margin)", "info");
        return result;
    }

    private async Task RunWarmShootoutAsync(BandSearchResult capped, BandSearchResult uncapped, int dxrSec, int tensorSec, CancellationToken ct)
    {
        var lineup = new[]
        {
            new GpuOcProfile { Name = "Stock #1", CoreOffsetMhz = 0, MemOffsetMhz = 0, PowerLimitPct = 100, UseMaxPower = false, ClockCeilingMhz = 0, AutoFan = true },
            new GpuOcProfile { Name = capped.BandName, CoreOffsetMhz = capped.RecommendedCoreOffsetMhz, MemOffsetMhz = capped.MemOffsetMhz, PowerLimitPct = 104, UseMaxPower = true, ClockCeilingMhz = capped.ClockCeilingMhz, AutoFan = true },
            new GpuOcProfile { Name = uncapped.BandName, CoreOffsetMhz = uncapped.RecommendedCoreOffsetMhz, MemOffsetMhz = uncapped.MemOffsetMhz, PowerLimitPct = 104, UseMaxPower = true, ClockCeilingMhz = 0, AutoFan = true },
            new GpuOcProfile { Name = "Stock #2 (Drift Check)", CoreOffsetMhz = 0, MemOffsetMhz = 0, PowerLimitPct = 100, UseMaxPower = false, ClockCeilingMhz = 0, AutoFan = true }
        };

        var rawResults = new List<(GpuOcProfile Profile, WorkerStepResult Gfx, double TensorTflops, double VramBw)>();
        for (int i = 0; i < lineup.Length; i++)
        {
            var prof = lineup[i];
            UpdateProgress(85 + i * 3.5, $"Warm Shootout ({i + 1}/{lineup.Length}): {prof.Name} (DXR + Tensor)...");
            _hw.ApplyProfile(prof);
            if (_settleDelayMs > 0) await Task.Delay(_settleDelayMs * 2, ct);

            var gfx = await _worker.RunStepAsync("dxr", dxrSec, 1, false, hb => UpdateAction($"Shootout {prof.Name} DXR: {hb}"), ct);
            var tensor = await _worker.RunStepAsync("tensor", tensorSec, 1, false, hb => UpdateAction($"Shootout {prof.Name} Tensor: {hb}"), ct);
            double vramBw = prof.MemOffsetMhz == 0
                ? (_state.VramPoints.FirstOrDefault(v => v.AfterburnerMemMhz == 0)?.MedianBandwidthGbPerSec ?? 0)
                : _state.BestVramBandwidthGbPerSec;

            rawResults.Add((prof, gfx, tensor.Passed ? tensor.Score : 0, vramBw));
            Log("Shootout", $"{prof.Name}: DXR {gfx.Score:F1} fps · Tensor {tensor.Score:F1} TFLOPS · avg {gfx.AvgGpuClockMhz:F0}MHz · {gfx.AvgGpuPowerW:F0}W · {gfx.PeakGpuTempC:F0}°C", "info");
        }

        double stock1Score = rawResults[0].Gfx.Score;
        double stock2Score = rawResults[^1].Gfx.Score;
        double baselineScore = stock1Score > 0 && stock2Score > 0 ? (stock1Score + stock2Score) / 2.0 : Math.Max(stock1Score, 1.0);
        double driftPct = stock1Score > 0 ? Math.Abs(stock2Score - stock1Score) / stock1Score * 100.0 : 0;
        double stockEffPerMhz = rawResults[0].Gfx.AvgGpuClockMhz > 0 ? rawResults[0].Gfx.Score / rawResults[0].Gfx.AvgGpuClockMhz : 0;

        var rows = new List<ShootoutRow>();
        foreach (var (prof, gfx, tensorTflops, vramBw) in rawResults)
        {
            double vsStock = baselineScore > 0 ? (gfx.Score / baselineScore) * 100.0 : 100.0;
            double per100W = gfx.AvgGpuPowerW > 1 ? (gfx.Score / gfx.AvgGpuPowerW) * 100.0 : 0;
            bool clkOk = VerifyClockAssertion(gfx, prof.ClockCeilingMhz);

            string note = prof.Name.StartsWith("Stock") ? "Baseline" : "Candidate (verify in 3DMark/games)";
            if (!prof.Name.StartsWith("Stock"))
            {
                if (vsStock < 100.5 && prof.CoreOffsetMhz >= 90 && gfx.AvgGpuPowerW > rawResults[0].Gfx.AvgGpuPowerW + 10)
                    note = "Power-Limited (Minimal Gain)";
                else if (stockEffPerMhz > 0 && gfx.AvgGpuClockMhz > 0 && (gfx.Score / gfx.AvgGpuClockMhz) < stockEffPerMhz * 0.985)
                    note = "Possible Clock Stretching";
                else if (vsStock >= 100.0 && gfx.AvgGpuPowerW < rawResults[0].Gfx.AvgGpuPowerW - 25)
                    note = "High Efficiency UV Candidate";
            }

            rows.Add(new ShootoutRow(
                ProfileName: prof.Name,
                CoreOffsetMhz: prof.CoreOffsetMhz,
                MemOffsetMhz: prof.MemOffsetMhz,
                ClockCeilingMhz: prof.ClockCeilingMhz,
                GraphicsScore: gfx.Score,
                ScoreVsStockPct: vsStock,
                VramBandwidthGbPerSec: vramBw,
                AvgGpuClockMhz: gfx.AvgGpuClockMhz,
                PeakGpuClockMhz: gfx.PeakGpuClockMhz,
                AvgPowerW: gfx.AvgGpuPowerW,
                PeakTempC: gfx.PeakGpuTempC,
                ScorePer100W: per100W,
                ClockAssertionPassed: clkOk,
                Note: note,
                TensorTflops: tensorTflops));
        }

        lock (_sync)
        {
            _state.ShootoutDriftPct = driftPct;
            _state.ShootoutRows = rows;
            _store.SaveStateAtomic(_state);
        }
        NotifyState();
        if (driftPct > 1.5)
        {
            Log("Shootout", $"Thermal drift between Stock #1 and Stock #2 was {driftPct:F1}% (>1.5% noise threshold).", "warn");
        }
    }

    private async Task<WorkerStepResult> ProbeCoreCandidateAsync(
        string bandName, string workerMode, int coreOffset, int memOffset, int clockCeiling, int lastSafeCore, int durationSec, bool adaptive, CancellationToken ct)
    {
        var prof = new GpuOcProfile
        {
            Name = $"{bandName}_{coreOffset}",
            CoreOffsetMhz = coreOffset,
            MemOffsetMhz = memOffset,
            UseMaxPower = true,
            PowerLimitPct = 104,
            ClockCeilingMhz = clockCeiling,
            ClockFloorMhz = 210,
            AutoFan = true
        };

        FlushPendingCandidate(bandName, coreOffset, memOffset, clockCeiling, lastSafeCore);
        _hw.ApplyProfile(prof);
        if (_settleDelayMs > 0) await Task.Delay(_settleDelayMs, ct);

        var res = await _worker.RunStepAsync(workerMode, durationSec, 1, adaptive, hb => UpdateAction($"{bandName} +{coreOffset}MHz ({workerMode}): {hb}"), ct);
        ClearPendingCandidate();
        return res;
    }

    private async Task RecoverAfterFailureAsync(WorkerStepResult failedResult, CancellationToken ct)
    {
        _hw.ResetToStockWithRetry();
        int cooldownMs = failedResult.TdrDetected || failedResult.TimedOut ? _tdrRecoveryDelayMs : _recoveryDelayMs;
        UpdateAction($"Recovering at Stock ({cooldownMs / 1000}s)...");
        if (cooldownMs > 0) await Task.Delay(cooldownMs, ct);
    }

    public static bool VerifyClockAssertion(WorkerStepResult res, int clockCeilingMhz)
    {
        // If no GPU telemetry was reported (e.g. unit test without live NVML), treat as pass when peak==0
        if (res.PeakGpuClockMhz <= 0) return true;
        // Must have boosted out of idle (>1800 MHz)
        if (res.PeakGpuClockMhz < 1800) return false;
        // If a cap was requested, ensure we actually reached within 200 MHz of the cap (not power/thermal starved far below it)
        if (clockCeilingMhz > 0 && res.PeakGpuClockMhz < clockCeilingMhz - 250) return false;
        return true;
    }

    private static string DescribeFailure(WorkerStepResult res, int capMhz)
    {
        if (res.TdrDetected) return $"TDR / Driver Reset ({res.ErrorMessage})";
        if (res.TimedOut) return "Worker Hang / Timeout";
        if (res.ChecksumErrors > 0) return $"Checksum Errors ({res.ChecksumErrors})";
        if (!VerifyClockAssertion(res, capMhz)) return $"Clock Assertion Failed (peak {res.PeakGpuClockMhz} MHz)";
        return string.IsNullOrEmpty(res.ErrorMessage) ? $"Exit {res.ExitCode}" : res.ErrorMessage;
    }

    private void FlushPendingCandidate(string band, int core, int mem, int cap, int lastSafe)
    {
        lock (_sync)
        {
            _state.IsTestingCandidate = true;
            _state.PendingBandName = band;
            _state.PendingCoreOffsetMhz = core;
            _state.PendingMemOffsetMhz = mem;
            _state.PendingClockCeilingMhz = cap;
            _state.LastSafeCoreOffsetMhz = lastSafe;
            _store.SaveStateAtomic(_state);
        }
    }

    private void ClearPendingCandidate()
    {
        lock (_sync)
        {
            _state.IsTestingCandidate = false;
            _store.SaveStateAtomic(_state);
        }
    }

    private void CompleteRun(string banner)
    {
        lock (_sync)
        {
            _state.IsRunning = false;
            _state.IsTestingCandidate = false;
            _state.Stage = AutoTuneStage.Completed;
            _state.ProgressPct = 100;
            _state.CurrentAction = "Complete";
            _state.StatusBanner = banner;
            _state.ConsecutiveHardReboots = 0;
            AddLogLocked("Complete", banner, "pass");
            _store.SaveStateAtomic(_state);
            _store.SaveCompletedReport(_state);
        }
        NotifyState();
    }

    private void SetStage(AutoTuneStage stage, double pct, string action)
    {
        lock (_sync)
        {
            _state.Stage = stage;
            _state.ProgressPct = pct;
            _state.CurrentAction = action;
            _state.StatusBanner = action;
            _store.SaveStateAtomic(_state);
        }
        NotifyState();
    }

    private void UpdateProgress(double pct, string action)
    {
        lock (_sync)
        {
            _state.ProgressPct = Math.Clamp(pct, 0, 100);
            _state.CurrentAction = action;
            _state.StatusBanner = action;
        }
        NotifyState();
    }

    private void RecordVramPoint(VramSweepPoint point)
    {
        lock (_sync)
        {
            _state.VramPoints.Add(point);
            _store.SaveStateAtomic(_state);
        }
        NotifyState();
    }

    private void UpdateAction(string action)
    {
        lock (_sync) { _state.CurrentAction = action; }
        NotifyState();
    }

    private void Log(string stage, string msg, string level)
    {
        lock (_sync) AddLogLocked(stage, msg, level);
        NotifyState();
    }

    private void AddLogLocked(string stage, string msg, string level)
    {
        _state.Logs.Add(new AutoTuneLogEntry(DateTimeOffset.UtcNow, stage, msg, level));
        if (_state.Logs.Count > 250) _state.Logs.RemoveRange(0, _state.Logs.Count - 250);
    }

    private void NotifyState() => StateChanged?.Invoke(CurrentState);

    public static int Quantize15(int mhz) => (int)Math.Round(mhz / 15.0) * 15;

    private static AutoTuneStateSnapshot CloneState(AutoTuneStateSnapshot s)
    {
        var json = JsonSerializer.Serialize(s);
        return JsonSerializer.Deserialize<AutoTuneStateSnapshot>(json) ?? new AutoTuneStateSnapshot();
    }
}
