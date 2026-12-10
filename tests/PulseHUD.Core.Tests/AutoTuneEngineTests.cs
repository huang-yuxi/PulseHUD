using System.Net.Http;
using PulseHUD.Core.Config;
using PulseHUD.Core.Models;
using PulseHUD.Core.Services;
using Xunit;

namespace PulseHUD.Core.Tests;

public class AutoTuneEngineTests
{
    private sealed class FakeHardware : ITuningHardwareController
    {
        public GpuOcProfile LastApplied { get; private set; } = new();
        public int ResetCount { get; private set; }

        public TuningApplyResult ApplyProfile(GpuOcProfile profile)
        {
            LastApplied = profile;
            return new TuningApplyResult(true, "OK");
        }

        public TuningApplyResult ResetToStockWithRetry()
        {
            ResetCount++;
            LastApplied = new GpuOcProfile { Name = "Stock" };
            return new TuningApplyResult(true, "Reset");
        }

        public GpuMetrics PollGpu() =>
            new("RTX 5090", 98, 50, 8000, 32768, 68, null, 500, 600, 2850, 16500, 55, "None", true);
    }

    private sealed class FakeWorker : IStressWorkerRunner
    {
        private readonly FakeHardware _hw;
        private readonly int _eccKneeAfterburnerMhz;
        private readonly int _maxStableUncappedCore;
        private readonly int _maxStableCappedCore;
        private readonly int _stretchAboveCappedCore;

        public FakeWorker(FakeHardware hw, int eccKneeAfterburnerMhz = 3000, int maxStableUncappedCore = 195, int maxStableCappedCore = 255, int stretchAboveCappedCore = 999)
        {
            _hw = hw;
            _eccKneeAfterburnerMhz = eccKneeAfterburnerMhz;
            _maxStableUncappedCore = maxStableUncappedCore;
            _maxStableCappedCore = maxStableCappedCore;
            _stretchAboveCappedCore = stretchAboveCappedCore;
        }

        public Task<WorkerStepResult> RunStepAsync(string mode, int durationSeconds, int trials, bool adaptive, Action<string> onHeartbeat, CancellationToken ct)
        {
            var p = _hw.LastApplied;
            if (mode == "presoak")
            {
                return Task.FromResult(new WorkerStepResult(true, mode, 650, 0, 0, 0.5, 0, 100, 1, 0, false, false, 2850, 2820, 530, 69, 0, ""));
            }

            if (mode == "vram")
            {
                // Bandwidth rises up to +2500 MHz, then regresses due to GDDR7 ECC at _eccKneeAfterburnerMhz
                double bw = p.MemOffsetMhz switch
                {
                    0 => 1450,
                    500 => 1500,
                    1000 => 1545,
                    1500 => 1595,
                    2000 => 1640,
                    2500 => 1690,
                    >= 3000 => p.MemOffsetMhz >= _eccKneeAfterburnerMhz ? 1620 : 1740,
                    _ => 1500
                };
                return Task.FromResult(new WorkerStepResult(true, mode, bw, bw, bw - 5, 0.4, 0, 15, 1, 0, false, false, 2850, 2820, 320, 62, 0, "", PeakMemClockMhz: 13801 + p.MemOffsetMhz));
            }

            if (mode == "tensor")
            {
                int maxStable = p.ClockCeilingMhz > 0 ? _maxStableCappedCore : _maxStableUncappedCore;
                bool passT = p.CoreOffsetMhz <= maxStable;
                double tflops = 195.0 + p.CoreOffsetMhz * 0.08;
                return Task.FromResult(new WorkerStepResult(passT, mode, passT ? tflops : 0, 0, 0, 0.4, passT ? 0 : 3, 200, 1, passT ? 0 : 2, false, false, 2895, 2880, 340, 56, 1, passT ? "" : "Tensor SDC mismatch"));
            }

            // DXR / Graphics mode
            int maxStableCore = p.ClockCeilingMhz > 0 ? _maxStableCappedCore : _maxStableUncappedCore;
            bool pass = p.CoreOffsetMhz <= maxStableCore;
            bool tdr = !pass && p.CoreOffsetMhz >= maxStableCore + 30;
            double score = 650 + p.CoreOffsetMhz * 0.4 + p.MemOffsetMhz * 0.01;
            if (p.ClockCeilingMhz > 0 && p.CoreOffsetMhz > _stretchAboveCappedCore)
            {
                // Simulate Blackwell voltage-starved clock stretching (-2.5% score drop!)
                score = (650 + _stretchAboveCappedCore * 0.4 + p.MemOffsetMhz * 0.01) * 0.975;
            }
            int peakClk = p.ClockCeilingMhz > 0 ? p.ClockCeilingMhz : (2850 + p.CoreOffsetMhz);
            double power = p.ClockCeilingMhz > 0 ? 415 : 530;

            return Task.FromResult(new WorkerStepResult(
                Passed: pass,
                Mode: mode,
                Score: pass ? score : 0,
                BandwidthGbPerSec: 0,
                MinTrialBandwidthGbPerSec: 0,
                CvPercent: 0.4,
                ChecksumErrors: pass || tdr ? 0 : 2,
                FramesCompleted: pass ? 200 : 0,
                ElapsedSeconds: 1,
                ExitCode: pass ? 0 : (tdr ? 3 : 2),
                TdrDetected: tdr,
                TimedOut: false,
                PeakGpuClockMhz: peakClk,
                AvgGpuClockMhz: peakClk - 15,
                AvgGpuPowerW: power,
                PeakGpuTempC: p.ClockCeilingMhz > 0 ? 64 : 73,
                ObservedPstate: 0,
                ErrorMessage: pass ? "" : (tdr ? "Event 4101 TDR" : "Checksum mismatch")));
        }
    }

