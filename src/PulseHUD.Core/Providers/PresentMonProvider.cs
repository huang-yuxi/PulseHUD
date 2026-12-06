using System.Diagnostics;
using System.Runtime.InteropServices;
using PulseHUD.Core.Models;
using PulseHUD.Core.Services;

namespace PulseHUD.Core.Providers;

/// <summary>
/// Manages Intel's standalone PresentMon v2 CLI process (zero DLL injection, anti-cheat safe)
/// and streams real-time ETW frame timings into FrameMetricsCalculator.
/// </summary>
public sealed class PresentMonProvider : IDisposable
{
    private readonly FrameMetricsCalculator _calculator = new(windowCapacity: 3000, sparklineCapacity: 120);
    private readonly Func<int> _getForegroundPid;
    private readonly Func<string, bool> _isExcludedProcess;
    private readonly string? _presentMonExePath;

    private CancellationTokenSource? _cts;
    private Process? _process;
    private Task? _readerTask;
    private IntPtr _jobHandle;
    private volatile bool _isRunning;
    private string _lastStatus = "Not started";
    private long _lastFgMatchTicks;
    private long _totalRowsParsed;

    public bool IsRunning => _isRunning;
    public string Status => _lastStatus;
    public string? ExecutablePath => _presentMonExePath;
    public long TotalRowsParsed => Interlocked.Read(ref _totalRowsParsed);

    public PresentMonProvider(
        Func<int> getForegroundPid,
        Func<string, bool> isExcludedProcess,
        string? customExePath = null)
    {
        _getForegroundPid = getForegroundPid;
        _isExcludedProcess = isExcludedProcess;
        _presentMonExePath = ResolvePresentMonPath(customExePath);
    }

    public static string? ResolvePresentMonPath(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath))
            return customPath;

        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "tools", "presentmon", "PresentMon.exe"),
            Path.Combine(baseDir, "PresentMon.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "tools", "presentmon", "PresentMon.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "tools", "presentmon", "PresentMon.exe")),
            @"C:\Program Files\Intel\PresentMon\PresentMonApplication\PresentMon.exe"
        };

        foreach (var path in candidates)
        {
            if (File.Exists(path)) return path;
        }

        return null;
    }

    public void Start()
    {
        if (_isRunning) return;
        if (string.IsNullOrEmpty(_presentMonExePath) || !File.Exists(_presentMonExePath))
        {
            _lastStatus = "PresentMon.exe not found (run scripts/setup-presentmon.ps1)";
            return;
        }

        _cts = new CancellationTokenSource();
        _readerTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public FrameMetrics GetSnapshot(
        double spikeMultiplier = 2.2,
        double gpuUtilizationFallbackPct = 0,
        double maxCpuCoreLoadFallbackPct = 0)
    {
        return _calculator.ComputeSnapshot(
            DateTime.UtcNow.Ticks,
            idleTimeoutSeconds: 2.0,
            spikeMultiplier: spikeMultiplier,
            gpuUtilizationFallbackPct: gpuUtilizationFallbackPct,
            maxCpuCoreLoadFallbackPct: maxCpuCoreLoadFallbackPct);
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = _presentMonExePath!,
                    Arguments = "--output_stdout --no_console_stats --v2_metrics --stop_existing_session --session_name PulseHUD_ETW",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                _process = Process.Start(psi);
                if (_process == null)
                {
                    _lastStatus = "Failed to launch PresentMon.exe";
                    await Task.Delay(5000, ct);
                    continue;
                }

                AttachKillOnCloseJob(_process);
                _isRunning = true;
                _lastStatus = "Running (ETW active)";

                var stderrTask = DrainStderrAsync(_process.StandardError, ct);
                var parser = new PresentMonCsvParser();

                while (!ct.IsCancellationRequested)
                {
                    var line = await _process.StandardOutput.ReadLineAsync(ct);
                    if (line == null) break;

                    if (!parser.IsHeaderParsed)
                    {
                        parser.TryParseHeader(line);
                        continue;
                    }

                    if (!parser.TryParseRow(line, out var row))
                        continue;

                    Interlocked.Increment(ref _totalRowsParsed);

                    if (_isExcludedProcess(row.Application))
                        continue;

                    long nowTicks = DateTime.UtcNow.Ticks;
                    int fgPid = _getForegroundPid();

                    // Priority 1: exact foreground PID match.
                    // Priority 2 (Smart Fallback): if foreground PID hasn't presented in >1s
                    // (e.g., multi-process anti-cheat/Unreal child renderer or dual-monitor Alt-Tab),
                    // accept active non-excluded 3D game swapchains seamlessly!
                    if (fgPid > 0 && row.ProcessId == fgPid)
                    {
                        _lastFgMatchTicks = nowTicks;
                    }
                    else if (fgPid > 0 && (nowTicks - _lastFgMatchTicks) < TimeSpan.FromSeconds(1.0).Ticks)
                    {
                        continue;
                    }

                    _calculator.AddFrame(
                        frameTimeMs: row.MsBetweenPresents,
                        gpuBusyMs: row.MsGpuBusy,
                        processName: row.Application,
                        processId: row.ProcessId,
                        presentMode: row.PresentMode,
                        timestampTicks: nowTicks,
                        cpuBusyMs: row.MsCpuBusy);
                }

                await stderrTask;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _lastStatus = $"PresentMon error: {ex.Message}";
            }
            finally
            {
                _isRunning = false;
                KillProcessSafely();
            }

            if (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(4000, ct); } catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task DrainStderrAsync(StreamReader stderr, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var errLine = await stderr.ReadLineAsync(ct);
                if (errLine == null) break;
                if (!string.IsNullOrWhiteSpace(errLine))
                {
                    _lastStatus = errLine.Trim();
                }
            }
        }
        catch
        {
            // Ignore stream close
        }
    }

    private void KillProcessSafely()
    {
        try
        {
            if (_process is { HasExited: false })
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(1000);
            }
        }
        catch { }
        finally
        {
            _process?.Dispose();
            _process = null;
        }
    }

    private void AttachKillOnCloseJob(Process proc)
    {
        try
        {
            if (_jobHandle == IntPtr.Zero)
            {
                _jobHandle = CreateJobObject(IntPtr.Zero, null);
                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
                {
                    BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                    {
                        LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                    }
                };
                int length = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
                IntPtr ptr = Marshal.AllocHGlobal(length);
                try
                {
                    Marshal.StructureToPtr(info, ptr, false);
                    SetInformationJobObject(_jobHandle, JobObjectExtendedLimitInformation, ptr, (uint)length);
                }
                finally
                {
                    Marshal.FreeHGlobal(ptr);
                }
            }

            if (_jobHandle != IntPtr.Zero)
            {
                AssignProcessToJobObject(_jobHandle, proc.Handle);
            }
        }
        catch
        {
            // Non-fatal; Dispose still terminates process
        }
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        KillProcessSafely();
        if (_jobHandle != IntPtr.Zero)
        {
            CloseHandle(_jobHandle);
            _jobHandle = IntPtr.Zero;
        }
        _cts?.Dispose();
    }

    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
    private const int JobObjectExtendedLimitInformation = 9;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int infoType, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }
}
