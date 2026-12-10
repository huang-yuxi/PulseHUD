using PulseHUD.Core.Config;
using PulseHUD.Core.Models;
using PulseHUD.Core.Services;
using Xunit;

namespace PulseHUD.Core.Tests;

public class Phase1OcFeaturesTests
{
    [Fact]
    public void DefaultProfiles_IncludeSmartUvAndThree32GbpsLevels()
    {
        var profiles = OverlayConfig.CreateDefaultOcProfiles();
        Assert.Equal(5, profiles.Count);

        var uv = profiles.Single(p => p.Name == "Smart UV");
        Assert.Equal(250, uv.CoreOffsetMhz);
        Assert.Equal(3000, uv.MemOffsetMhz);
        Assert.Equal(2850, uv.ClockCeilingMhz);
        Assert.True(uv.UseMaxPower);

        var l1 = profiles.Single(p => p.Name == "Level 1");
        var l2 = profiles.Single(p => p.Name == "Level 2");
        var l3 = profiles.Single(p => p.Name == "Level 3");
        Assert.Equal((100, 3000, 0, true), (l1.CoreOffsetMhz, l1.MemOffsetMhz, l1.ClockCeilingMhz, l1.UseMaxPower));
        Assert.Equal((200, 3000, 0, true), (l2.CoreOffsetMhz, l2.MemOffsetMhz, l2.ClockCeilingMhz, l2.UseMaxPower));
        Assert.Equal((250, 3000, 0, true), (l3.CoreOffsetMhz, l3.MemOffsetMhz, l3.ClockCeilingMhz, l3.UseMaxPower));
    }

    [Fact]
    public void AbBenchmark_DetectsSilentGddr7EccRegression()
    {
        var runA = new BenchmarkRunResult("A", "Level 2", MemOffsetMhz: 2000, 15, 150, 145.0, 120.0, 6.9, 2910, 560, 71);
        var runB = new BenchmarkRunResult("B", "Level 2", MemOffsetMhz: 3000, 15, 150, 141.0, 114.0, 7.1, 2910, 570, 72);

        var cmp = AbBenchmarkService.Compare(runA, runB);
        Assert.True(cmp.PossibleEccRegression);
        Assert.Contains("ECC Regression", cmp.SummaryVerdict);
    }

