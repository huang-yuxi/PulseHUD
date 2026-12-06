using PulseHUD.Core.Config;
using PulseHUD.Core.Models;
using PulseHUD.Core.Services;
using Xunit;

namespace PulseHUD.Core.Tests;

public class GameDetectorTests
{
    private readonly GameDetector _detector = new();
    private readonly OverlayConfig _config = new();

    [Theory]
    [InlineData("explorer")]
    [InlineData("chrome.exe")]
    [InlineData("msedge")]
    [InlineData("discord")]
    [InlineData("Code")]
    [InlineData("PulseHUD")]
    public void NonGameApps_AreHiddenEvenWhenFullscreen(string procName)
    {
        var fakeFrames = FrameMetrics.Empty with { IsActive3D = true, ActiveProcessId = 555, ActiveProcessName = procName };
        bool detected = _detector.IsForegroundGame(procName, 555, isForegroundFullscreen: true, fakeFrames, _config);
        Assert.False(detected);
    }

    [Fact]
    public void ActivePresentMonGame_IsDetected()
    {
        var frames = FrameMetrics.Empty with { IsActive3D = true, ActiveProcessId = 7777, ActiveProcessName = "Cyberpunk2077.exe", Fps = 120 };
        bool detected = _detector.IsForegroundGame("Cyberpunk2077", 7777, isForegroundFullscreen: false, frames, _config);
        Assert.True(detected);
    }

    [Fact]
    public void BorderlessFullscreenNonExcludedApp_IsDetectedWithoutPresentMon()
    {
        bool detected = _detector.IsForegroundGame("Helldivers2", 8888, isForegroundFullscreen: true, FrameMetrics.Empty, _config);
        Assert.True(detected);
    }

    [Fact]
    public void AlwaysGameInclusion_OverridesExclusion()
    {
        var cfg = new OverlayConfig();
        cfg.AlwaysGameProcessInclusions.Add("chrome");

        bool detected = _detector.IsForegroundGame("chrome.exe", 999, isForegroundFullscreen: false, FrameMetrics.Empty, cfg);
        Assert.True(detected);
    }
}
