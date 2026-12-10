using PulseHUD.Core.Config;
using PulseHUD.Core.Models;
using PulseHUD.Core.Services;
using Xunit;

namespace PulseHUD.Core.Tests;

public class AlertEvaluatorAndConfigTests
{
    [Fact]
    public void EvaluatesGpuAndCpuThermalThresholds()
    {
        var thresholds = new AlertThresholds
        {
            GpuTempWarnC = 78,
            GpuTempCriticalC = 85,
            VramWarnPct = 85,
            VramCriticalPct = 95,
            CpuTempWarnC = 85,
            CpuTempCriticalC = 95
        };

        var gpu = new GpuMetrics("RTX 5090", 99, 50, 29000, 32768, 86, null, 520, 575, 2700, 14000, 65, "None", true);
        var evaluatedGpu = AlertEvaluator.WithAlerts(gpu, thresholds);

        Assert.Equal(AlertSeverity.Critical, evaluatedGpu.TempSeverity);
        Assert.Equal(AlertSeverity.Warning, evaluatedGpu.VramSeverity);

        var cpu = new CpuMetrics("Ultra 7 270K Plus", 45, new float[24], 88, Array.Empty<float>(), 140, 5200, 5500, "HWiNFO64");
        var evaluatedCpu = AlertEvaluator.WithAlerts(cpu, thresholds);
        Assert.Equal(AlertSeverity.Warning, evaluatedCpu.TempSeverity);
    }

    [Fact]
    public void ConfigService_RoundTripsOverlayConfig()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"pulsehud_test_{Guid.NewGuid():N}.json");
        try
        {
            var svc = new ConfigService(tempFile);
            var cfg = new OverlayConfig
            {
                Layout = HudLayoutMode.GraphHud,
                Anchor = AnchorCorner.TopRight,
                GamesOnlyMode = true,
                Opacity = 0.77,
                Scale = 1.15,
                ThemeName = "MidnightGlass",
                PinnedSensorIds = new List<string> { "HWINFO:0:100", "NVML:GPU:Fan" }
            };

            svc.Save(cfg);
            var loaded = svc.Load();

            Assert.Equal(HudLayoutMode.GraphHud, loaded.Layout);
            Assert.Equal(AnchorCorner.TopRight, loaded.Anchor);
            Assert.True(loaded.GamesOnlyMode);
            Assert.Equal(0.77, loaded.Opacity, precision: 2);
            Assert.Equal(1.15, loaded.Scale, precision: 2);
            Assert.Equal("MidnightGlass", loaded.ThemeName);
            Assert.Equal(2, loaded.PinnedSensorIds.Count);
            Assert.NotEmpty(loaded.OcProfiles);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void NvmlOverclock_ClampsRequestedOffsetsWithinHardwareBounds()
    {
        Assert.Equal(250, NvmlOverclockService.ClampOffset(250, -500, 500));
        Assert.Equal(500, NvmlOverclockService.ClampOffset(9999, -500, 500));
        Assert.Equal(-500, NvmlOverclockService.ClampOffset(-9999, -500, 500));
        Assert.Equal(0, NvmlOverclockService.ClampOffset(100, 200, 100));
    }

    [Fact]
    public void NvmlOverclock_ScalesGddr7MemoryOffsetToMatchAfterburner()
    {
        // RTX 5090 NVML reports max +6000 MT/s (2x Afterburner's +3000 MHz max)
        int mult = NvmlOverclockService.DetermineMemNvmlMultiplier(6000);
        Assert.Equal(2, mult);
        // +2000 MHz in Afterburner = +4000 MT/s in NVML (28 Gbps -> 32 Gbps)
        Assert.Equal(4000, NvmlOverclockService.ToNvmlMemOffset(2000, mult));

        // Legacy 1x card
        Assert.Equal(1, NvmlOverclockService.DetermineMemNvmlMultiplier(2000));
    }

    [Fact]
    public void DefaultOcProfiles_MatchRequestedThreeLevels()
    {
        var profiles = OverlayConfig.CreateDefaultOcProfiles();
        Assert.Equal(10, profiles.Count);

        var l1 = profiles.Single(p => p.Name == "Level 1");
        var l2 = profiles.Single(p => p.Name == "Level 2");
        var l3 = profiles.Single(p => p.Name == "Level 3");

        Assert.Equal((100, 3000, true), (l1.CoreOffsetMhz, l1.MemOffsetMhz, l1.UseMaxPower));
        Assert.Equal((200, 3000, true), (l2.CoreOffsetMhz, l2.MemOffsetMhz, l2.UseMaxPower));
        Assert.Equal((250, 3000, true), (l3.CoreOffsetMhz, l3.MemOffsetMhz, l3.UseMaxPower));
        Assert.Equal(6000, NvmlOverclockService.ToNvmlMemOffset(3000, 2));
    }
}