    [Fact]
    public void AbBenchmark_RecognizesEfficientUndervoltWin()
    {
        var runA = new BenchmarkRunResult("A", "Level 2", MemOffsetMhz: 2000, 15, 150, 142.0, 118.0, 7.0, 2900, 570, 75);
        var runB = new BenchmarkRunResult("B", "Smart UV", MemOffsetMhz: 2000, 15, 150, 141.5, 118.0, 7.05, 2850, 470, 66);

        var cmp = AbBenchmarkService.Compare(runA, runB);
        Assert.False(cmp.PossibleEccRegression);
        Assert.True(cmp.EfficiencyDeltaPct > 15.0);
        Assert.Contains("efficient", cmp.SummaryVerdict, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OcAutomation_AppliesPerGameOcAndResetsToStockOnDesktop()
    {
        var ctrl = new OcAutomationController();
        var cfg = new OverlayConfig
        {
            PerGameOcEnabled = true,
            AutoResetStockOnDesktop = true,
            DefaultGameOcProfile = "Level 1",
            PerGameOcProfiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["cyberpunk2077"] = "Level 3"
            }
        };

        var t0 = DateTimeOffset.UtcNow;
        var gameSnap = TelemetrySnapshot.Empty with
        {
            ForegroundProcessName = "Cyberpunk2077",
            IsGameDetected = true
        };

        // Debounce prevents immediate switch at t=0s
        Assert.Null(ctrl.Evaluate(gameSnap, cfg, t0).ProfileToApply);
        // After 3.5s -> switches to Level 3
        var (prof, _) = ctrl.Evaluate(gameSnap, cfg, t0.AddSeconds(3.5));
        Assert.Equal("Level 3", prof);

        // Return to Desktop -> debounces then resets to Stock
        var desktopSnap = TelemetrySnapshot.Empty with
        {
            ForegroundProcessName = "chrome",
            IsGameDetected = false
        };
        Assert.Null(ctrl.Evaluate(desktopSnap, cfg, t0.AddSeconds(5)).ProfileToApply);
        var (resetProf, _) = ctrl.Evaluate(desktopSnap, cfg, t0.AddSeconds(9));
        Assert.Equal("Stock", resetProf);
    }

    [Fact]
    public void ThermalWatchdog_StepsDownAfterSustainedOverTemp()
    {
        var ctrl = new OcAutomationController();
        ctrl.NotifyProfileAppliedManually("Level 3");

        var cfg = new OverlayConfig
        {
            ThermalWatchdogEnabled = true,
            ThermalStepdownGpuTempC = 83.0
        };

        var t0 = DateTimeOffset.UtcNow;
        var hotSnap = TelemetrySnapshot.Empty with
        {
            Gpu = new GpuMetrics("RTX 5090", 99, 50, 12000, 32768, 85.0, null, 580, 600, 2900, 16000, 80, "HwThermal", true)
        };

        // Brief spike (5s) should NOT trigger stepdown
        Assert.Null(ctrl.Evaluate(hotSnap, cfg, t0).ProfileToApply);
        Assert.Null(ctrl.Evaluate(hotSnap, cfg, t0.AddSeconds(5)).ProfileToApply);

        // Sustained 11s -> steps down Level 3 -> Level 2
        var (stepped, reason) = ctrl.Evaluate(hotSnap, cfg, t0.AddSeconds(11));
        Assert.Equal("Level 2", stepped);
        Assert.Contains("Thermal safety", reason);
    }

    [Fact]
    public void CrashSafeBootGuard_DetectsUnrecoveredCrashSentinel()
    {
        var tempFlag = Path.Combine(Path.GetTempPath(), $"pulsehud_boot_{Guid.NewGuid():N}.flag");
        try
        {
            // First boot writes sentinel
            var guard1 = new CrashSafeBootGuard(tempFlag);
            Assert.True(guard1.BeginStartupOcCheck());
            Assert.True(File.Exists(tempFlag));

            // Simulate crash (MarkStartupStable never called) -> next boot detects crash & blocks OC
            var guard2 = new CrashSafeBootGuard(tempFlag);
            Assert.False(guard2.BeginStartupOcCheck());
            Assert.True(guard2.RecoveredFromCrash);
            Assert.False(File.Exists(tempFlag));

            // Next clean boot succeeds and clears sentinel when stable
            var guard3 = new CrashSafeBootGuard(tempFlag);
            Assert.True(guard3.BeginStartupOcCheck());
            guard3.MarkStartupStable();
            Assert.False(File.Exists(tempFlag));
        }
        finally
        {
            if (File.Exists(tempFlag)) File.Delete(tempFlag);
        }
    }

    [Fact]
    public void StartupManager_BuildsValidElevatedUnlimitedTaskXml()
    {
        string xml = StartupManager.BuildTaskXml(
            @"J:\windows_monitor\src\PulseHUD.App\bin\Release\net10.0-windows\PulseHUD.exe",
            @"J:\windows_monitor\src\PulseHUD.App\bin\Release\net10.0-windows",
            @"PC\Max & Test");

        var doc = System.Xml.Linq.XDocument.Parse(xml);
        Assert.NotNull(doc.Root);
        Assert.Contains("HighestAvailable", xml);
        Assert.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", xml);
        Assert.Contains("PulseHUD.exe", xml);
        Assert.Contains("PC\\Max &amp; Test", xml);
    }

    [Fact]
    public void ReconcileActiveProfileName_ClearsStaleOcBadgeWhenDriverIsStock()
    {
        var profiles = OverlayConfig.CreateDefaultOcProfiles();
        var stockLive = new GpuTuningState(true, true, true, true, 0, -1000, 1000, 0, -1000, 3000, 2, 575, 575, 400, 600, 0, 30, 2, "OK");
        Assert.Equal("Stock", NvmlOverclockService.ReconcileActiveProfileName("Smart UV", stockLive, profiles));

        var uvLive = stockLive with { CoreOffsetMhz = 250, MemOffsetMhz = 3000, PowerLimitWatts = 600 };
        Assert.Equal("Smart UV", NvmlOverclockService.ReconcileActiveProfileName("Smart UV", uvLive, profiles));
    }
}
