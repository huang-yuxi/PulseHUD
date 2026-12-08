using PulseHUD.Core.Config;
using PulseHUD.Core.Models;
using PulseHUD.Core.Services;
using Xunit;

namespace PulseHUD.Core.Tests;

public class SessionRecorderTests
{
    [Fact]
    public void RecordsSessionAcrossAltTab_AndEmitsSummaryOnlyOnProcessExit()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pulsehud_sessions_{Guid.NewGuid():N}");
        var csvPath = Path.Combine(tempDir, "export.csv");
        try
        {
            bool gameAlive = true;
            var recorder = new SessionRecorder(tempDir, pid => pid == 7777 && gameAlive);
            GameSessionSummary? captured = null;
            recorder.SessionCompleted += s => captured = s;

            var cfg = new OverlayConfig
            {
                ActiveOcProfileName = "Level 2",
                MinSessionSummarySeconds = 10
            };

            var t0 = new DateTimeOffset(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);

            // 1. Play for 12 seconds in Cyberpunk2077
            for (int sec = 0; sec <= 12; sec++)
            {
                var snap = CreateGameSnap(t0.AddSeconds(sec), pid: 7777, "Cyberpunk2077", fps: 140 + (sec % 10), powerW: 510, gpuTemp: 70, cpuTemp: 62, isStutter: sec == 5);
                recorder.RecordSnapshot(snap, cfg);
            }

            // 2. Alt-Tab to Chrome for 5 seconds while game process is STILL alive -> must NOT end session!
            for (int sec = 13; sec <= 17; sec++)
            {
                var desktopSnap = TelemetrySnapshot.Empty with
                {
                    Timestamp = t0.AddSeconds(sec),
                    ForegroundProcessName = "chrome",
                    ForegroundProcessId = 1111,
                    IsGameDetected = false
                };
                recorder.RecordSnapshot(desktopSnap, cfg);
            }
            Assert.Null(captured);
            Assert.True(recorder.IsRecording);

            // 3. Game process actually exits!
            gameAlive = false;
            var exitTick = TelemetrySnapshot.Empty with
            {
                Timestamp = t0.AddSeconds(20),
                ForegroundProcessName = "explorer",
                ForegroundProcessId = 2222,
                IsGameDetected = false
            };
            recorder.RecordSnapshot(exitTick, cfg);

            Assert.NotNull(captured);
            Assert.Equal("Cyberpunk2077", captured!.GameName);
            Assert.Equal("Level 2", captured.OcProfileName);
            Assert.InRange(captured.AvgFps, 140.0, 149.0);
            Assert.Equal(1, captured.StutterCount);
            Assert.Equal(510.0, captured.PeakGpuPowerWatts, precision: 1);
            Assert.Equal(95.0, captured.AvgCpuPowerWatts, precision: 1);
            Assert.Equal(2910.0, captured.AvgGpuClockMhz, precision: 1);
            Assert.Equal(5300.0, captured.AvgCpuClockMhz, precision: 1);
            Assert.True(captured.TotalEnergyWh > 0);
            Assert.Equal(100.0, captured.GpuBoundPct, precision: 1);

            // Verify persisted session loads back cleanly & exports CSV
            var loaded = recorder.LoadRecentSessions();
            Assert.Single(loaded);
            Assert.Equal(captured.SessionId, loaded[0].SessionId);

            SessionRecorder.ExportToCsv(captured, csvPath);
            var csvLines = File.ReadAllLines(csvPath);
            Assert.True(csvLines.Length > 10);
            Assert.StartsWith("ElapsedSeconds,FPS,OnePercentLowFPS", csvLines[0]);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ShortSessionUnderThreshold_DoesNotEmitSummary()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pulsehud_short_{Guid.NewGuid():N}");
        try
        {
            bool gameAlive = true;
            var recorder = new SessionRecorder(tempDir, pid => pid == 5555 && gameAlive);
            GameSessionSummary? captured = null;
            recorder.SessionCompleted += s => captured = s;

            var cfg = new OverlayConfig { MinSessionSummarySeconds = 60 };
            var t0 = DateTimeOffset.UtcNow;

            for (int sec = 0; sec < 10; sec++)
            {
                recorder.RecordSnapshot(CreateGameSnap(t0.AddSeconds(sec), 5555, "ShortGame", 120, 400, 65, 58, false), cfg);
            }

            gameAlive = false;
            recorder.RecordSnapshot(TelemetrySnapshot.Empty with { Timestamp = t0.AddSeconds(12) }, cfg);

            Assert.Null(captured);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private static TelemetrySnapshot CreateGameSnap(
        DateTimeOffset ts, int pid, string game, double fps, double powerW, double gpuTemp, double cpuTemp, bool isStutter)
    {
        double ft = 1000.0 / fps;
        return new TelemetrySnapshot(
            Timestamp: ts,
            Frames: new FrameMetrics(fps, fps, fps * 0.82, fps * 0.72, ft, ft * 0.95, ft * 0.45, 95, BottleneckKind.GpuBound, "Independent Flip", game, pid, true, Array.Empty<float>(), isStutter ? AlertSeverity.Critical : AlertSeverity.Normal),
            Gpu: new GpuMetrics("RTX 5090", 98, 60, 14000, 32768, gpuTemp, null, powerW, 600, 2910, 16000, 55, "None", true),
            Cpu: new CpuMetrics("Ultra 7 270K Plus", 38, new float[24], cpuTemp, Array.Empty<float>(), 95, 5300, 5500, "LibreHardwareMonitor"),
            MemoryIo: MemoryAndIoMetrics.Empty,
            PowerHistory: Array.Empty<float>(),
            GpuTempHistory: Array.Empty<float>(),
            CpuTempHistory: Array.Empty<float>(),
            ExtraSensors: Array.Empty<ExtraSensorReading>(),
            ForegroundProcessName: game,
            ForegroundProcessId: pid,
            IsGameDetected: true,
            PresentMonRunning: true,
            IsElevated: true);
    }
}
