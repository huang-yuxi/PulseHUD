using PulseHUD.Core.Config;
using PulseHUD.Core.Models;

namespace PulseHUD.Core.Services;

/// <summary>
/// Determines whether the current foreground application should be treated as a game
/// so the overlay automatically hides on Desktop, Chrome, Discord, IDEs, etc.
/// </summary>
public sealed class GameDetector
{
    public bool IsForegroundGame(
        string foregroundProcessName,
        int foregroundProcessId,
        bool isForegroundFullscreen,
        FrameMetrics frames,
        OverlayConfig config)
    {
        if (string.IsNullOrWhiteSpace(foregroundProcessName) || foregroundProcessId <= 0)
        {
            return false;
        }

        string normalized = NormalizeProcessName(foregroundProcessName);

        // 1. User's explicit inclusion list always wins
        foreach (var included in config.AlwaysGameProcessInclusions)
        {
            if (string.Equals(NormalizeProcessName(included), normalized, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        // 2. Explicit exclusion list (Explorer, Chrome, Edge, Discord, IDEs, Launchers, etc.)
        foreach (var excluded in config.NonGameProcessExclusions)
        {
            if (string.Equals(NormalizeProcessName(excluded), normalized, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        // 3. Strongest signal: PresentMon is actively seeing swapchain presents from this foreground process!
        if (frames.IsActive3D && frames.ActiveProcessId == foregroundProcessId)
        {
            return true;
        }

        // 4. Fallback if PresentMon isn't running (e.g., non-elevated launch):
        //    Non-excluded process running fullscreen / borderless fullscreen covering the monitor.
        if (isForegroundFullscreen)
        {
            return true;
        }

        return false;
    }

    public static string NormalizeProcessName(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }
        return trimmed;
    }
}
