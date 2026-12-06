using System.Globalization;

namespace PulseHUD.Core.Providers;

public readonly record struct PresentMonRow(
    string Application,
    int ProcessId,
    string PresentMode,
    double MsBetweenPresents,
    double MsGpuBusy,
    double MsCpuBusy = 0
);

/// <summary>
/// Parses PresentMon v1/v2 CSV headers and streaming rows dynamically by column name.
/// </summary>
public sealed class PresentMonCsvParser
{
    private int _appIdx = -1;
    private int _pidIdx = -1;
    private int _presentModeIdx = -1;
    private int _msBetweenPresentsIdx = -1;
    private int _frameTimeIdx = -1;
    private int _gpuBusyIdx = -1;
    private int _cpuBusyIdx = -1;

    public bool IsHeaderParsed => _appIdx >= 0 && _pidIdx >= 0 && (_msBetweenPresentsIdx >= 0 || _frameTimeIdx >= 0);

    public bool TryParseHeader(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || !line.Contains(','))
            return false;

        var cols = line.Split(',');
        int app = -1, pid = -1, mode = -1, msPresents = -1, frameTime = -1, gpuBusy = -1, cpuBusy = -1;

        for (int i = 0; i < cols.Length; i++)
        {
            var col = cols[i].Trim();
            if (col.Equals("Application", StringComparison.OrdinalIgnoreCase)) app = i;
            else if (col.Equals("ProcessID", StringComparison.OrdinalIgnoreCase)) pid = i;
            else if (col.Equals("PresentMode", StringComparison.OrdinalIgnoreCase)) mode = i;
            else if (col.Equals("MsBetweenPresents", StringComparison.OrdinalIgnoreCase)) msPresents = i;
            else if (col.Equals("FrameTime", StringComparison.OrdinalIgnoreCase)) frameTime = i;
            else if (col.Equals("GPUBusy", StringComparison.OrdinalIgnoreCase) ||
                     col.Equals("MsGPUActive", StringComparison.OrdinalIgnoreCase) ||
                     col.Equals("MsGPUBusy", StringComparison.OrdinalIgnoreCase)) gpuBusy = i;
            else if (col.Equals("CPUBusy", StringComparison.OrdinalIgnoreCase) ||
                     col.Equals("MsCPUBusy", StringComparison.OrdinalIgnoreCase)) cpuBusy = i;
        }

        if (app >= 0 && pid >= 0 && (msPresents >= 0 || frameTime >= 0))
        {
            _appIdx = app;
            _pidIdx = pid;
            _presentModeIdx = mode;
            _msBetweenPresentsIdx = msPresents;
            _frameTimeIdx = frameTime;
            _gpuBusyIdx = gpuBusy;
            _cpuBusyIdx = cpuBusy;
            return true;
        }

        return false;
    }

    public bool TryParseRow(string line, out PresentMonRow row)
    {
        row = default;
        if (!IsHeaderParsed || string.IsNullOrWhiteSpace(line))
            return false;

        var cols = line.Split(',');
        int requiredMax = Math.Max(_appIdx, Math.Max(_pidIdx, _msBetweenPresentsIdx >= 0 ? _msBetweenPresentsIdx : _frameTimeIdx));
        if (cols.Length <= requiredMax)
            return false;

        if (!int.TryParse(cols[_pidIdx].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid))
            return false;

        int ftCol = _frameTimeIdx >= 0 ? _frameTimeIdx : _msBetweenPresentsIdx;
        if (!TryParseDouble(cols[ftCol], out double ftMs) || ftMs <= 0)
        {
            if (_msBetweenPresentsIdx >= 0 && _msBetweenPresentsIdx != ftCol)
            {
                if (!TryParseDouble(cols[_msBetweenPresentsIdx], out ftMs) || ftMs <= 0)
                    return false;
            }
            else
            {
                return false;
            }
        }

        double gpuBusy = 0;
        if (_gpuBusyIdx >= 0 && _gpuBusyIdx < cols.Length)
        {
            TryParseDouble(cols[_gpuBusyIdx], out gpuBusy);
        }

        double cpuBusy = 0;
        if (_cpuBusyIdx >= 0 && _cpuBusyIdx < cols.Length)
        {
            TryParseDouble(cols[_cpuBusyIdx], out cpuBusy);
        }

        string mode = _presentModeIdx >= 0 && _presentModeIdx < cols.Length
            ? cols[_presentModeIdx].Trim()
            : "Unknown";

        row = new PresentMonRow(
            Application: cols[_appIdx].Trim(),
            ProcessId: pid,
            PresentMode: mode,
            MsBetweenPresents: ftMs,
            MsGpuBusy: gpuBusy,
            MsCpuBusy: cpuBusy);
        return true;
    }

    private static bool TryParseDouble(string text, out double value)
    {
        var trimmed = text.Trim();
        if (trimmed.Equals("NA", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(trimmed))
        {
            value = 0;
            return false;
        }
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
