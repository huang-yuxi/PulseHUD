using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using PulseHUD.App.Interop;
using PulseHUD.App.Themes;
using PulseHUD.Core.Config;
using PulseHUD.Core.Models;
using MediaColor = System.Windows.Media.Color;

namespace PulseHUD.App.Views;

public partial class OverlayWindow : Window
{
    private const int HotkeyToggleVisibility = 9001;
    private const int HotkeyCycleLayout = 9002;
    private const int HotkeyToggleDrawer = 9003;
    private const int HotkeyToggleDrag = 9004;
    private const int HotkeyRunAbBenchmark = 9005;
    private const int HotkeyCycleLayoutQuickAlias = 9006;

    private OverlayConfig _config;
    private HudTheme _theme;
    private TelemetrySnapshot _lastSnapshot = TelemetrySnapshot.Empty;
    private HwndSource? _hwndSource;
    private int _topmostTickCounter;
    private string? _toastMessage;
    private DateTimeOffset _toastExpiresAt = DateTimeOffset.MinValue;
    private string? _liveBenchBanner;

    // Visibility state
    private bool _manualHidden;
    private bool _manualForceShowOnDesktop;
    private bool _detailedDrawerOpen;
    private bool _dragModeUnlocked;

    public bool IsDetailedDrawerOpen => _detailedDrawerOpen;
    public bool IsDragModeUnlocked => _dragModeUnlocked;
    public bool IsManualForceShow => _manualForceShowOnDesktop;

    public event Action<OverlayConfig>? ConfigChanged;
    public event Action<bool>? DetailedDrawerToggled;
    public event Action? OverlayStateChanged;
    public event Action? AbBenchmarkTriggered;

    public OverlayWindow(OverlayConfig config)
    {
        InitializeComponent();
        _config = config.Clone();
        _theme = HudTheme.Get(_config.ThemeName);

        SourceInitialized += OverlayWindow_SourceInitialized;
        SizeChanged += OverlayWindow_SizeChanged;
        Closed += OverlayWindow_Closed;

        ApplyConfig(_config, registerHotkeys: false);
    }

    private void OverlayWindow_SourceInitialized(object? sender, EventArgs e)
    {
        Win32OverlayHelper.ConfigureOverlayWindow(this, clickThrough: !_dragModeUnlocked);
        _hwndSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _hwndSource?.AddHook(WndProc);
        RegisterHotkeys();
        PositionOverlay();
        UpdateEffectiveVisibility();
    }

    private void OverlayWindow_Closed(object? sender, EventArgs e)
    {
        UnregisterHotkeys();
        _hwndSource?.RemoveHook(WndProc);
    }

