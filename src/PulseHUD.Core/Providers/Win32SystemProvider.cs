using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using PulseHUD.Core.Models;

namespace PulseHUD.Core.Providers;

public readonly record struct ForegroundAppInfo(int ProcessId, string ProcessName, bool IsFullscreen);

/// <summary>
/// Fast, zero-admin native Windows provider for per-core CPU load (NtQuerySystemInformation),
/// RAM (GlobalMemoryStatusEx), Network throughput, Disk I/O, Foreground Window tracking, and Top Processes.
/// </summary>
public sealed class Win32SystemProvider : IDisposable
{
    private readonly int _logicalCores;
    private readonly string _cpuName;
    private SystemProcessorPerformanceInformation[]? _prevProcPerf;

    private long _prevNetRecvBytes;
    private long _prevNetSentBytes;
    private long _prevNetTicks;

    private PerformanceCounter? _diskReadCounter;
    private PerformanceCounter? _diskWriteCounter;
    private PerformanceCounter? _cpuBaseFreqCounter;
    private PerformanceCounter? _cpuPerfPctCounter;

    private readonly Dictionary<int, (TimeSpan TotalCpu, long Ticks)> _prevProcessCpu = new();
    private IReadOnlyList<ProcessUsage> _cachedTopProcesses = Array.Empty<ProcessUsage>();
    private long _lastTopProcessSampleTicks;

    public string CpuName => _cpuName;
    public int LogicalCores => _logicalCores;

    public Win32SystemProvider()
    {
        _logicalCores = Environment.ProcessorCount;
        _cpuName = ReadCpuBrandName();

        // Prime initial baseline
        _prevProcPerf = QueryProcessorPerformanceInfo();
        (_prevNetRecvBytes, _prevNetSentBytes) = ReadTotalNetworkBytes();
        _prevNetTicks = Stopwatch.GetTimestamp();

        try
        {
            _diskReadCounter = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total", readOnly: true);
            _diskWriteCounter = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total", readOnly: true);
            _ = _diskReadCounter.NextValue();
            _ = _diskWriteCounter.NextValue();
        }
        catch
        {
            _diskReadCounter?.Dispose();
            _diskWriteCounter?.Dispose();
            _diskReadCounter = null;
            _diskWriteCounter = null;
        }

        try
        {
            _cpuBaseFreqCounter = new PerformanceCounter("Processor Information", "Processor Frequency", "_Total", readOnly: true);
            _cpuPerfPctCounter = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total", readOnly: true);
            _ = _cpuBaseFreqCounter.NextValue();
            _ = _cpuPerfPctCounter.NextValue();
        }
        catch
        {
            _cpuBaseFreqCounter?.Dispose();
            _cpuPerfPctCounter?.Dispose();
            _cpuBaseFreqCounter = null;
            _cpuPerfPctCounter = null;
        }
    }

    public double? PollCpuClockMhz()
    {
        try
        {
            if (_cpuBaseFreqCounter == null || _cpuPerfPctCounter == null) return null;
            double baseMhz = _cpuBaseFreqCounter.NextValue();
            double perfPct = _cpuPerfPctCounter.NextValue();
            if (baseMhz > 100 && perfPct > 1)
            {
                return baseMhz * (perfPct / 100.0);
            }
        }
        catch { }
        return null;
    }

    public (double TotalLoadPct, float[] PerCoreLoadsPct) PollCpuLoad()
    {
        var current = QueryProcessorPerformanceInfo();
        if (current == null || _prevProcPerf == null || current.Length != _prevProcPerf.Length)
        {
            _prevProcPerf = current;
            return (0, new float[_logicalCores]);
        }

        var perCore = new float[current.Length];
        double totalSum = 0;

        for (int i = 0; i < current.Length; i++)
        {
            long deltaIdle = current[i].IdleTime - _prevProcPerf[i].IdleTime;
            long deltaKernel = current[i].KernelTime - _prevProcPerf[i].KernelTime;
            long deltaUser = current[i].UserTime - _prevProcPerf[i].UserTime;

            // KernelTime includes IdleTime in Windows
            long deltaTotal = deltaKernel + deltaUser;
            double load = 0;
            if (deltaTotal > 0)
            {
                double busy = deltaTotal - deltaIdle;
                load = Math.Clamp((busy / deltaTotal) * 100.0, 0.0, 100.0);
            }

            perCore[i] = (float)load;
            totalSum += load;
        }

        _prevProcPerf = current;
        double avg = current.Length > 0 ? totalSum / current.Length : 0;
        return (avg, perCore);
    }

