using PulseHUD.Core.Config;
using PulseHUD.Core.Models;
using PulseHUD.Core.Services;
using Xunit;

namespace PulseHUD.Core.Tests;

public class Phase1OcFeaturesTests
{
    [Fact]
    public void DefaultProfiles_IncludeVerifiedPerPointVfSmartUvAndThreeLevels()
    {
        var profiles = OverlayConfig.CreateDefaultOcProfiles();
        Assert.Equal(10, profiles.Count);

        var vf875 = profiles.Single(p => p.Name == "VF Ultra-Eco 875mV");
        Assert.Equal((900, 3000, 875, 0, true), (vf875.CoreOffsetMhz, vf875.MemOffsetMhz, vf875.VfKneeVoltageMv, vf875.ClockCeilingMhz, vf875.UseMaxPower));

        var vf900 = profiles.Single(p => p.Name == "VF Silent 900mV");
        Assert.Equal((900, 3000, 900, 0, true), (vf900.CoreOffsetMhz, vf900.MemOffsetMhz, vf900.VfKneeVoltageMv, vf900.ClockCeilingMhz, vf900.UseMaxPower));

        var vf1025 = profiles.Single(p => p.Name == "VF Sweet-Spot 1025mV");
        Assert.Equal((315, 3000, 1025, 0, true), (vf1025.CoreOffsetMhz, vf1025.MemOffsetMhz, vf1025.VfKneeVoltageMv, vf1025.ClockCeilingMhz, vf1025.UseMaxPower));

        var vf1085 = profiles.Single(p => p.Name == "VF High-Tier 1085mV");
        Assert.Equal((315, 3000, 1085, 0, true), (vf1085.CoreOffsetMhz, vf1085.MemOffsetMhz, vf1085.VfKneeVoltageMv, vf1085.ClockCeilingMhz, vf1085.UseMaxPower));

        var vfTaper = profiles.Single(p => p.Name == "VF Taper Peak");
        Assert.Equal((390, 3000, 975, 240, true), (vfTaper.CoreOffsetMhz, vfTaper.MemOffsetMhz, vfTaper.VfKneeVoltageMv, vfTaper.VfTaperHighShiftMhz, vfTaper.UseMaxPower));

        var uv = profiles.Single(p => p.Name == "Smart UV");
        Assert.Equal(250, uv.CoreOffsetMhz);
        Assert.Equal(3000, uv.MemOffsetMhz);
        Assert.Equal(2850, uv.ClockCeilingMhz);
        Assert.Equal(0, uv.VfKneeVoltageMv);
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

    [Fact]
    public void NvApiVfCurve_ExtractsStrictlyMonotonicPointsAndStopsBeforeAuxPoint()
    {
        uint[] freqs = { 1_920_000, 2_520_000, 2_775_000, 3_150_000, 405_000 };
        uint[] volts = {   900_000,   950_000, 1_025_000, 1_240_000, 530_000 };
        int[] deltas = {         0,         0,         0,         0,       0 };

        var pts = NvApiVfCurveService.ExtractMonotonicCorePoints(freqs, volts, deltas);
        Assert.Equal(4, pts.Count);
        Assert.Equal(1240.0, pts[^1].VoltageMv);
    }

    [Fact]
    public void NvApiVfCurve_ComputeFlatTopPlan_FlattensAboveKneeAndPreservesLowShift()
    {
        var pts = new List<VfPointSample>
        {
            new(72,  900.0, 1920, 1920, 0),
            new(80,  950.0, 2520, 2520, 0),
            new(92, 1025.0, 2775, 2775, 0),
            new(101,1085.0, 2880, 2880, 0),
            new(126,1240.0, 3150, 3150, 0)
        };

        var plan950 = NvApiVfCurveService.ComputeFlatTopPlan(pts, targetVoltageMv: 950, lowShiftMhz: 345);
        Assert.Equal(2865, plan950.FlatTargetMhz);
        Assert.Equal(345, plan950.PerPointDeltaMhz[0]);   // 900mV <= 950mV -> +345
        Assert.Equal(345, plan950.PerPointDeltaMhz[1]);   // 950mV == knee -> +345
        Assert.Equal(90, plan950.PerPointDeltaMhz[2]);    // 2865 - 2775 = +90
        Assert.Equal(-15, plan950.PerPointDeltaMhz[3]);   // 2865 - 2880 = -15
        Assert.Equal(-285, plan950.PerPointDeltaMhz[4]);  // 2865 - 3150 = -285

        var plan1025 = NvApiVfCurveService.ComputeFlatTopPlan(pts, targetVoltageMv: 1025, lowShiftMhz: 315);
        Assert.Equal(3090, plan1025.FlatTargetMhz);
        Assert.Equal(315, plan1025.PerPointDeltaMhz[2]);  // 1025mV == knee -> +315
        Assert.Equal(-60, plan1025.PerPointDeltaMhz[4]);  // 3090 - 3150 = -60

        var taper = NvApiVfCurveService.ComputeTaperPlan(pts, taperStartMv: 1025, lowShiftMhz: 345, highShiftMhz: 270);
        Assert.Equal(345, taper.PerPointDeltaMhz[0]);     // 900mV <= 1025mV -> +345
        Assert.Equal(345, taper.PerPointDeltaMhz[2]);     // 1025mV == start -> +345
        Assert.InRange(taper.PerPointDeltaMhz[3], 315, 330); // 1085mV -> intermediate taper
        Assert.Equal(270, taper.PerPointDeltaMhz[4]);     // 1240mV == max -> +270
    }

    [Fact]
    public void ConfigService_MigratesExistingConfigToIncludeVerifiedVfPresets()
    {
        var tempCfg = Path.Combine(Path.GetTempPath(), $"pulsehud_cfg_{Guid.NewGuid():N}.json");
        try
        {
            var legacy = new OverlayConfig
            {
                OcProfiles = new List<GpuOcProfile>
                {
                    new() { Name = "Stock" },
                    new() { Name = "VF Silent 950mV", CoreOffsetMhz = 345, MemOffsetMhz = 3000, VfKneeVoltageMv = 950, UseMaxPower = true },
                    new() { Name = "Smart UV", CoreOffsetMhz = 250, MemOffsetMhz = 3000, ClockCeilingMhz = 2850, UseMaxPower = true },
                    new() { Name = "Level 1", CoreOffsetMhz = 100, MemOffsetMhz = 3000, UseMaxPower = true }
                }
            };
            var svc = new ConfigService(tempCfg);
            svc.Save(legacy);

            var loaded = svc.Load();
            Assert.Contains(loaded.OcProfiles, p => p.Name == "VF Ultra-Eco 875mV" && p.VfKneeVoltageMv == 875 && p.CoreOffsetMhz == 900);
            Assert.Contains(loaded.OcProfiles, p => p.Name == "VF Silent 900mV" && p.VfKneeVoltageMv == 900 && p.CoreOffsetMhz == 900);
            Assert.Contains(loaded.OcProfiles, p => p.Name == "VF Sweet-Spot 1025mV" && p.VfKneeVoltageMv == 1025 && p.CoreOffsetMhz == 315);
            Assert.Contains(loaded.OcProfiles, p => p.Name == "VF High-Tier 1085mV" && p.VfKneeVoltageMv == 1085 && p.CoreOffsetMhz == 315);
            Assert.Contains(loaded.OcProfiles, p => p.Name == "VF Taper Peak" && p.VfKneeVoltageMv == 975 && p.CoreOffsetMhz == 390 && p.VfTaperHighShiftMhz == 240);
        }
        finally
        {
            if (File.Exists(tempCfg)) File.Delete(tempCfg);
        }
    }

    [Fact]
    public void ThermalWatchdog_StepsDownThroughPerPointVfLadder()
    {
        Assert.Equal("VF High-Tier 1085mV", OcAutomationController.GetNextLowerProfile("VF Taper Peak"));
        Assert.Equal("VF Sweet-Spot 1025mV", OcAutomationController.GetNextLowerProfile("VF High-Tier 1085mV"));
        Assert.Equal("VF Silent 900mV", OcAutomationController.GetNextLowerProfile("VF Sweet-Spot 1025mV"));
        Assert.Equal("VF Ultra-Eco 875mV", OcAutomationController.GetNextLowerProfile("VF Silent 900mV"));
        Assert.Equal("Stock", OcAutomationController.GetNextLowerProfile("VF Ultra-Eco 875mV"));
    }

    [Fact]
    public void CreateDefaultOcProfilesForGpu_ReturnsVerifiedPascalVfProfilesOnGtx1080Ti()
    {
        Assert.True(NvmlOverclockService.IsPascalGpu("NVIDIA GeForce GTX 1080 Ti"));
        Assert.False(NvmlOverclockService.IsRtx50SeriesGpu("NVIDIA GeForce GTX 1080 Ti"));

        var pascal = OverlayConfig.CreateDefaultOcProfilesForGpu("NVIDIA GeForce GTX 1080 Ti");
        Assert.Contains(pascal, p => p.Name == "Stock");
        Assert.DoesNotContain(pascal, p => p.MemOffsetMhz >= 2000);
        Assert.DoesNotContain(pascal, p => p.Name.StartsWith("VF "));

        var sweetSpot = pascal.Single(p => p.Name == "Pascal VF Sweet-Spot 950mV");
        Assert.Equal((89, 800, 950, true), (sweetSpot.CoreOffsetMhz, sweetSpot.MemOffsetMhz, sweetSpot.VfKneeVoltageMv, sweetSpot.UseMaxPower));

        var peak = pascal.Single(p => p.Name == "Pascal VF Peak 1025mV");
        Assert.Equal((63, 800, 1025, true), (peak.CoreOffsetMhz, peak.MemOffsetMhz, peak.VfKneeVoltageMv, peak.UseMaxPower));

        var silent = pascal.Single(p => p.Name == "Pascal VF Silent 900mV");
        Assert.Equal((114, 800, 900, true), (silent.CoreOffsetMhz, silent.MemOffsetMhz, silent.VfKneeVoltageMv, silent.UseMaxPower));

        Assert.Equal("Pascal VF Sweet-Spot 950mV", OcAutomationController.GetNextLowerProfile("Pascal VF Peak 1025mV"));
        Assert.Equal("Pascal VF Silent 900mV", OcAutomationController.GetNextLowerProfile("Pascal VF Sweet-Spot 950mV"));
        Assert.Equal("Pascal VF Ultra-Eco 850mV", OcAutomationController.GetNextLowerProfile("Pascal VF Silent 900mV"));
        Assert.Equal("Stock", OcAutomationController.GetNextLowerProfile("Pascal VF Ultra-Eco 850mV"));

        var rtx5090 = OverlayConfig.CreateDefaultOcProfilesForGpu("NVIDIA GeForce RTX 5090");
        Assert.Equal(10, rtx5090.Count);
    }

    [Fact]
    public void NvApiVfCurve_ExtractsPascalGpc2ClkPointsWithDivisor2AndBinStep12_667()
    {
        uint[] freqs = { 3_240_000, 3_594_000, 3_772_000, 3_974_000, 405_000 };
        uint[] volts = {   850_000,   950_000, 1_025_000, 1_131_250, 556_250 };
        int[] deltas = {         0,         0,         0,         0,       0 };

        var pts = NvApiVfCurveService.ExtractMonotonicCorePoints(freqs, volts, deltas, freqDivisor: 2);
        Assert.Equal(4, pts.Count);
        Assert.Equal(1620.0, pts[0].BaseFreqMhz);
        Assert.Equal(1797.0, pts[1].BaseFreqMhz);
        Assert.Equal(1886.0, pts[2].BaseFreqMhz);
        Assert.Equal(1987.0, pts[3].BaseFreqMhz);

        var plan950 = NvApiVfCurveService.ComputeFlatTopPlan(pts, targetVoltageMv: 950, lowShiftMhz: 89, binStepMhz: 12.667);
        Assert.Equal(1887, plan950.FlatTargetMhz); // round(1886 / 12.667) * 12.667 = 149 * 12.667 = 1887
        Assert.Equal(89, plan950.PerPointDeltaMhz[0]);
        Assert.Equal(89, plan950.PerPointDeltaMhz[1]);
        Assert.Equal(-100, plan950.PerPointDeltaMhz[3]);
    }
}
