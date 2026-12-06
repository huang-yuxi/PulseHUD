using PulseHUD.Core.Config;
using PulseHUD.Core.Models;

namespace PulseHUD.Core.Services;

public static class AlertEvaluator
{
    public static AlertSeverity EvaluateRange(double? value, double warnThreshold, double criticalThreshold)
    {
        if (!value.HasValue || double.IsNaN(value.Value))
            return AlertSeverity.Normal;

        if (value.Value >= criticalThreshold)
            return AlertSeverity.Critical;
        if (value.Value >= warnThreshold)
            return AlertSeverity.Warning;
        return AlertSeverity.Normal;
    }

    public static GpuMetrics WithAlerts(GpuMetrics gpu, AlertThresholds thresholds)
    {
        if (!gpu.IsAvailable) return gpu;
        var tempSev = EvaluateRange(gpu.TemperatureC, thresholds.GpuTempWarnC, thresholds.GpuTempCriticalC);
        var vramSev = EvaluateRange(gpu.VramPct, thresholds.VramWarnPct, thresholds.VramCriticalPct);
        return gpu with { TempSeverity = tempSev, VramSeverity = vramSev };
    }

    public static CpuMetrics WithAlerts(CpuMetrics cpu, AlertThresholds thresholds)
    {
        var tempSev = EvaluateRange(cpu.PackageTempC, thresholds.CpuTempWarnC, thresholds.CpuTempCriticalC);
        return cpu with { TempSeverity = tempSev };
    }
}
