namespace PulseHUD.Core.Services;

/// <summary>
/// Prevents OC boot-loops: writes a sentinel file before applying startup OC and clears it
/// once the system remains stable for 15 seconds. If the sentinel still exists on next launch,
/// startup OC is bypassed and GPU resets to Stock.
/// </summary>
public sealed class CrashSafeBootGuard
{
    public string SentinelPath { get; }
    public bool RecoveredFromCrash { get; private set; }

    public CrashSafeBootGuard(string? customSentinelPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customSentinelPath))
        {
            SentinelPath = customSentinelPath;
        }
        else
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PulseHUD");
            SentinelPath = Path.Combine(dir, "oc_boot_pending.flag");
        }
    }

    /// <summary>
    /// Returns true if safe to apply startup OC; returns false if a previous crash/TDR was detected.
    /// </summary>
    public bool BeginStartupOcCheck()
    {
        try
        {
            if (File.Exists(SentinelPath))
            {
                RecoveredFromCrash = true;
                File.Delete(SentinelPath);
                return false;
            }

            var dir = Path.GetDirectoryName(SentinelPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(SentinelPath, DateTimeOffset.UtcNow.ToString("O"));
            return true;
        }
        catch
        {
            return true;
        }
    }

    public void MarkStartupStable()
    {
        try
        {
            if (File.Exists(SentinelPath)) File.Delete(SentinelPath);
        }
        catch { }
    }
}
