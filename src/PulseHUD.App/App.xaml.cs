using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using PulseHUD.App.Services;
using PulseHUD.App.Views;
using PulseHUD.Core.Config;
using PulseHUD.Core.Models;
using PulseHUD.Core.Providers;
using PulseHUD.Core.Services;

namespace PulseHUD.App;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private ConfigService? _configService;
    private OverlayConfig _config = new();
    private TelemetryAggregator? _aggregator;
    private NvmlOverclockService? _ocService;
    private readonly AbBenchmarkService _benchService = new();
    private readonly OcAutomationController _ocAutomation = new();
    private readonly CrashSafeBootGuard _bootGuard = new();
    private readonly SessionRecorder _sessionRecorder = new();
    private OverlayWindow? _overlayWindow;
    private TrayIconManager? _trayManager;
    private SettingsWindow? _settingsWindow;
    private SessionSummaryWindow? _summaryWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash(args.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) LogCrash(ex);
        };

        try
        {
            StartApplication(e);
        }
        catch (Exception ex)
        {
            LogCrash(ex);
            System.Windows.MessageBox.Show(
                $"PulseHUD failed to start:\n\n{ex.Message}\n\nSee %AppData%\\PulseHUD\\crash.log for details.",
                "PulseHUD Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void StartApplication(StartupEventArgs e)
    {
        // CLI diagnostic smoke-test mode (used for verification without opening GUI)
        if (e.Args.Any(a => a.Equals("--diagnostics", StringComparison.OrdinalIgnoreCase)))
        {
            RunDiagnosticsMode();
            Shutdown(0);
            return;
        }

        // GUI XAML initialization smoke-test mode (verifies OverlayWindow + SettingsWindow load without error)
        if (e.Args.Any(a => a.Equals("--smoke-ui", StringComparison.OrdinalIgnoreCase)))
        {
            var cfg = new OverlayConfig();
            var win = new OverlayWindow(cfg);
            win.Show();
            win.RenderSnapshot(TelemetrySnapshot.Empty);
            win.CycleLayout();
            win.CycleLayout();
            win.ToggleDetailedDrawer();
            var settings = new SettingsWindow(cfg, () => TelemetrySnapshot.Empty, _ => { }, () => { }, () => { });
            settings.Show();
            settings.Close();
            var summary = new SessionSummaryWindow(new List<GameSessionSummary>(), null, true, _ => { });
            summary.Show();
            summary.Close();
            win.Close();
            Shutdown(0);
            return;
        }

        _singleInstanceMutex = new Mutex(true, @"Local\PulseHUD_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            Shutdown(0);
            return;
        }

        _configService = new ConfigService();
        _config = _configService.Load();

        _aggregator = new TelemetryAggregator(_config);
        _ocService = new NvmlOverclockService();
        _overlayWindow = new OverlayWindow(_config);

        _overlayWindow.ConfigChanged += OnConfigUpdatedFromUi;
        _overlayWindow.DetailedDrawerToggled += isOpen => _aggregator.SetDetailedDrawerOpen(isOpen);
        _overlayWindow.OverlayStateChanged += SyncTrayState;
        _overlayWindow.AbBenchmarkTriggered += TriggerNextAbBenchmark;

        _trayManager = new TrayIconManager(_aggregator.IsElevated);
        _trayManager.PeekClicked += () => _overlayWindow.ToggleVisibilityHotkey();
        _trayManager.LayoutSelected += mode => _overlayWindow.SetLayout(mode);
        _trayManager.DetailedDrawerClicked += () => _overlayWindow.ToggleDetailedDrawer();
        _trayManager.DragLockClicked += () => _overlayWindow.ToggleDragLockMode();
        _trayManager.GamesOnlyToggled += () =>
        {
            _config.GamesOnlyMode = !_config.GamesOnlyMode;
            OnConfigUpdatedFromUi(_config);
            _overlayWindow.ApplyConfig(_config, registerHotkeys: false);
        };
        _trayManager.OcProfileSelected += name => ApplyOcProfileByName(name, manual: true);
        _trayManager.VramOffsetSelected += ApplyVramOffsetToActiveProfile;
        _trayManager.BenchmarkClicked += TriggerNextAbBenchmark;
        _trayManager.RecentSessionsClicked += () => OpenSessionSummaryWindow(null);
        _trayManager.StartWithWindowsToggled += ToggleStartWithWindows;
        _trayManager.SettingsClicked += OpenSettingsWindow;
        _trayManager.RestartElevatedClicked += RestartElevated;
        _trayManager.ExitClicked += () => Shutdown(0);

        _sessionRecorder.SessionCompleted += summary =>
        {
            if (_config.ShowPostGameSummaryPopup)
            {
                Dispatcher.BeginInvoke(() => OpenSessionSummaryWindow(summary));
            }
        };

        _benchService.RunCompleted += run =>
        {
            _overlayWindow?.Dispatcher.BeginInvoke(() =>
            {
                _overlayWindow.SetBenchmarkBanner(null);
                if (_benchService.LatestComparison == null)
                {
                    _overlayWindow.ShowBannerToast($"Run {run.Label} ({run.ProfileName}): {run.AvgFps:F1} FPS · 1% {run.AvgOnePercentLowFps:F1} · {run.AvgGpuPowerWatts:F0}W", 6.0);
                }
            });
        };
        _benchService.ComparisonReady += cmp =>
        {
            _overlayWindow?.Dispatcher.BeginInvoke(() =>
            {
                _overlayWindow.SetBenchmarkBanner(null);
                _overlayWindow.ShowBannerToast(cmp.SummaryVerdict, 10.0);
            });
        };

        if (_config.ApplyOcOnStartup)
        {
            if (_bootGuard.BeginStartupOcCheck())
            {
                ApplyOcProfileByName(_config.ActiveOcProfileName, manual: true);
                _ = Task.Delay(TimeSpan.FromSeconds(15)).ContinueWith(_ => _bootGuard.MarkStartupStable());
            }
            else
            {
                _ocService.ResetToStock();
                _config.ActiveOcProfileName = "Stock";
                _configService.Save(_config);
                _overlayWindow.ShowBannerToast("Crash-Safe Guard: Previous startup OC crashed — reverted to Stock.", 10.0);
            }
        }

        _aggregator.SnapshotUpdated += snap =>
        {
            _benchService.RecordSnapshot(snap);
            _sessionRecorder.RecordSnapshot(snap, _config);

            var (autoProfile, reason) = _ocAutomation.Evaluate(snap, _config, snap.Timestamp);
            if (!string.IsNullOrEmpty(autoProfile))
            {
                Dispatcher.BeginInvoke(() =>
                {
                    ApplyOcProfileByName(autoProfile, manual: false);
                    if (!string.IsNullOrEmpty(reason))
                    {
                        _overlayWindow?.ShowBannerToast(reason, 5.0);
                    }
                });
            }

            if (_overlayWindow == null) return;
            var liveBench = _benchService.GetLiveProgressBanner(snap.Timestamp);
            _overlayWindow.Dispatcher.BeginInvoke(() =>
            {
                _overlayWindow.SetBenchmarkBanner(liveBench);
                _overlayWindow.RenderSnapshot(snap);
            });
        };

        // Show window to initialize HWND + hotkeys; OverlayWindow immediately enforces Games-Only visibility
        _overlayWindow.Show();
        if (e.Args.Any(a => a.Equals("--peek", StringComparison.OrdinalIgnoreCase)))
        {
            _overlayWindow.SetForceShowOnDesktop(true);
        }

        _aggregator.Start();
        SyncTrayState();
    }

    private static void LogCrash(Exception ex)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PulseHUD");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"), $"[{DateTimeOffset.Now:O}]\n{ex}\n\n");
        }
        catch { }
    }

    private void OnConfigUpdatedFromUi(OverlayConfig updated)
    {
        _config = updated.Clone();
        _configService?.Save(_config);
        _aggregator?.UpdateConfig(_config);
        SyncTrayState();
    }

    private void SyncTrayState()
    {
        if (_trayManager == null || _overlayWindow == null) return;
        _trayManager.UpdateState(
            _config,
            isPeek: _overlayWindow.IsManualForceShow,
            isDrawerOpen: _overlayWindow.IsDetailedDrawerOpen,
            isDragUnlocked: _overlayWindow.IsDragModeUnlocked,
            isAutoStartEnabled: StartupManager.IsEnabled());
    }

    private void ToggleStartWithWindows()
    {
        bool currentlyEnabled = StartupManager.IsEnabled();
        var res = StartupManager.SetEnabled(!currentlyEnabled);
        _overlayWindow?.ShowBannerToast(res.Message, 4.5);
        SyncTrayState();
    }

    private void OpenSettingsWindow()
    {
        if (_settingsWindow != null && _settingsWindow.IsLoaded)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(
            currentConfig: _config,
            getSnapshot: () => _aggregator?.CurrentSnapshot ?? TelemetrySnapshot.Empty,
            applyAndSave: updated =>
            {
                OnConfigUpdatedFromUi(updated);
                _overlayWindow?.ApplyConfig(updated, registerHotkeys: true);
            },
            togglePeek: () => _overlayWindow?.ToggleVisibilityHotkey(),
            restartElevated: RestartElevated,
            ocService: _ocService,
            benchService: _benchService,
            onProfileApplied: name => _ocAutomation.NotifyProfileAppliedManually(name));

        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
    }

    private void OpenSessionSummaryWindow(GameSessionSummary? focusSession)
    {
        if (_summaryWindow != null && _summaryWindow.IsLoaded)
        {
            _summaryWindow.Close();
        }

        var sessions = _sessionRecorder.LoadRecentSessions();
        if (focusSession != null && !sessions.Any(s => s.SessionId == focusSession.SessionId))
        {
            sessions.Insert(0, focusSession);
        }

        var liveActive = _sessionRecorder.PeekActiveSession();
        if (liveActive != null && focusSession == null)
        {
            sessions.Insert(0, liveActive with { GameName = $"{liveActive.GameName} (Live)" });
        }

        _summaryWindow = new SessionSummaryWindow(
            sessions: sessions,
            initialSelection: focusSession ?? sessions.FirstOrDefault(),
            autoPopupEnabled: _config.ShowPostGameSummaryPopup,
            onAutoPopupChanged: enabled =>
            {
                _config.ShowPostGameSummaryPopup = enabled;
                _configService?.Save(_config);
            });

        _summaryWindow.Closed += (_, _) => _summaryWindow = null;
        _summaryWindow.Show();
        _summaryWindow.Activate();
    }

    private void TriggerNextAbBenchmark()
    {
        var activeProfile = _config.OcProfiles.FirstOrDefault(p =>
            p.Name.Equals(_config.ActiveOcProfileName, StringComparison.OrdinalIgnoreCase));
        int memOffset = activeProfile?.MemOffsetMhz ?? 0;
        string slot = _benchService.StartNextRun(_config.ActiveOcProfileName, memOffset, durationSeconds: 15);
        _overlayWindow?.ShowBannerToast($"Starting 15s A/B Benchmark Run {slot} ({_config.ActiveOcProfileName})...", 3.0);
    }

    private void ApplyOcProfileByName(string profileName, bool manual = true)
    {
        if (_ocService == null) return;
        var profile = _config.OcProfiles.FirstOrDefault(p => p.Name.Equals(profileName, StringComparison.OrdinalIgnoreCase));
        if (profile == null) return;

        var res = _ocService.ApplyProfile(profile);
        if (res.Success)
        {
            _config.ActiveOcProfileName = profile.Name;
            if (manual) _ocAutomation.NotifyProfileAppliedManually(profile.Name);
            _configService?.Save(_config);
            _overlayWindow?.ApplyConfig(_config, registerHotkeys: false);
            if (manual) _overlayWindow?.ShowBannerToast($"OC Applied: {profile.Name} ({res.Message})", 4.0);
            SyncTrayState();
        }
        else if (manual)
        {
            _overlayWindow?.ShowBannerToast($"OC Warning ({profile.Name}): {res.Message}", 5.0);
        }
    }

    private void ApplyVramOffsetToActiveProfile(int afterburnerMemMhz)
    {
        if (_ocService == null) return;
        var profile = _config.OcProfiles.FirstOrDefault(p =>
            p.Name.Equals(_config.ActiveOcProfileName, StringComparison.OrdinalIgnoreCase));
        if (profile == null) return;

        profile.MemOffsetMhz = afterburnerMemMhz;
        var res = _ocService.ApplyProfile(profile);
        _configService?.Save(_config);
        _overlayWindow?.ApplyConfig(_config, registerHotkeys: false);
        SyncTrayState();

        int gbps = 28 + (afterburnerMemMhz * 2) / 1000;
        _overlayWindow?.ShowBannerToast(
            res.Success ? $"VRAM {gbps} Gbps (+{afterburnerMemMhz} MHz) applied ({res.Message})" : $"VRAM Warning: {res.Message}",
            4.5);
    }

    private void RestartElevated()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath)) return;

            // Release mutex before starting elevated instance
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;

            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas"
            });

            Shutdown(0);
        }
        catch
        {
            // User cancelled UAC prompt; re-acquire mutex
            _singleInstanceMutex = new Mutex(true, @"Local\PulseHUD_SingleInstance_Mutex", out _);
        }
    }

    private static void RunDiagnosticsMode()
    {
        AttachConsole(-1); // Attach to parent terminal if launched from PowerShell/cmd
        var cfg = new OverlayConfig();
        using var agg = new TelemetryAggregator(cfg);
        agg.SetDetailedDrawerOpen(true);
        agg.Start();
        Thread.Sleep(2000);
        agg.PollHardwareSensorsOnce();
        var s = agg.CurrentSnapshot;

        Console.WriteLine("=== PulseHUD Hardware Diagnostics ===");
        Console.WriteLine($"Elevated:          {s.IsElevated}");
        Console.WriteLine($"PresentMon Path:   {PresentMonProvider.ResolvePresentMonPath() ?? "NOT FOUND"}");
        Console.WriteLine($"PresentMon Status: {agg.PresentMonStatus} (Running={s.PresentMonRunning})");
        Console.WriteLine($"GPU:               {s.Gpu.Name} (Available={s.Gpu.IsAvailable})");
        Console.WriteLine($"GPU Stats:         Load={s.Gpu.UtilizationPct:F0}% Temp={s.Gpu.TemperatureC:F0}C Power={s.Gpu.PowerWatts:F1}/{s.Gpu.PowerLimitWatts:F0}W VRAM={s.Gpu.VramUsedGb:F2}/{s.Gpu.VramTotalGb:F1}GB Clock={s.Gpu.GraphicsClockMhz}MHz Fan={s.Gpu.FanSpeedPct}%");
        Console.WriteLine($"CPU:               {s.Cpu.Name} ({s.Cpu.PerCoreLoadsPct.Length} logical cores)");
        Console.WriteLine($"CPU Stats:         Load={s.Cpu.TotalLoadPct:F1}% Temp={(s.Cpu.PackageTempC.HasValue ? $"{s.Cpu.PackageTempC:F1}C" : "N/A")} Power={(s.Cpu.PackagePowerWatts.HasValue ? $"{s.Cpu.PackagePowerWatts:F1}W" : "N/A")} Source={s.Cpu.TempSource}");
        Console.WriteLine($"RAM:               {s.MemoryIo.RamUsedGb:F1} / {s.MemoryIo.RamTotalGb:F1} GB ({s.MemoryIo.RamLoadPct:F0}%)");
        Console.WriteLine($"Disk / Net:        Disk R={s.MemoryIo.DiskReadMbPerSec:F1} W={s.MemoryIo.DiskWriteMbPerSec:F1} MB/s | Net Down={s.MemoryIo.NetRecvMbps:F2} Up={s.MemoryIo.NetSendMbps:F2} Mbps");
        Console.WriteLine($"Foreground App:    {s.ForegroundProcessName} (PID={s.ForegroundProcessId}, GameDetected={s.IsGameDetected})");
        Console.WriteLine($"Extra Sensors:     {s.ExtraSensors.Count} discovered");

        using var oc = new NvmlOverclockService();
        var ocState = oc.QueryState();
        Console.WriteLine($"NVML OC Support:   Clocks={ocState.ClockOffsetSupported} (Core {ocState.CoreMinMhz}..+{ocState.CoreMaxMhz}MHz, Mem {ocState.MemMinMhz}..+{ocState.MemMaxMhz}MHz) | Power={ocState.PowerLimitSupported} ({ocState.PowerMinWatts}..{ocState.PowerMaxWatts}W, Def={ocState.PowerDefaultWatts}W) | Fans={ocState.NumFans}");
        Console.Out.Flush();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _trayManager?.Dispose();
        _ocService?.Dispose();
        _aggregator?.Dispose();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);
}