    [Fact]
    public async Task VramSweep_DetectsEccKneeAt3000AndLocks2500()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pulsetune_vram_{Guid.NewGuid():N}");
        try
        {
            var hw = new FakeHardware();
            var worker = new FakeWorker(hw, eccKneeAfterburnerMhz: 3000);
            var store = new AutoTuneStateStore(tempDir);
            var engine = new AutoTuneEngine(hw, worker, store, settleDelayMs: 0, recoveryDelayMs: 0, tdrRecoveryDelayMs: 0);

            Assert.True(engine.Start(AutoTuneMode.VramSweepOnly));
            await WaitUntilIdleAsync(engine);

            var st = engine.CurrentState;
            Assert.Equal(AutoTuneStage.Completed, st.Stage);
            Assert.Equal(7, st.VramPoints.Count); // +0, +500, +1000, +1500, +2000, +2500, +3000
            Assert.Equal(2500, st.BestVramOffsetMhz);
            Assert.Equal(1690, st.BestVramBandwidthGbPerSec, precision: 1);
            Assert.Contains(st.VramPoints, p => p.AfterburnerMemMhz == 3000 && p.IsEccRegressed);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task FullTwoBand_FindsSafeCandidatesAndRunsWarmShootout()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pulsetune_2band_{Guid.NewGuid():N}");
        try
        {
            var hw = new FakeHardware();
            var worker = new FakeWorker(hw, eccKneeAfterburnerMhz: 3000, maxStableUncappedCore: 195, maxStableCappedCore: 255);
            var store = new AutoTuneStateStore(tempDir);
            var engine = new AutoTuneEngine(hw, worker, store, settleDelayMs: 0, recoveryDelayMs: 0, tdrRecoveryDelayMs: 0);

            Assert.True(engine.Start(AutoTuneMode.QuickTwoBand, cappedTargetMhz: 2850));
            await WaitUntilIdleAsync(engine);

            var st = engine.CurrentState;
            Assert.Equal(AutoTuneStage.Completed, st.Stage);
            Assert.Equal(2, st.BandResults.Count);
            Assert.Equal(4, st.ShootoutRows.Count); // Stock #1, Auto UV 2850, Auto Max OC, Stock #2

            var uv = st.BandResults.Single(b => b.ClockCeilingMhz == 2850);
            var maxOc = st.BandResults.Single(b => b.ClockCeilingMhz == 0);
            Assert.Equal(255, uv.MaxPassedCoreOffsetMhz);
            Assert.True(uv.RecommendedCoreOffsetMhz <= 225);
            Assert.Equal(195, maxOc.MaxPassedCoreOffsetMhz);
            Assert.True(maxOc.RecommendedCoreOffsetMhz <= 165);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void HardRebootRecovery_StopsBandAndNeverAutoResumesStress()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pulsetune_reboot_{Guid.NewGuid():N}");
        try
        {
            var store = new AutoTuneStateStore(tempDir);
            store.SaveStateAtomic(new AutoTuneStateSnapshot
            {
                RunId = "test_run",
                BootSessionId = "boot_old_0000",
                IsRunning = true,
                IsTestingCandidate = true,
                Stage = AutoTuneStage.BandUncappedSearch,
                PendingBandName = "Auto Max OC",
                PendingCoreOffsetMhz = 240,
                PendingMemOffsetMhz = 2500,
                PendingClockCeilingMhz = 0,
                LastSafeCoreOffsetMhz = 195,
                BestVramOffsetMhz = 2500
            });

            var hw = new FakeHardware();
            var engine = new AutoTuneEngine(hw, new FakeWorker(hw), store);

            bool recovered = engine.CheckHardRebootRecoveryOnStartup();
            Assert.True(recovered);
            Assert.False(engine.IsRunning);
            Assert.True(hw.ResetCount >= 1);

            var st = engine.CurrentState;
            Assert.Equal(AutoTuneStage.PausedAfterHardReboot, st.Stage);
            Assert.Single(st.BandResults);
            Assert.True(st.BandResults[0].StoppedByHardReboot);
            Assert.Equal(150, st.BandResults[0].RecommendedCoreOffsetMhz); // 195 - 45 safety margin
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void ClockAssertion_FlagsUnderClockedRun()
    {
        var starved = new WorkerStepResult(true, "graphics", 1000, 0, 0, 0.5, 0, 100, 10, 0, false, false, PeakGpuClockMhz: 1200, 1100, 120, 45, 0, "");
        Assert.False(AutoTuneEngine.VerifyClockAssertion(starved, 2850));

        var good = starved with { PeakGpuClockMhz = 2835 };
        Assert.True(AutoTuneEngine.VerifyClockAssertion(good, 2850));
    }

    [Fact]
    public async Task WebServer_ServesDashboardAndJsonStatus()
    {
        using var server = new AutoTuneWebServer(
            getTelemetry: () => TelemetrySnapshot.Empty,
            getTuneState: () => new AutoTuneStateSnapshot { Stage = AutoTuneStage.VramSweep, ProgressPct = 42, StatusBanner = "Testing +2000 MHz" },
            startTune: _ => true,
            stopTune: () => { },
            resetStock: () => { },
            importCandidates: () => { },
            port: 47899);

        Assert.True(server.Start());
        using var http = new HttpClient();
        var html = await http.GetStringAsync(server.Url);
        Assert.Contains("PulseTune Live Status", html);

        var json = await http.GetStringAsync(server.Url + "api/status");
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var tune = doc.RootElement.GetProperty("tune");
        Assert.Equal("VramSweep", tune.GetProperty("stage").GetString());
        Assert.Equal("Testing +2000 MHz", tune.GetProperty("statusBanner").GetString());
    }

    [Fact]
    public async Task ClockStretchingAutoStop_StopsBandAtPeakScoreInsteadOfOvershooting()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pulsetune_stretch_{Guid.NewGuid():N}");
        try
        {
            var hw = new FakeHardware();
            // Never crashes up to +420, but starts clock-stretching above +330 on the capped UV band
            var worker = new FakeWorker(hw, eccKneeAfterburnerMhz: 3500, maxStableUncappedCore: 270, maxStableCappedCore: 420, stretchAboveCappedCore: 330);
            var store = new AutoTuneStateStore(tempDir);
            var engine = new AutoTuneEngine(hw, worker, store, settleDelayMs: 0, recoveryDelayMs: 0, tdrRecoveryDelayMs: 0);

            Assert.True(engine.Start(AutoTuneMode.QuickTwoBand, cappedTargetMhz: 2850));
            await WaitUntilIdleAsync(engine);

            var uv = engine.CurrentState.BandResults.Single(b => b.ClockCeilingMhz == 2850);
            Assert.Contains("ClockStretching", uv.UpperFailureType);
            Assert.True(uv.MaxPassedCoreOffsetMhz <= 330);
            Assert.True(uv.RecommendedCoreOffsetMhz <= 300);
            Assert.All(engine.CurrentState.ShootoutRows, r => Assert.True(r.TensorTflops > 150));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task ExternalValidator_RecordsPassAndStepDownAdjustsCandidate()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pulsetune_extval_{Guid.NewGuid():N}");
        try
        {
            var hw = new FakeHardware();
            var worker = new FakeWorker(hw, eccKneeAfterburnerMhz: 3500, maxStableUncappedCore: 270, maxStableCappedCore: 330);
            var store = new AutoTuneStateStore(tempDir);
            var engine = new AutoTuneEngine(hw, worker, store, settleDelayMs: 0, recoveryDelayMs: 0, tdrRecoveryDelayMs: 0);

            Assert.True(engine.Start(AutoTuneMode.QuickTwoBand, cappedTargetMhz: 2850));
            await WaitUntilIdleAsync(engine);

            var beforeCore = engine.CurrentState.BandResults.Single(b => b.ClockCeilingMhz == 0).RecommendedCoreOffsetMhz;
            Assert.True(engine.ArmExternalValidation("Auto Max OC", () => TelemetrySnapshot.Empty));
            Assert.True(engine.CurrentState.IsExternalValidationArmed);

            var rec = engine.FinishExternalValidation();
            Assert.NotNull(rec);
            Assert.False(engine.CurrentState.IsExternalValidationArmed);
            Assert.Single(engine.CurrentState.ExternalValidations);

            Assert.True(engine.StepDownCandidate("Auto Max OC", 15));
            var afterCore = engine.CurrentState.BandResults.Single(b => b.ClockCeilingMhz == 0).RecommendedCoreOffsetMhz;
            Assert.Equal(beforeCore - 15, afterCore);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static async Task WaitUntilIdleAsync(AutoTuneEngine engine)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (engine.IsRunning && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(50);
        }
        Assert.False(engine.IsRunning);
    }
}
