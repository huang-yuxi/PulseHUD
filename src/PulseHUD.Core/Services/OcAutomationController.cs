using PulseHUD.Core.Config;
using PulseHUD.Core.Models;

namespace PulseHUD.Core.Services;

/// <summary>
/// Automates Per-Game OC profile switching (auto-resetting to Stock on Desktop)
/// and Thermal Auto-Stepdown protection with hysteresis so brief spikes never thrash clocks.
/// </summary>
public sealed class OcAutomationController
{
    private static readonly string[] StepdownLadder = { "Level 3", "Level 2", "Level 1", "Smart UV", "Stock" };
    private static readonly string[] VfStepdownLadder = { "VF Taper Peak", "VF High-Tier 1085mV", "VF Sweet-Spot 1025mV", "VF Silent 900mV", "VF Ultra-Eco 875mV", "Stock" };
    private static readonly string[] PascalVfStepdownLadder = { "Pascal VF Peak 1025mV", "Pascal VF Sweet-Spot 950mV", "Pascal VF Silent 900mV", "Pascal VF Ultra-Eco 850mV", "Stock" };

    private DateTimeOffset? _pendingGameSince;
    private string? _pendingTargetProfile;
    private DateTimeOffset? _overTempSince;
    private DateTimeOffset _lastStepdownAt = DateTimeOffset.MinValue;
    private string _currentAppliedProfile = "Stock";
    private volatile bool _pausedForAutoTune;

    public string CurrentAppliedProfile => _currentAppliedProfile;
    public bool IsPausedForAutoTune => _pausedForAutoTune;

    public void SetAutoTunePaused(bool paused)
    {
        _pausedForAutoTune = paused;
        if (paused)
        {
            _pendingGameSince = null;
            _pendingTargetProfile = null;
            _overTempSince = null;
        }
    }

    public void NotifyProfileAppliedManually(string profileName)
    {
        _currentAppliedProfile = profileName;
        _pendingGameSince = null;
        _pendingTargetProfile = null;
    }

    /// <summary>
    /// Evaluates one telemetry snapshot and returns a profile name to apply if an automated transition
    /// (Per-Game switch or Thermal Stepdown) should fire, or null if no change is needed.
    /// </summary>
    public (string? ProfileToApply, string? Reason) Evaluate(
        TelemetrySnapshot snap,
        OverlayConfig config,
        DateTimeOffset now)
    {
        if (_pausedForAutoTune) return (null, null);
        // 1. Thermal Watchdog takes priority over everything else
        if (config.ThermalWatchdogEnabled && snap.Gpu.IsAvailable &&
            !string.Equals(_currentAppliedProfile, "Stock", StringComparison.OrdinalIgnoreCase))
        {
            bool gpuHot = snap.Gpu.TemperatureC >= config.ThermalStepdownGpuTempC;
            bool vramHot = snap.Gpu.HotspotTempC.HasValue && snap.Gpu.HotspotTempC.Value >= config.ThermalStepdownVramTempC;

            if (gpuHot || vramHot)
            {
                _overTempSince ??= now;
                if ((now - _overTempSince.Value).TotalSeconds >= 10.0 &&
                    (now - _lastStepdownAt).TotalSeconds >= 20.0)
                {
                    string nextLower = GetNextLowerProfile(_currentAppliedProfile);
                    _overTempSince = null;
                    _lastStepdownAt = now;
                    _currentAppliedProfile = nextLower;
                    string trigger = vramHot
                        ? $"VRAM/Hotspot {snap.Gpu.HotspotTempC:F0}°C"
                        : $"GPU {snap.Gpu.TemperatureC:F0}°C";
                    return (nextLower, $"Thermal safety ({trigger}) stepped down to {nextLower}");
                }
            }
            else
            {
                _overTempSince = null;
            }
        }
        else
        {
            _overTempSince = null;
        }

        // 2. Per-Game Auto-OC & Auto-Stock on Desktop
        if (!config.PerGameOcEnabled)
        {
            _pendingGameSince = null;
            _pendingTargetProfile = null;
            return (null, null);
        }

        string? desired = null;
        if (snap.IsGameDetected && !string.IsNullOrWhiteSpace(snap.ForegroundProcessName))
        {
            string norm = GameDetector.NormalizeProcessName(snap.ForegroundProcessName);
            if (config.PerGameOcProfiles.TryGetValue(norm, out var mapped) && !string.IsNullOrWhiteSpace(mapped))
            {
                desired = mapped;
            }
            else if (!string.IsNullOrWhiteSpace(config.DefaultGameOcProfile))
            {
                desired = config.DefaultGameOcProfile;
            }
        }
        else if (config.AutoResetStockOnDesktop)
        {
            desired = "Stock";
        }

        if (string.IsNullOrWhiteSpace(desired) ||
            string.Equals(desired, _currentAppliedProfile, StringComparison.OrdinalIgnoreCase))
        {
            _pendingGameSince = null;
            _pendingTargetProfile = null;
            return (null, null);
        }

        // 3-second debounce so quick Alt-Tabs don't thrash clocks
        if (!string.Equals(_pendingTargetProfile, desired, StringComparison.OrdinalIgnoreCase))
        {
            _pendingTargetProfile = desired;
            _pendingGameSince = now;
            return (null, null);
        }

        if (_pendingGameSince.HasValue && (now - _pendingGameSince.Value).TotalSeconds >= 3.0)
        {
            _currentAppliedProfile = desired;
            _pendingGameSince = null;
            _pendingTargetProfile = null;
            string reason = snap.IsGameDetected
                ? $"Auto-OC for {snap.ForegroundProcessName}: {desired}"
                : "Returned to Desktop: Auto-reset to Stock";
            return (desired, reason);
        }

        return (null, null);
    }

    public static string GetNextLowerProfile(string current)
    {
        for (int i = 0; i < VfStepdownLadder.Length - 1; i++)
        {
            if (VfStepdownLadder[i].Equals(current, StringComparison.OrdinalIgnoreCase))
            {
                return VfStepdownLadder[i + 1];
            }
        }
        for (int i = 0; i < PascalVfStepdownLadder.Length - 1; i++)
        {
            if (PascalVfStepdownLadder[i].Equals(current, StringComparison.OrdinalIgnoreCase))
            {
                return PascalVfStepdownLadder[i + 1];
            }
        }
        for (int i = 0; i < StepdownLadder.Length - 1; i++)
        {
            if (StepdownLadder[i].Equals(current, StringComparison.OrdinalIgnoreCase))
            {
                return StepdownLadder[i + 1];
            }
        }
        return "Stock";
    }
}