    public MemoryAndIoMetrics PollMemoryAndIo(bool includeTopProcesses)
    {
        double usedGb = 0, totalGb = 0, loadPct = 0;
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref mem))
        {
            totalGb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
            usedGb = (mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
            loadPct = mem.dwMemoryLoad;
        }

        double diskReadMb = 0, diskWriteMb = 0;
        try
        {
            if (_diskReadCounter != null) diskReadMb = _diskReadCounter.NextValue() / (1024.0 * 1024.0);
            if (_diskWriteCounter != null) diskWriteMb = _diskWriteCounter.NextValue() / (1024.0 * 1024.0);
        }
        catch { }

        double netRecvMbps = 0, netSendMbps = 0;
        long nowTicks = Stopwatch.GetTimestamp();
        double elapsedSec = (nowTicks - _prevNetTicks) / (double)Stopwatch.Frequency;
        if (elapsedSec > 0.1)
        {
            var (curRecv, curSent) = ReadTotalNetworkBytes();
            long dRecv = Math.Max(0, curRecv - _prevNetRecvBytes);
            long dSent = Math.Max(0, curSent - _prevNetSentBytes);
            netRecvMbps = (dRecv * 8.0) / (elapsedSec * 1_000_000.0);
            netSendMbps = (dSent * 8.0) / (elapsedSec * 1_000_000.0);
            _prevNetRecvBytes = curRecv;
            _prevNetSentBytes = curSent;
            _prevNetTicks = nowTicks;
        }

        IReadOnlyList<ProcessUsage> topProcs = Array.Empty<ProcessUsage>();
        if (includeTopProcesses)
        {
            if ((nowTicks - _lastTopProcessSampleTicks) >= Stopwatch.Frequency * 2)
            {
                _cachedTopProcesses = SampleTopProcesses();
                _lastTopProcessSampleTicks = nowTicks;
            }
            topProcs = _cachedTopProcesses;
        }

        return new MemoryAndIoMetrics(
            RamUsedGb: usedGb,
            RamTotalGb: totalGb,
            RamLoadPct: loadPct,
            DiskReadMbPerSec: diskReadMb,
            DiskWriteMbPerSec: diskWriteMb,
            NetRecvMbps: netRecvMbps,
            NetSendMbps: netSendMbps,
            TopProcesses: topProcs);
    }

    public ForegroundAppInfo GetForegroundApp()
    {
        try
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return new ForegroundAppInfo(0, string.Empty, false);

            _ = GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return new ForegroundAppInfo(0, string.Empty, false);

            string procName = string.Empty;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName;
            }
            catch { }

            bool isFullscreen = IsWindowCoveringMonitor(hwnd);
            return new ForegroundAppInfo((int)pid, procName, isFullscreen);
        }
        catch
        {
            return new ForegroundAppInfo(0, string.Empty, false);
        }
    }

    private static bool IsWindowCoveringMonitor(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var rect)) return false;
        IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return false;

        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref mi)) return false;

        int monW = mi.rcMonitor.Right - mi.rcMonitor.Left;
        int monH = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
        int winW = rect.Right - rect.Left;
        int winH = rect.Bottom - rect.Top;

        return winW >= monW - 4 && winH >= monH - 4 &&
               Math.Abs(rect.Left - mi.rcMonitor.Left) <= 4 &&
               Math.Abs(rect.Top - mi.rcMonitor.Top) <= 4;
    }

    private IReadOnlyList<ProcessUsage> SampleTopProcesses()
    {
        var results = new List<ProcessUsage>();
        long now = Stopwatch.GetTimestamp();
        var seenPids = new HashSet<int>();

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                int pid = proc.Id;
                if (pid <= 4) continue;
                seenPids.Add(pid);

                double memMb = proc.WorkingSet64 / (1024.0 * 1024.0);
                TimeSpan cpuTime = proc.TotalProcessorTime;
                double cpuPct = 0;

                if (_prevProcessCpu.TryGetValue(pid, out var prev))
                {
                    double wallSec = (now - prev.Ticks) / (double)Stopwatch.Frequency;
                    if (wallSec > 0.1)
                    {
                        double cpuSec = (cpuTime - prev.TotalCpu).TotalSeconds;
                        cpuPct = Math.Clamp((cpuSec / (wallSec * _logicalCores)) * 100.0, 0, 100);
                    }
                }

                _prevProcessCpu[pid] = (cpuTime, now);
                results.Add(new ProcessUsage(proc.ProcessName, pid, cpuPct, memMb));
            }
            catch
            {
                // Access denied or exited process
            }
            finally
            {
                proc.Dispose();
            }
        }

        // Prune exited PIDs
        foreach (var key in _prevProcessCpu.Keys.Where(k => !seenPids.Contains(k)).ToList())
        {
            _prevProcessCpu.Remove(key);
        }

        return results
            .OrderByDescending(p => p.CpuPct * 10.0 + p.MemoryMb / 256.0)
            .Take(4)
            .ToList();
    }

    private static (long Recv, long Sent) ReadTotalNetworkBytes()
    {
        long recv = 0, sent = 0;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                {
                    continue;
                }
                var stats = nic.GetIPStatistics();
                recv += stats.BytesReceived;
                sent += stats.BytesSent;
            }
        }
        catch { }
        return (recv, sent);
    }

    private static string ReadCpuBrandName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var name = key?.GetValue("ProcessorNameString")?.ToString()?.Trim();
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }
        catch { }
        return "Processor";
    }

    private SystemProcessorPerformanceInformation[]? QueryProcessorPerformanceInfo()
    {
        int structSize = Marshal.SizeOf<SystemProcessorPerformanceInformation>();
        int bufferSize = structSize * _logicalCores;
        IntPtr buffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            int status = NtQuerySystemInformation(
                SystemProcessorPerformanceInformationClass,
                buffer,
                bufferSize,
                out int returnLength);

            if (status != 0) return null;

            int count = returnLength / structSize;
            var result = new SystemProcessorPerformanceInformation[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = Marshal.PtrToStructure<SystemProcessorPerformanceInformation>(
                    IntPtr.Add(buffer, i * structSize));
            }
            return result;
        }
        catch
        {
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        _diskReadCounter?.Dispose();
        _diskWriteCounter?.Dispose();
        _cpuBaseFreqCounter?.Dispose();
        _cpuPerfPctCounter?.Dispose();
    }

    private const int SystemProcessorPerformanceInformationClass = 8;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemProcessorPerformanceInformation
    {
        public long IdleTime;
        public long KernelTime;
        public long UserTime;
        public long DpcTime;
        public long InterruptTime;
        public uint InterruptCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int infoLength, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
}