    private void OverlayWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_dragModeUnlocked && _config.Anchor != AnchorCorner.Custom)
        {
            PositionOverlay();
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32OverlayHelper.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            switch (id)
            {
                case HotkeyToggleVisibility:
                    ToggleVisibilityHotkey();
                    handled = true;
                    break;
                case HotkeyCycleLayout:
                case HotkeyCycleLayoutQuickAlias:
                    CycleLayout();
                    handled = true;
                    break;
                case HotkeyToggleDrawer:
                    ToggleDetailedDrawer();
                    handled = true;
                    break;
                case HotkeyToggleDrag:
                    ToggleDragLockMode();
                    handled = true;
                    break;
                case HotkeyRunAbBenchmark:
                    AbBenchmarkTriggered?.Invoke();
                    handled = true;
                    break;
            }
        }
        return IntPtr.Zero;
    }

    public void RegisterHotkeys()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        Win32OverlayHelper.TryRegisterHotkey(hwnd, HotkeyToggleVisibility, _config.Hotkeys.ToggleVisibility);
        Win32OverlayHelper.TryRegisterHotkey(hwnd, HotkeyCycleLayout, _config.Hotkeys.CycleLayout);
        Win32OverlayHelper.TryRegisterHotkey(hwnd, HotkeyToggleDrawer, _config.Hotkeys.ToggleDetailedDrawer);
        Win32OverlayHelper.TryRegisterHotkey(hwnd, HotkeyToggleDrag, _config.Hotkeys.ToggleDragLock);
        Win32OverlayHelper.TryRegisterHotkey(hwnd, HotkeyRunAbBenchmark, _config.Hotkeys.RunAbBenchmark);
        // Fast secondary layout-cycle hotkey that never triggers Windows Alt+Shift keyboard language switch
        if (!string.Equals(_config.Hotkeys.CycleLayout, "Ctrl+Alt+O", StringComparison.OrdinalIgnoreCase))
        {
            Win32OverlayHelper.TryRegisterHotkey(hwnd, HotkeyCycleLayoutQuickAlias, "Ctrl+Alt+O");
        }
    }

    private void UnregisterHotkeys()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        Win32OverlayHelper.UnregisterHotkey(hwnd, HotkeyToggleVisibility);
        Win32OverlayHelper.UnregisterHotkey(hwnd, HotkeyCycleLayout);
        Win32OverlayHelper.UnregisterHotkey(hwnd, HotkeyToggleDrawer);
        Win32OverlayHelper.UnregisterHotkey(hwnd, HotkeyToggleDrag);
        Win32OverlayHelper.UnregisterHotkey(hwnd, HotkeyRunAbBenchmark);
        Win32OverlayHelper.UnregisterHotkey(hwnd, HotkeyCycleLayoutQuickAlias);
    }

    public void ShowBannerToast(string message, double durationSeconds = 6.0)
    {
        _toastMessage = message;
        _toastExpiresAt = DateTimeOffset.UtcNow.AddSeconds(durationSeconds);
        UpdateBannerDisplay();
    }

    public void SetBenchmarkBanner(string? liveText)
    {
        _liveBenchBanner = liveText;
        UpdateBannerDisplay();
    }

    private void UpdateBannerDisplay()
    {
        string? text = !string.IsNullOrEmpty(_liveBenchBanner)
            ? _liveBenchBanner
            : (DateTimeOffset.UtcNow < _toastExpiresAt ? _toastMessage : null);

        if (string.IsNullOrEmpty(text))
        {
            BenchmarkBanner.Visibility = Visibility.Collapsed;
        }
        else
        {
            BenchmarkBannerText.Text = text;
            BenchmarkBanner.Visibility = Visibility.Visible;
        }
    }

    public void ApplyConfig(OverlayConfig newConfig, bool registerHotkeys = true)
    {
        _config = newConfig.Clone();
        _theme = HudTheme.Get(_config.ThemeName);

        Opacity = Math.Clamp(_config.Opacity, 0.25, 1.0);
        HudScaleTransform.ScaleX = Math.Clamp(_config.Scale, 0.7, 2.0);
        HudScaleTransform.ScaleY = Math.Clamp(_config.Scale, 0.7, 2.0);

        ApplyThemeToControls();
        UpdateLayoutVisibility();

        if (registerHotkeys)
        {
            RegisterHotkeys();
        }

        DragModeHintText.Text = $"DRAG TO MOVE · {_config.Hotkeys.ToggleDragLock.ToUpperInvariant()} TO LOCK";
        PositionOverlay();
        RenderSnapshot(_lastSnapshot);
        UpdateEffectiveVisibility();
        OverlayStateChanged?.Invoke();
    }

    public void ToggleVisibilityHotkey()
    {
        if (_config.GamesOnlyMode && !_lastSnapshot.IsGameDetected)
        {
            // On desktop while Games-Only mode is active: hotkey acts as a convenient Force-Peek toggle!
            _manualForceShowOnDesktop = !_manualForceShowOnDesktop;
            _manualHidden = false;
        }
        else
        {
            _manualHidden = !_manualHidden;
        }
        UpdateEffectiveVisibility();
        OverlayStateChanged?.Invoke();
    }

    public void SetForceShowOnDesktop(bool forceShow)
    {
        _manualForceShowOnDesktop = forceShow;
        if (forceShow) _manualHidden = false;
        UpdateEffectiveVisibility();
        OverlayStateChanged?.Invoke();
    }

    public void CycleLayout()
    {
        _config.Layout = _config.Layout switch
        {
            HudLayoutMode.MinimalBar => HudLayoutMode.CornerBlock,
            HudLayoutMode.CornerBlock => HudLayoutMode.GraphHud,
            _ => HudLayoutMode.MinimalBar
        };
        UpdateLayoutVisibility();
        if (!_lastSnapshot.IsGameDetected && _config.GamesOnlyMode)
        {
            _manualForceShowOnDesktop = true;
        }
        string modeLabel = _config.Layout switch
        {
            HudLayoutMode.MinimalBar => "Minimal Bar",
            HudLayoutMode.CornerBlock => "Compact Corner",
            HudLayoutMode.GraphHud => "Mini-Graph HUD",
            _ => _config.Layout.ToString()
        };
        ShowBannerToast($"Layout: {modeLabel}", 1.8);
        PositionOverlay();
        RenderSnapshot(_lastSnapshot);
        UpdateEffectiveVisibility();
        ConfigChanged?.Invoke(_config.Clone());
        OverlayStateChanged?.Invoke();
    }

    public void SetLayout(HudLayoutMode mode)
    {
        _config.Layout = mode;
        UpdateLayoutVisibility();
        PositionOverlay();
        ConfigChanged?.Invoke(_config.Clone());
        OverlayStateChanged?.Invoke();
    }

    public void ToggleDetailedDrawer()
    {
        _detailedDrawerOpen = !_detailedDrawerOpen;
        DetailedDrawerBorder.Visibility = _detailedDrawerOpen ? Visibility.Visible : Visibility.Collapsed;
        if (_detailedDrawerOpen && _config.GamesOnlyMode && !_lastSnapshot.IsGameDetected)
        {
            _manualForceShowOnDesktop = true;
        }
        DetailedDrawerToggled?.Invoke(_detailedDrawerOpen);
        UpdateEffectiveVisibility();
        PositionOverlay();
        OverlayStateChanged?.Invoke();
    }

    public void ToggleDragLockMode()
    {
        _dragModeUnlocked = !_dragModeUnlocked;
        DragModeBanner.Visibility = _dragModeUnlocked ? Visibility.Visible : Visibility.Collapsed;

        if (_dragModeUnlocked && _config.GamesOnlyMode && !_lastSnapshot.IsGameDetected)
        {
            _manualForceShowOnDesktop = true;
        }

        Win32OverlayHelper.SetClickThrough(this, clickThrough: !_dragModeUnlocked);

        if (!_dragModeUnlocked)
        {
            _config.Anchor = AnchorCorner.Custom;
            _config.CustomLeft = Left;
            _config.CustomTop = Top;
            ConfigChanged?.Invoke(_config.Clone());
        }

        ApplyThemeToControls();
        UpdateEffectiveVisibility();
        OverlayStateChanged?.Invoke();
    }

    private void OverlayWindow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_dragModeUnlocked) return;
        try
        {
            DragMove();
            _config.Anchor = AnchorCorner.Custom;
            _config.CustomLeft = Left;
            _config.CustomTop = Top;
        }
        catch { }
    }

    private void UpdateLayoutVisibility()
    {
        MinimalBarBorder.Visibility = _config.Layout == HudLayoutMode.MinimalBar ? Visibility.Visible : Visibility.Collapsed;
        CornerBlockBorder.Visibility = _config.Layout == HudLayoutMode.CornerBlock ? Visibility.Visible : Visibility.Collapsed;
        GraphHudBorder.Visibility = _config.Layout == HudLayoutMode.GraphHud ? Visibility.Visible : Visibility.Collapsed;
        DetailedDrawerBorder.Visibility = _detailedDrawerOpen ? Visibility.Visible : Visibility.Collapsed;

        BarSparkGroup.Visibility = _config.ShowInlineSparkline ? Visibility.Visible : Visibility.Collapsed;
        CornerCoreBars.Visibility = _config.ShowPerCoreStrip ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateEffectiveVisibility()
    {
        bool shouldShow;
        if (_dragModeUnlocked || _detailedDrawerOpen || _manualForceShowOnDesktop)
        {
            shouldShow = true;
        }
        else if (_manualHidden)
        {
            shouldShow = false;
        }
        else if (_config.GamesOnlyMode)
        {
            shouldShow = _lastSnapshot.IsGameDetected;
        }
        else
        {
            shouldShow = true;
        }

        var targetVis = shouldShow ? Visibility.Visible : Visibility.Hidden;
        if (Visibility != targetVis)
        {
            Visibility = targetVis;
            if (shouldShow)
            {
                Win32OverlayHelper.ReinforceTopmost(this);
            }
        }
    }

    public void PositionOverlay()
    {
        var screenW = SystemParameters.PrimaryScreenWidth;
        var screenH = SystemParameters.PrimaryScreenHeight;
        double margin = _config.EdgeMargin;
        double w = ActualWidth > 0 ? ActualWidth : 300;
        double h = ActualHeight > 0 ? ActualHeight : 36;

        switch (_config.Anchor)
        {
            case AnchorCorner.TopLeft:
                Left = margin;
                Top = margin;
                break;
            case AnchorCorner.TopCenter:
                Left = Math.Max(margin, (screenW - w) / 2.0);
                Top = margin;
                break;
            case AnchorCorner.TopRight:
                Left = Math.Max(margin, screenW - w - margin);
                Top = margin;
                break;
            case AnchorCorner.BottomLeft:
                Left = margin;
                Top = Math.Max(margin, screenH - h - margin - 48);
                break;
            case AnchorCorner.BottomRight:
                Left = Math.Max(margin, screenW - w - margin);
                Top = Math.Max(margin, screenH - h - margin - 48);
                break;
            case AnchorCorner.Custom:
                Left = Math.Clamp(_config.CustomLeft, 0, Math.Max(0, screenW - 60));
                Top = Math.Clamp(_config.CustomTop, 0, Math.Max(0, screenH - 30));
                break;
        }
    }

    private void ApplyThemeToControls()
    {
        var borderBrush = _dragModeUnlocked
            ? new SolidColorBrush(MediaColor.FromRgb(56, 189, 248))
            : _theme.PanelBorder;

        MinimalBarBorder.Background = _theme.PanelBackground;
        MinimalBarBorder.BorderBrush = borderBrush;
        CornerBlockBorder.Background = _theme.PanelBackground;
        CornerBlockBorder.BorderBrush = borderBrush;
        GraphHudBorder.Background = _theme.PanelBackground;
        GraphHudBorder.BorderBrush = borderBrush;
        DetailedDrawerBorder.Background = _theme.PanelBackground;
        DetailedDrawerBorder.BorderBrush = borderBrush;

        // Dividers
        BarDiv0.Fill = _theme.DividerBrush;
        BarDiv1.Fill = _theme.DividerBrush;
        BarDiv2.Fill = _theme.DividerBrush;
        BarDiv3.Fill = _theme.DividerBrush;

        // Labels & Accents
        BarFpsLbl.Foreground = _theme.TextMuted;
        BarAvgVal.Foreground = _theme.TextPrimary;
        BarLowVal.Foreground = _theme.TextMuted;
        BarGpuLbl.Foreground = _theme.GpuAccent;
        BarCpuLbl.Foreground = _theme.CpuAccent;
        BarRamLbl.Foreground = _theme.RamAccent;
        BarGpuPower.Foreground = _theme.TextMuted;
        BarGpuClock.Foreground = _theme.TextMuted;
        BarGpuVram.Foreground = _theme.TextMuted;
        BarCpuPower.Foreground = _theme.TextMuted;
        BarCpuClock.Foreground = _theme.TextMuted;
        BarRamVal.Foreground = _theme.TextPrimary;
        BarGpuLoad.Foreground = _theme.TextPrimary;
        BarCpuLoad.Foreground = _theme.TextPrimary;

        CornerFpsLbl.Foreground = _theme.TextMuted;
        CornerLowVal.Foreground = _theme.TextMuted;
        CornerProcVal.Foreground = _theme.TextMuted;
        CornerGpuLbl.Foreground = _theme.GpuAccent;
        CornerCpuLbl.Foreground = _theme.CpuAccent;
        CornerRamLbl.Foreground = _theme.RamAccent;
        CornerGpuSub.Foreground = _theme.TextMuted;
        CornerCpuSub.Foreground = _theme.TextMuted;
        CornerRamPct.Foreground = _theme.TextMuted;
        CornerRamMain.Foreground = _theme.TextPrimary;
        CornerGpuBar.Foreground = _theme.GpuAccent;
        CornerRamBar.Foreground = _theme.RamAccent;

        GraphFpsLbl.Foreground = _theme.TextMuted;
        GraphFrameSub.Foreground = _theme.TextMuted;
        GraphFrameSparkCard.Background = _theme.CardBackground;
        GraphPowerSparkCard.Background = _theme.CardBackground;
        GraphGpuLbl.Foreground = _theme.GpuAccent;
        GraphCpuLbl.Foreground = _theme.CpuAccent;
        GraphRamLbl.Foreground = _theme.RamAccent;
        GraphGpuLine2.Foreground = _theme.TextMuted;
        GraphCpuLine2.Foreground = _theme.TextMuted;
        GraphRamLine1.Foreground = _theme.TextPrimary;
        GraphRamLine2.Foreground = _theme.TextMuted;
        GraphPowerLbl.Foreground = _theme.TextMuted;
        GraphPowerVal.Foreground = _theme.TextPrimary;
        GraphCoresLbl.Foreground = _theme.TextMuted;
        GraphCoresCount.Foreground = _theme.TextMuted;

        DetailHeaderTitle.Foreground = _theme.TextPrimary;
        DetailHeaderStatus.Foreground = _theme.TextMuted;
        DetailFrameCard.Background = _theme.CardBackground;
        DetailGpuCard.Background = _theme.CardBackground;
        DetailCoresCard.Background = _theme.CardBackground;
        DetailIoCard.Background = _theme.CardBackground;
        DetailPinnedCard.Background = _theme.CardBackground;
        DetailFrameHdr.Foreground = _theme.FpsAccent;
        DetailGpuHdr.Foreground = _theme.GpuAccent;
        DetailCpuHdr.Foreground = _theme.CpuAccent;
        DetailIoHdr.Foreground = _theme.RamAccent;
        DetailPinnedHdr.Foreground = _theme.GpuAccent;

        DetailFpsLine.Foreground = _theme.TextPrimary;
        DetailFtLine.Foreground = _theme.TextMuted;
        DetailModeLine.Foreground = _theme.TextMuted;
        DetailTargetLine.Foreground = _theme.TextMuted;
        DetailGpuName.Foreground = _theme.TextPrimary;
        DetailGpuClocks.Foreground = _theme.TextMuted;
        DetailGpuPower.Foreground = _theme.TextMuted;
        DetailGpuThrottle.Foreground = _theme.TextMuted;
        DetailCpuMeta.Foreground = _theme.TextMuted;
        DetailDiskLine.Foreground = _theme.TextPrimary;
        DetailNetLine.Foreground = _theme.TextMuted;

        BarSparkline.ConfigureStyle(_theme.SparklineStrokeColor, _theme.SparklineFillColor, highlightSpikes: true, minCeiling: 16.7, spikeMultiplier: _config.Thresholds.FrameTimeSpikeMultiplier);
        GraphFrameSparkline.ConfigureStyle(_theme.SparklineStrokeColor, _theme.SparklineFillColor, highlightSpikes: true, minCeiling: 16.7, spikeMultiplier: _config.Thresholds.FrameTimeSpikeMultiplier);
        GraphPowerSparkline.ConfigureStyle(_theme.PowerSparkColor, MediaColor.FromArgb(44, _theme.PowerSparkColor.R, _theme.PowerSparkColor.G, _theme.PowerSparkColor.B), highlightSpikes: false, minCeiling: 120.0);
    }

    public void RenderSnapshot(TelemetrySnapshot snap)
    {
        _lastSnapshot = snap;
        UpdateEffectiveVisibility();

        // Periodically reinforce topmost while visible so borderless games never bury the HUD
        if (Visibility == Visibility.Visible && ++_topmostTickCounter >= 20)
        {
            _topmostTickCounter = 0;
            Win32OverlayHelper.ReinforceTopmost(this);
        }

        if (Visibility != Visibility.Visible) return;

        var f = snap.Frames;
        var g = snap.Gpu;
        var c = snap.Cpu;
        var m = snap.MemoryIo;

        string gpuTempStr = g.IsAvailable ? $"{g.TemperatureC:F0}°C" : "--°C";
        string gpuPowStr = g.IsAvailable ? $"{g.PowerWatts:F0}W" : "--W";
        string gpuClkStr = g.IsAvailable && g.GraphicsClockMhz > 0 ? $"{g.GraphicsClockMhz}MHz" : "";
        string gpuVramStr = g.IsAvailable ? $"VRAM {g.VramUsedGb:F1}GB" : "VRAM --GB";
        string cpuTempStr = c.PackageTempC.HasValue ? $"{c.PackageTempC.Value:F0}°C" : "--°C";
        string cpuPowStr = c.PackagePowerWatts.HasValue ? $"{c.PackagePowerWatts.Value:F0}W" : "--W";
        double? cpuClockMhz = c.AvgClockMhz ?? c.MaxClockMhz;
        string cpuClkStr = cpuClockMhz.HasValue && cpuClockMhz.Value > 100 ? $"{cpuClockMhz.Value / 1000.0:F2}GHz" : "";

        var fpsBrush = _theme.ResolveAlertBrush(f.FramePacingSeverity, _theme.FpsAccent);
        var gpuTempBrush = _theme.ResolveAlertBrush(g.TempSeverity, _theme.TextPrimary);
        var gpuVramBrush = _theme.ResolveAlertBrush(g.VramSeverity, _theme.TextMuted);
        var cpuTempBrush = _theme.ResolveAlertBrush(c.TempSeverity, _theme.TextPrimary);

        var pinnedReadings = ResolvePinnedSensors(snap.ExtraSensors);

        if (_config.Layout == HudLayoutMode.MinimalBar)
        {
            BarFpsGroup.Visibility = Visibility.Visible;
            if (f.IsActive3D)
            {
                BarFpsVal.Text = $"{f.Fps:F0}";
                BarFpsVal.Foreground = fpsBrush;
                BarAvgVal.Text = $" AVG {f.AverageFps:F0}";
                BarAvgVal.Foreground = _theme.TextPrimary;
                BarLowVal.Visibility = _config.ShowOnePercentLows ? Visibility.Visible : Visibility.Collapsed;
                BarLowVal.Text = $" 1% {f.OnePercentLowFps:F0}";
                UpdateBottleneckBadge(BarBottleneckBadge, BarBottleneckText, f, compact: true);
            }
            else
            {
                BarFpsVal.Text = "---";
                BarFpsVal.Foreground = _theme.TextMuted;
                BarAvgVal.Text = " AVG ---";
                BarAvgVal.Foreground = _theme.TextMuted;
                BarLowVal.Visibility = _config.ShowOnePercentLows ? Visibility.Visible : Visibility.Collapsed;
                BarLowVal.Text = " 1% ---";
                BarBottleneckBadge.Visibility = Visibility.Collapsed;
            }

            BarGpuLoad.Text = g.IsAvailable ? $"{g.UtilizationPct:F0}%" : "--%";
            BarGpuTemp.Text = $" {gpuTempStr}";
            BarGpuTemp.Foreground = gpuTempBrush;

            BarGpuPower.Visibility = _config.ShowPowerDraw ? Visibility.Visible : Visibility.Collapsed;
            BarGpuPower.Text = $" {gpuPowStr}";

            BarGpuClock.Visibility = _config.ShowClocks && !string.IsNullOrEmpty(gpuClkStr) ? Visibility.Visible : Visibility.Collapsed;
            BarGpuClock.Text = $" {gpuClkStr}";

            BarGpuVram.Visibility = _config.ShowVram ? Visibility.Visible : Visibility.Collapsed;
            BarGpuVram.Text = $" {gpuVramStr}";
            BarGpuVram.Foreground = gpuVramBrush;

            BarCpuLoad.Text = $"{c.TotalLoadPct:F0}%";
            BarCpuTemp.Text = $" {cpuTempStr}";
            BarCpuTemp.Foreground = cpuTempBrush;

            BarCpuPower.Visibility = _config.ShowPowerDraw && c.PackagePowerWatts.HasValue ? Visibility.Visible : Visibility.Collapsed;
            BarCpuPower.Text = $" {cpuPowStr}";

            BarCpuClock.Visibility = _config.ShowClocks && !string.IsNullOrEmpty(cpuClkStr) ? Visibility.Visible : Visibility.Collapsed;
            BarCpuClock.Text = $" {cpuClkStr}";

            BarRamVal.Text = $"{m.RamUsedGb:F1}GB";

            if (_config.ShowInlineSparkline)
            {
                BarSparkGroup.Visibility = f.IsActive3D ? Visibility.Visible : Visibility.Collapsed;
                if (f.IsActive3D) BarSparkline.UpdateValues(f.FrameTimeHistory);
            }

            RenderPinnedInline(pinnedReadings);
            UpdateOcAndThrottleBadge(g);
        }
        else if (_config.Layout == HudLayoutMode.CornerBlock)
        {
            CornerFpsRow.Visibility = Visibility.Visible;
            if (f.IsActive3D)
            {
                CornerFpsVal.Text = $"{f.Fps:F0}";
                CornerFpsVal.Foreground = fpsBrush;
                CornerLowVal.Text = _config.ShowOnePercentLows
                    ? $"AVG {f.AverageFps:F0} · 1% {f.OnePercentLowFps:F0} · {f.FrameTimeMs:F1}ms"
                    : $"AVG {f.AverageFps:F0} · {f.FrameTimeMs:F1}ms";
                CornerProcVal.Text = _config.ShowBottleneckIndicator && f.Bottleneck != BottleneckKind.None
                    ? $"{f.ActiveProcessName} · {FormatBottleneckTag(f, compact: false)}"
                    : f.ActiveProcessName;
            }
            else
            {
                CornerFpsVal.Text = "---";
                CornerFpsVal.Foreground = _theme.TextMuted;
                CornerLowVal.Text = _config.ShowOnePercentLows ? "AVG --- · 1% ---" : "AVG ---";
                CornerProcVal.Text = snap.PresentMonRunning ? "Waiting for 3D" : "ETW Idle (Run Admin)";
            }

            CornerGpuMain.Text = g.IsAvailable
                ? $"{g.UtilizationPct:F0}%  {gpuTempStr}{(_config.ShowClocks && !string.IsNullOrEmpty(gpuClkStr) ? "  " + gpuClkStr : "")}"
                : "No NVIDIA GPU";
            CornerGpuMain.Foreground = gpuTempBrush;
            CornerGpuSub.Text = g.IsAvailable
                ? $"{(_config.ShowPowerDraw ? gpuPowStr + " · " : "")}{(_config.ShowVram ? $"VRAM {g.VramUsedGb:F1}/{g.VramTotalGb:F0}GB" : "")}".Trim(' ', '·')
                : string.Empty;
            CornerGpuBar.Value = g.IsAvailable ? g.UtilizationPct : 0;

            CornerCpuMain.Text = $"{c.TotalLoadPct:F0}%  {cpuTempStr}{(_config.ShowClocks && !string.IsNullOrEmpty(cpuClkStr) ? "  " + cpuClkStr : "")}";
            CornerCpuMain.Foreground = cpuTempBrush;
            CornerCpuSub.Text = _config.ShowPowerDraw && c.PackagePowerWatts.HasValue ? cpuPowStr : "";
            if (_config.ShowPerCoreStrip) CornerCoreBars.UpdateLoads(c.PerCoreLoadsPct);

            CornerRamMain.Text = $"{m.RamUsedGb:F1} / {m.RamTotalGb:F0} GB";
            CornerRamPct.Text = $"{m.RamLoadPct:F0}%";
            CornerRamBar.Value = m.RamLoadPct;

            RenderPinnedCorner(pinnedReadings);
        }
        else if (_config.Layout == HudLayoutMode.GraphHud)
        {
            GraphFpsVal.Text = f.IsActive3D ? $"{f.Fps:F0}" : "---";
            GraphFpsVal.Foreground = f.IsActive3D ? fpsBrush : _theme.TextMuted;
            GraphFrameSub.Text = f.IsActive3D
                ? $"AVG {f.AverageFps:F0} · 1% {f.OnePercentLowFps:F0} · {f.FrameTimeMs:F1}ms"
                : (snap.PresentMonRunning ? "AVG --- · 1% ---" : "PresentMon Idle");
            UpdateBottleneckBadge(GraphBottleneckBadge, GraphBottleneckText, f, compact: false);
            GraphFrameSparkline.UpdateValues(f.FrameTimeHistory);

            GraphGpuLine1.Text = g.IsAvailable ? $"{g.UtilizationPct:F0}% {gpuTempStr}" : "--";
            GraphGpuLine1.Foreground = gpuTempBrush;
            GraphGpuLine2.Text = g.IsAvailable
                ? $"{gpuPowStr}{(_config.ShowClocks && !string.IsNullOrEmpty(gpuClkStr) ? $" · {gpuClkStr}" : "")}"
                : "--";

            GraphCpuLine1.Text = $"{c.TotalLoadPct:F0}% {cpuTempStr}";
            GraphCpuLine1.Foreground = cpuTempBrush;
            GraphCpuLine2.Text = c.PackagePowerWatts.HasValue
                ? $"{cpuPowStr}{(_config.ShowClocks && !string.IsNullOrEmpty(cpuClkStr) ? $" · {cpuClkStr}" : "")}"
                : (!string.IsNullOrEmpty(cpuClkStr) ? cpuClkStr : c.TempSource);

            GraphRamLine1.Text = $"{m.RamUsedGb:F1}GB";
            GraphRamLine2.Text = $"{m.RamLoadPct:F0}%";

            double totalPower = g.PowerWatts + (c.PackagePowerWatts ?? 0);
            GraphPowerVal.Text = $"{totalPower:F0} W";
            GraphPowerSparkline.UpdateValues(snap.PowerHistory);

            GraphCoresCount.Text = $"{c.PerCoreLoadsPct.Length}T";
            GraphCoreBars.UpdateLoads(c.PerCoreLoadsPct);
        }

        if (_detailedDrawerOpen)
        {
            RenderDetailedDrawer(snap, pinnedReadings);
        }

        UpdateBannerDisplay();
    }

    private void UpdateOcAndThrottleBadge(GpuMetrics g)
    {
        if (!_config.ShowOcBadgeInHud)
        {
            BarOcBadge.Visibility = Visibility.Collapsed;
            return;
        }

        bool isOcActive = !string.IsNullOrWhiteSpace(_config.ActiveOcProfileName) &&
                          !_config.ActiveOcProfileName.Equals("Stock", StringComparison.OrdinalIgnoreCase);
        bool isThrottling = g.IsAvailable &&
                            !string.IsNullOrEmpty(g.ThrottleReason) &&
                            !g.ThrottleReason.Equals("None", StringComparison.OrdinalIgnoreCase) &&
                            !g.ThrottleReason.Equals("Idle", StringComparison.OrdinalIgnoreCase);

        if (!isOcActive && !isThrottling)
        {
            BarOcBadge.Visibility = Visibility.Collapsed;
            return;
        }

        var parts = new List<string>(2);
        if (isOcActive)
        {
            var prof = _config.OcProfiles.FirstOrDefault(p => p.Name.Equals(_config.ActiveOcProfileName, StringComparison.OrdinalIgnoreCase));
            string tag = _config.ActiveOcProfileName switch
            {
                "Level 1" => "OC L1",
                "Level 2" => "OC L2",
                "Level 3" => "OC L3",
                "Smart UV" => prof is { ClockCeilingMhz: > 0 } ? $"UV {prof.ClockCeilingMhz}" : "UV",
                _ => _config.ActiveOcProfileName
            };
            if (prof != null && prof.MemOffsetMhz > 0)
            {
                int gbps = 28 + (prof.MemOffsetMhz * 2) / 1000;
                tag += $"·{gbps}G";
            }
            parts.Add(tag);
        }

        if (isThrottling)
        {
            string shortThr = g.ThrottleReason.Contains("Thermal", StringComparison.OrdinalIgnoreCase) ? "THM"
                : (g.ThrottleReason.Contains("Power", StringComparison.OrdinalIgnoreCase) ? "PWR" : "THR");
            parts.Add(shortThr);
        }

        BarOcBadgeText.Text = string.Join(" ", parts);
        BarOcBadgeText.Foreground = isThrottling ? _theme.WarnBrush : _theme.GpuAccent;
        BarOcBadge.Visibility = Visibility.Visible;
    }

    private void UpdateBottleneckBadge(Border badge, TextBlock label, FrameMetrics f, bool compact)
    {
        if (!_config.ShowBottleneckIndicator || !f.IsActive3D || f.Bottleneck == BottleneckKind.None)
        {
            badge.Visibility = Visibility.Collapsed;
            return;
        }

        label.Text = FormatBottleneckTag(f, compact);
        (MediaColor bg, System.Windows.Media.Brush fg) = f.Bottleneck switch
        {
            BottleneckKind.GpuBound => (MediaColor.FromArgb(46, 56, 189, 248), _theme.GpuAccent),
            BottleneckKind.CpuBound => (MediaColor.FromArgb(52, 251, 191, 36), _theme.WarnBrush),
            BottleneckKind.FpsCapped => (MediaColor.FromArgb(42, 52, 211, 153), _theme.FpsAccent),
            _ => (MediaColor.FromArgb(34, 148, 163, 184), _theme.TextMuted)
        };

        var bgBrush = new SolidColorBrush(bg);
        bgBrush.Freeze();
        badge.Background = bgBrush;
        label.Foreground = fg;
        badge.Visibility = Visibility.Visible;
    }

    private static string FormatBottleneckTag(FrameMetrics f, bool compact) => f.Bottleneck switch
    {
        BottleneckKind.GpuBound => compact ? $"GPU {f.GpuBusyPct:F0}%" : $"GPU-BND {f.GpuBusyPct:F0}%",
        BottleneckKind.CpuBound => compact ? "CPU-BND" : $"CPU-BND ({f.GpuBusyPct:F0}%)",
        BottleneckKind.FpsCapped => compact ? "CAP" : "FPS-CAP",
        BottleneckKind.Balanced => compact ? "BAL" : "BALANCED",
        _ => string.Empty
    };

    private void RenderDetailedDrawer(TelemetrySnapshot snap, List<ExtraSensorReading> pinnedReadings)
    {
        var f = snap.Frames;
        var g = snap.Gpu;
        var c = snap.Cpu;
        var m = snap.MemoryIo;

        string pmBadge = snap.PresentMonRunning ? "ETW OK" : "ETW Off";
        string elevBadge = snap.IsElevated ? "Admin" : "Standard";
        DetailHeaderStatus.Text = $"{pmBadge} · {c.TempSource} · {elevBadge}";

        DetailFpsLine.Text = f.IsActive3D
            ? $"FPS: {f.Fps:F0} · AVG: {f.AverageFps:F0} (1%: {f.OnePercentLowFps:F0} · 0.1%: {f.PointOnePercentLowFps:F0})"
            : "FPS: Idle (No active 3D foreground app)";
        DetailFtLine.Text = f.IsActive3D
            ? $"Frame: {f.FrameTimeMs:F2}ms · GPU: {(f.GpuBusyMs > 0 ? $"{f.GpuBusyMs:F2}ms" : "N/A")} · CPU: {(f.CpuBusyMs > 0 ? $"{f.CpuBusyMs:F2}ms" : "N/A")}"
            : "Frame: -- · GPU Busy: -- · CPU Busy: --";
        DetailModeLine.Text = f.IsActive3D
            ? $"Limiter: {f.BottleneckDetailLabel}"
            : $"Mode: {f.PresentMode}";
        DetailTargetLine.Text = $"Foreground: {(string.IsNullOrEmpty(snap.ForegroundProcessName) ? "--" : snap.ForegroundProcessName)}";

        DetailGpuName.Text = g.Name;
        DetailGpuClocks.Text = g.IsAvailable
            ? $"Core: {g.GraphicsClockMhz}MHz · Mem: {g.MemoryClockMhz}MHz"
            : "Unavailable";
        DetailGpuPower.Text = g.IsAvailable
            ? $"Power: {g.PowerWatts:F0}/{g.PowerLimitWatts:F0}W · Fan: {g.FanSpeedPct}%"
            : "--";
        DetailGpuThrottle.Text = g.IsAvailable
            ? $"Throttle: {g.ThrottleReason}" + (g.HotspotTempC.HasValue ? $" · Hot: {g.HotspotTempC.Value:F0}°C" : "")
            : "--";

        string clkText = c.AvgClockMhz.HasValue ? $"{c.AvgClockMhz.Value:F0}MHz" : "--";
        DetailCpuMeta.Text = $"Avg: {clkText} · Pkg: {(c.PackagePowerWatts.HasValue ? $"{c.PackagePowerWatts.Value:F0}W" : "--")} · {c.TempSource}";

        // Rebuild 24-core compact grid
        DetailCoresGrid.Children.Clear();
        var monoFont = (System.Windows.Media.FontFamily)Resources["MonoFont"];
        for (int i = 0; i < c.PerCoreLoadsPct.Length; i++)
        {
            float load = c.PerCoreLoadsPct[i];
            var loadBrush = load >= 85 ? _theme.CriticalBrush : (load >= 55 ? _theme.WarnBrush : _theme.TextPrimary);

            var cell = new StackPanel { Margin = new Thickness(2, 1.5, 4, 1.5) };
            var tb = new TextBlock
            {
                FontFamily = monoFont,
                FontSize = 9.5,
                Foreground = loadBrush,
                Text = $"C{i:D2} {load,3:F0}%"
            };
            var bar = new System.Windows.Controls.ProgressBar
            {
                Height = 2.5,
                Minimum = 0,
                Maximum = 100,
                Value = load,
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(MediaColor.FromArgb(30, 255, 255, 255)),
                Foreground = loadBrush,
                Margin = new Thickness(0, 1, 0, 0)
            };
            cell.Children.Add(tb);
            cell.Children.Add(bar);
            DetailCoresGrid.Children.Add(cell);
        }

        DetailDiskLine.Text = $"Disk: R {m.DiskReadMbPerSec:F1} · W {m.DiskWriteMbPerSec:F1} MB/s";
        DetailNetLine.Text = $"Net: ↓ {m.NetRecvMbps:F1} · ↑ {m.NetSendMbps:F1} Mbps";

        DetailTopProcsList.Children.Clear();
        foreach (var proc in m.TopProcesses)
        {
            DetailTopProcsList.Children.Add(new TextBlock
            {
                FontFamily = monoFont,
                FontSize = 9.5,
                Foreground = _theme.TextMuted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Text = $"{proc.Name,-13} {proc.CpuPct,4:F1}% {proc.MemoryMb,5:F0}M"
            });
        }

        DetailPinnedList.Children.Clear();
        if (pinnedReadings.Count == 0)
        {
            DetailPinnedList.Children.Add(new TextBlock
            {
                FontFamily = (System.Windows.Media.FontFamily)Resources["UiFont"],
                FontSize = 10,
                Foreground = _theme.TextMuted,
                TextWrapping = TextWrapping.Wrap,
                Text = "Pin extra NVML, LHM, or HWiNFO sensors in Tray → Settings → Sensors."
            });
        }
        else
        {
            foreach (var sensor in pinnedReadings.Take(8))
            {
                var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var nameTb = new TextBlock
                {
                    FontFamily = (System.Windows.Media.FontFamily)Resources["UiFont"],
                    FontSize = 10,
                    Foreground = _theme.TextMuted,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Text = sensor.Name
                };
                var valTb = new TextBlock
                {
                    FontFamily = monoFont,
                    FontSize = 10,
                    Foreground = _theme.TextPrimary,
                    Margin = new Thickness(6, 0, 0, 0),
                    Text = sensor.FormattedValue
                };
                Grid.SetColumn(valTb, 1);
                row.Children.Add(nameTb);
                row.Children.Add(valTb);
                DetailPinnedList.Children.Add(row);
            }
        }
    }

    private List<ExtraSensorReading> ResolvePinnedSensors(IReadOnlyList<ExtraSensorReading> all)
    {
        var result = new List<ExtraSensorReading>();
        if (_config.PinnedSensorIds.Count == 0 || all.Count == 0) return result;

        var lookup = new Dictionary<string, ExtraSensorReading>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in all) lookup.TryAdd(s.Id, s);

        foreach (var id in _config.PinnedSensorIds)
        {
            if (lookup.TryGetValue(id, out var found)) result.Add(found);
        }
        return result;
    }

    private void RenderPinnedInline(List<ExtraSensorReading> pinned)
    {
        BarPinnedContainer.Children.Clear();
        if (pinned.Count == 0)
        {
            BarPinnedContainer.Visibility = Visibility.Collapsed;
            return;
        }

        BarPinnedContainer.Visibility = Visibility.Visible;
        var monoFont = (System.Windows.Media.FontFamily)Resources["MonoFont"];
        foreach (var s in pinned.Take(3))
        {
            BarPinnedContainer.Children.Add(new System.Windows.Shapes.Rectangle
            {
                Width = 1,
                Height = 13,
                Fill = _theme.DividerBrush,
                Margin = new Thickness(8, 0, 8, 0)
            });
            BarPinnedContainer.Children.Add(new TextBlock
            {
                FontFamily = monoFont,
                FontSize = 10.5,
                Foreground = _theme.TextMuted,
                VerticalAlignment = VerticalAlignment.Center,
                Text = $"{ShortLabel(s.Name)} "
            });
            BarPinnedContainer.Children.Add(new TextBlock
            {
                FontFamily = monoFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = _theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                Text = s.FormattedValue
            });
        }
    }

    private void RenderPinnedCorner(List<ExtraSensorReading> pinned)
    {
        CornerPinnedContainer.Children.Clear();
        if (pinned.Count == 0)
        {
            CornerPinnedContainer.Visibility = Visibility.Collapsed;
            return;
        }

        CornerPinnedContainer.Visibility = Visibility.Visible;
        var monoFont = (System.Windows.Media.FontFamily)Resources["MonoFont"];
        foreach (var s in pinned.Take(4))
        {
            var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var lbl = new TextBlock
            {
                FontSize = 10,
                Foreground = _theme.TextMuted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Text = s.Name
            };
            var val = new TextBlock
            {
                FontFamily = monoFont,
                FontSize = 10.5,
                Foreground = _theme.TextPrimary,
                Text = s.FormattedValue
            };
            Grid.SetColumn(val, 1);
            g.Children.Add(lbl);
            g.Children.Add(val);
            CornerPinnedContainer.Children.Add(g);
        }
    }

    private static string ShortLabel(string name)
    {
        var trimmed = name.Trim();
        return trimmed.Length <= 10 ? trimmed : trimmed[..10];
    }
}
