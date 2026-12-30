using System.Collections.ObjectModel;
using System.Windows;
using PulseHUD.App.Themes;
using PulseHUD.Core.Config;
using PulseHUD.Core.Models;
using PulseHUD.Core.Services;

namespace PulseHUD.App.Views;

public sealed class SensorRowItem
{
    public string Id { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
    public string Group { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string FormattedValue { get; init; } = string.Empty;
    public bool IsPinned { get; set; }
}

public partial class SettingsWindow : Window
{
    private readonly Func<TelemetrySnapshot> _getSnapshot;
    private readonly Action<OverlayConfig> _applyAndSave;
    private readonly Action _togglePeek;
    private readonly Action _restartElevated;
    private readonly NvmlOverclockService? _ocService;
    private readonly AbBenchmarkService? _benchService;
    private readonly Action<string>? _onProfileApplied;
    private readonly Action? _openAutoTuneWeb;
    private OverlayConfig _draft;
    private GpuTuningState _ocState = GpuTuningState.Unavailable;
    private bool _loading = true;
    private readonly ObservableCollection<SensorRowItem> _visibleSensors = new();
    private List<SensorRowItem> _allSensors = new();

    public SettingsWindow(
        OverlayConfig currentConfig,
        Func<TelemetrySnapshot> getSnapshot,
        Action<OverlayConfig> applyAndSave,
        Action togglePeek,
        Action restartElevated,
        NvmlOverclockService? ocService = null,
        AbBenchmarkService? benchService = null,
        Action<string>? onProfileApplied = null,
        Action? openAutoTuneWeb = null)
    {
        InitializeComponent();
        _draft = currentConfig.Clone();
        _getSnapshot = getSnapshot;
        _applyAndSave = applyAndSave;
        _togglePeek = togglePeek;
        _restartElevated = restartElevated;
        _ocService = ocService;
        _benchService = benchService;
        _onProfileApplied = onProfileApplied;
        _openAutoTuneWeb = openAutoTuneWeb;

        ComboLayout.ItemsSource = Enum.GetValues<HudLayoutMode>();
        ComboAnchor.ItemsSource = Enum.GetValues<AnchorCorner>();
        ComboTheme.ItemsSource = HudTheme.AvailableThemes;
        SensorsListView.ItemsSource = _visibleSensors;

        if (_benchService != null)
        {
            _benchService.StatusChanged += OnBenchUpdated;
            _benchService.RunCompleted += _ => OnBenchUpdated(string.Empty);
            _benchService.ComparisonReady += _ => OnBenchUpdated(string.Empty);
        }
        Closed += (_, _) =>
        {
            if (_benchService != null) _benchService.StatusChanged -= OnBenchUpdated;
        };

        PopulateFieldsFromDraft();
        RefreshSensors();
        RefreshOcState();
        RefreshBenchmarkLabels();
        _loading = false;
    }

    private void PopulateFieldsFromDraft()
    {
        ComboLayout.SelectedItem = _draft.Layout;
        ComboAnchor.SelectedItem = _draft.Anchor;
        ComboTheme.SelectedItem = HudTheme.AvailableThemes.Contains(_draft.ThemeName) ? _draft.ThemeName : "Obsidian";
        SliderRefresh.Value = _draft.SensorRefreshMs;
        SliderOpacity.Value = _draft.Opacity;
        SliderScale.Value = _draft.Scale;

        LblRefresh.Text = $"Sensor Refresh: {_draft.SensorRefreshMs} ms";
        LblOpacity.Text = $"Opacity: {_draft.Opacity * 100:F0}%";
        LblScale.Text = $"UI Scale: {_draft.Scale:F2}x";

        ChkStartWithWindows.IsChecked = StartupManager.IsEnabled();
        ChkGamesOnly.IsChecked = _draft.GamesOnlyMode;
        ChkPostGameSummary.IsChecked = _draft.ShowPostGameSummaryPopup;
        ChkInlineSpark.IsChecked = _draft.ShowInlineSparkline;
        ChkPerCore.IsChecked = _draft.ShowPerCoreStrip;
        ChkOnePctLow.IsChecked = _draft.ShowOnePercentLows;
        ChkBottleneck.IsChecked = _draft.ShowBottleneckIndicator;
        ChkPower.IsChecked = _draft.ShowPowerDraw;
        ChkClocks.IsChecked = _draft.ShowClocks;
        ChkVram.IsChecked = _draft.ShowVram;

        TxtHkVis.Text = _draft.Hotkeys.ToggleVisibility;
        TxtHkLayout.Text = _draft.Hotkeys.CycleLayout;
        TxtHkDrawer.Text = _draft.Hotkeys.ToggleDetailedDrawer;
        TxtHkDrag.Text = _draft.Hotkeys.ToggleDragLock;
        TxtHkBench.Text = _draft.Hotkeys.RunAbBenchmark;

        TxtGpuWarn.Text = _draft.Thresholds.GpuTempWarnC.ToString("F0");
        TxtGpuCrit.Text = _draft.Thresholds.GpuTempCriticalC.ToString("F0");
        TxtCpuWarn.Text = _draft.Thresholds.CpuTempWarnC.ToString("F0");
        TxtCpuCrit.Text = _draft.Thresholds.CpuTempCriticalC.ToString("F0");
        TxtVramWarn.Text = _draft.Thresholds.VramWarnPct.ToString("F0");
        TxtVramCrit.Text = _draft.Thresholds.VramCriticalPct.ToString("F0");

        TxtInclusions.Text = string.Join(", ", _draft.AlwaysGameProcessInclusions);
        TxtExclusions.Text = string.Join(", ", _draft.NonGameProcessExclusions);

        ChkShowOcBadge.IsChecked = _draft.ShowOcBadgeInHud;
        ChkApplyOcStartup.IsChecked = _draft.ApplyOcOnStartup;
        ChkPerGameOc.IsChecked = _draft.PerGameOcEnabled;
        ChkThermalWatchdog.IsChecked = _draft.ThermalWatchdogEnabled;
        TxtThermalCap.Text = _draft.ThermalStepdownGpuTempC.ToString("F0");
        TxtPerGameMap.Text = string.Join(", ", _draft.PerGameOcProfiles.Select(kv => $"{kv.Key}={kv.Value}"));

        var profileNames = _draft.OcProfiles.Select(p => p.Name).ToList();
        ComboOcProfile.ItemsSource = profileNames;
        ComboOcProfile.SelectedItem = profileNames.Contains(_draft.ActiveOcProfileName)
            ? _draft.ActiveOcProfileName
            : profileNames.FirstOrDefault();

        ComboDefaultGameOc.ItemsSource = profileNames;
        ComboDefaultGameOc.SelectedItem = profileNames.Contains(_draft.DefaultGameOcProfile)
            ? _draft.DefaultGameOcProfile
            : profileNames.FirstOrDefault();

        var snap = _getSnapshot();
        StatusSubtitle.Text = $"{snap.Gpu.Name} · {snap.Cpu.Name} ({snap.Cpu.PerCoreLoadsPct.Length}T) · Thermal: {snap.Cpu.TempSource} · PresentMon: {(snap.PresentMonRunning ? "Active" : "Idle")} · {(snap.IsElevated ? "Admin" : "Standard")}";
        BtnRestartAdmin.Visibility = snap.IsElevated ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SyncDraftFromUi()
    {
        if (ComboLayout.SelectedItem is HudLayoutMode layout) _draft.Layout = layout;
        if (ComboAnchor.SelectedItem is AnchorCorner anchor) _draft.Anchor = anchor;
        if (ComboTheme.SelectedItem is string theme) _draft.ThemeName = theme;

        _draft.SensorRefreshMs = (int)SliderRefresh.Value;
        _draft.Opacity = SliderOpacity.Value;
        _draft.Scale = SliderScale.Value;

        LblRefresh.Text = $"Sensor Refresh: {_draft.SensorRefreshMs} ms";
        LblOpacity.Text = $"Opacity: {_draft.Opacity * 100:F0}%";
        LblScale.Text = $"UI Scale: {_draft.Scale:F2}x";

        _draft.GamesOnlyMode = ChkGamesOnly.IsChecked == true;
        _draft.ShowPostGameSummaryPopup = ChkPostGameSummary.IsChecked == true;
        _draft.ShowInlineSparkline = ChkInlineSpark.IsChecked == true;
        _draft.ShowPerCoreStrip = ChkPerCore.IsChecked == true;
        _draft.ShowOnePercentLows = ChkOnePctLow.IsChecked == true;
        _draft.ShowBottleneckIndicator = ChkBottleneck.IsChecked == true;
        _draft.ShowPowerDraw = ChkPower.IsChecked == true;
        _draft.ShowClocks = ChkClocks.IsChecked == true;
        _draft.ShowVram = ChkVram.IsChecked == true;

        _draft.Hotkeys.ToggleVisibility = TxtHkVis.Text.Trim();
        _draft.Hotkeys.CycleLayout = TxtHkLayout.Text.Trim();
        _draft.Hotkeys.ToggleDetailedDrawer = TxtHkDrawer.Text.Trim();
        _draft.Hotkeys.ToggleDragLock = TxtHkDrag.Text.Trim();
        _draft.Hotkeys.RunAbBenchmark = TxtHkBench.Text.Trim();

        if (double.TryParse(TxtGpuWarn.Text, out double gw)) _draft.Thresholds.GpuTempWarnC = gw;
        if (double.TryParse(TxtGpuCrit.Text, out double gc)) _draft.Thresholds.GpuTempCriticalC = gc;
        if (double.TryParse(TxtCpuWarn.Text, out double cw)) _draft.Thresholds.CpuTempWarnC = cw;
        if (double.TryParse(TxtCpuCrit.Text, out double cc)) _draft.Thresholds.CpuTempCriticalC = cc;
        if (double.TryParse(TxtVramWarn.Text, out double vw)) _draft.Thresholds.VramWarnPct = vw;
        if (double.TryParse(TxtVramCrit.Text, out double vc)) _draft.Thresholds.VramCriticalPct = vc;

        _draft.AlwaysGameProcessInclusions = SplitCsv(TxtInclusions.Text);
        _draft.NonGameProcessExclusions = SplitCsv(TxtExclusions.Text);
        _draft.ShowOcBadgeInHud = ChkShowOcBadge.IsChecked == true;
        _draft.ApplyOcOnStartup = ChkApplyOcStartup.IsChecked == true;
        _draft.PerGameOcEnabled = ChkPerGameOc.IsChecked == true;
        _draft.AutoResetStockOnDesktop = _draft.PerGameOcEnabled;
        _draft.ThermalWatchdogEnabled = ChkThermalWatchdog.IsChecked == true;
        if (double.TryParse(TxtThermalCap.Text, out double tc)) _draft.ThermalStepdownGpuTempC = Math.Clamp(tc, 65, 95);
        if (ComboDefaultGameOc.SelectedItem is string defGameProf) _draft.DefaultGameOcProfile = defGameProf;
        _draft.PerGameOcProfiles = ParseKeyValueMap(TxtPerGameMap.Text);
    }

    private void RefreshOcState()
    {
        bool prevLoading = _loading;
        _loading = true;
        try
        {
            _ocState = _ocService?.QueryState() ?? GpuTuningState.Unavailable;
            LblOcStatus.Text = _ocState.StatusMessage;

            bool isRtx50 = string.IsNullOrWhiteSpace(_ocState.GpuName) || NvmlOverclockService.IsRtx50SeriesGpu(_ocState.GpuName);
            bool isPascal = NvmlOverclockService.IsPascalGpu(_ocState.GpuName);
            PanelRtx5090Presets.Visibility = isRtx50 ? Visibility.Visible : Visibility.Collapsed;
            PanelPascalPresets.Visibility = isPascal ? Visibility.Visible : Visibility.Collapsed;
            LblMemOffsetTitle.Text = _ocState.MemNvmlMultiplier == 2
                ? "VRAM Clock Offset (Afterburner MHz · 2x NVML)"
                : "VRAM Clock Offset (NVML MHz · 2x Afterburner on GDDR5X)";
            if (isPascal)
            {
                SliderClockCeiling.Minimum = 1400;
                SliderClockCeiling.Maximum = 2200;
                ChkClockCeiling.IsEnabled = false;
                ChkClockCeiling.Content = "Flat-Top Clock Ceiling (Volta+ only — use NvAPI V/F on Pascal)";
            }

            SliderCoreOffset.Minimum = _ocState.CoreMinMhz;
            SliderCoreOffset.Maximum = _ocState.CoreMaxMhz;
            SliderMemOffset.Minimum = _ocState.MemMinMhz;
            SliderMemOffset.Maximum = _ocState.MemMaxMhz;

            if (_ocState.PowerLimitSupported && _ocState.PowerDefaultWatts > 0)
            {
                SliderPowerLimit.Minimum = _ocState.PowerMinPct;
                SliderPowerLimit.Maximum = _ocState.PowerMaxPct;
                SliderPowerLimit.IsEnabled = true;
            }
            else
            {
                SliderPowerLimit.Minimum = 50;
                SliderPowerLimit.Maximum = 100;
                SliderPowerLimit.IsEnabled = false;
            }

            SliderCoreOffset.IsEnabled = _ocState.ClockOffsetSupported;
            SliderMemOffset.IsEnabled = _ocState.ClockOffsetSupported;
            ChkAutoFan.IsEnabled = _ocState.FanControlSupported;

            SliderCoreOffset.Value = Math.Clamp(_ocState.CoreOffsetMhz, SliderCoreOffset.Minimum, SliderCoreOffset.Maximum);
            SliderMemOffset.Value = Math.Clamp(_ocState.MemOffsetMhz, SliderMemOffset.Minimum, SliderMemOffset.Maximum);
            ChkClockCeiling.IsChecked = _ocState.ActiveClockCeilingMhz > 0;
            SliderClockCeiling.Value = _ocState.ActiveClockCeilingMhz > 0
                ? Math.Clamp(_ocState.ActiveClockCeilingMhz, SliderClockCeiling.Minimum, SliderClockCeiling.Maximum)
                : 2850;
            ChkMaxPower.IsChecked = _ocState.PowerLimitSupported && _ocState.PowerLimitWatts >= _ocState.PowerMaxWatts;
            SliderPowerLimit.Value = Math.Clamp(_ocState.PowerLimitPct, SliderPowerLimit.Minimum, SliderPowerLimit.Maximum);
            ChkAutoFan.IsChecked = true;
            SliderManualFan.Value = Math.Clamp(_ocState.CurrentFanPct > 30 ? _ocState.CurrentFanPct : 50, 30, 100);
            UpdateOcLabels();
        }
        finally
        {
            _loading = prevLoading;
        }
    }

    private void UpdateOcLabels()
    {
        int core = (int)Math.Round(SliderCoreOffset.Value);
        bool useCap = ChkClockCeiling.IsChecked == true;
        int capMhz = useCap ? (int)Math.Round(SliderClockCeiling.Value) : 0;
        int abMem = (int)Math.Round(SliderMemOffset.Value);
        int nvmlMem = NvmlOverclockService.ToNvmlMemOffset(abMem, _ocState.MemNvmlMultiplier);
        double gbpsDelta = nvmlMem / 1000.0;
        bool useMaxPower = ChkMaxPower.IsChecked == true;
        int pwrPct = (int)Math.Round(SliderPowerLimit.Value);
        int pwrW = useMaxPower && _ocState.PowerMaxWatts > 0
            ? _ocState.PowerMaxWatts
            : (_ocState.PowerDefaultWatts > 0 ? (int)Math.Round(_ocState.PowerDefaultWatts * pwrPct / 100.0) : 0);
        bool autoFan = ChkAutoFan.IsChecked != false;
        int fanPct = (int)Math.Round(SliderManualFan.Value);

        LblCoreOffset.Text = $"{core:+#;-#;0} MHz";
        SliderClockCeiling.IsEnabled = useCap && _ocState.ClockOffsetSupported;
        LblClockCeiling.Text = useCap ? $"Cap {capMhz} MHz (Idle 210 MHz)" : "Uncapped";
        LblMemOffset.Text = _ocState.MemNvmlMultiplier == 2
            ? $"{abMem:+#;-#;0} MHz ({28.0 + gbpsDelta:F1} Gbps · NVML {nvmlMem:+#;-#;0})"
            : (NvmlOverclockService.IsPascalGpu(_ocState.GpuName)
                ? $"{abMem:+#;-#;0} MHz NVML ({abMem / 2:+#;-#;0} MHz AB)"
                : $"{abMem:+#;-#;0} MHz");
        SliderPowerLimit.IsEnabled = !useMaxPower && _ocState.PowerLimitSupported;
        LblPowerLimit.Text = useMaxPower
            ? $"MAX ({(pwrW > 0 ? $"{pwrW}W" : "Max Budget")})"
            : (pwrW > 0 ? $"{pwrPct}% ({pwrW}W)" : $"{pwrPct}%");
        SliderManualFan.IsEnabled = !autoFan && _ocState.FanControlSupported;
        LblManualFan.Text = autoFan ? $"Auto (Now {_ocState.CurrentFanPct}%)" : $"{fanPct}%";

        var snap = _getSnapshot();
        int previewCapMhz = capMhz;
        if (previewCapMhz == 0 && ComboOcProfile.SelectedItem is string selName)
        {
            var selProf = _draft.OcProfiles.FirstOrDefault(p => p.Name.Equals(selName, StringComparison.OrdinalIgnoreCase));
            if (selProf != null && selProf.VfKneeVoltageMv > 0 && selProf.VfTaperHighShiftMhz > 0)
            {
                previewCapMhz = 0;
                LblClockCeiling.Text = $"NvAPI Per-Point V/F Taper >{selProf.VfKneeVoltageMv} mV (+{core}→+{selProf.VfTaperHighShiftMhz} MHz)";
            }
            else if (selProf != null && selProf.VfKneeVoltageMv > 0)
            {
                bool isPascalGpu = NvmlOverclockService.IsPascalGpu(_ocState.GpuName);
                int approxBase = isPascalGpu
                    ? selProf.VfKneeVoltageMv switch
                    {
                        <= 825 => 1570,
                        <= 850 => 1620,
                        <= 875 => 1658,
                        <= 900 => 1721,
                        <= 925 => 1759,
                        <= 950 => 1797,
                        <= 975 => 1823,
                        <= 1000 => 1860,
                        _ => 1886
                    }
                    : selProf.VfKneeVoltageMv switch
                    {
                        <= 875 => 1582,
                        <= 900 => 1920,
                        <= 950 => 2520,
                        <= 1025 => 2775,
                        _ => 2880
                    };
                previewCapMhz = approxBase + core;
                LblClockCeiling.Text = $"NvAPI Per-Point V/F Flat @ {selProf.VfKneeVoltageMv} mV (~{previewCapMhz} MHz)";
            }
        }
        VfCurvePreview.UpdateCurve(core, previewCapMhz, snap.Gpu.GraphicsClockMhz, snap.Gpu.ThrottleReason, NvmlOverclockService.IsPascalGpu(_ocState.GpuName));
    }

    private GpuOcProfile BuildProfileFromOcSliders(string name)
    {
        var existing = _draft.OcProfiles.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return new GpuOcProfile
        {
            Name = name,
            CoreOffsetMhz = (int)Math.Round(SliderCoreOffset.Value),
            MemOffsetMhz = (int)Math.Round(SliderMemOffset.Value),
            PowerLimitPct = (int)Math.Round(SliderPowerLimit.Value),
            UseMaxPower = ChkMaxPower.IsChecked == true,
            ClockCeilingMhz = ChkClockCeiling.IsChecked == true ? (int)Math.Round(SliderClockCeiling.Value) : 0,
            ClockFloorMhz = 210,
            VfKneeVoltageMv = existing?.VfKneeVoltageMv ?? 0,
            VfTaperHighShiftMhz = existing?.VfTaperHighShiftMhz ?? 0,
            AutoFan = ChkAutoFan.IsChecked != false,
            ManualFanPct = (int)Math.Round(SliderManualFan.Value)
        };
    }

    private void ComboOcProfile_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (ComboOcProfile.SelectedItem is not string selectedName) return;

        var prof = _draft.OcProfiles.FirstOrDefault(p => p.Name.Equals(selectedName, StringComparison.OrdinalIgnoreCase));
        if (prof == null) return;

        LoadProfileIntoOcSliders(prof);
    }

    private void LoadProfileIntoOcSliders(GpuOcProfile prof)
    {
        _loading = true;
        try
        {
            SliderCoreOffset.Value = Math.Clamp(prof.CoreOffsetMhz, SliderCoreOffset.Minimum, SliderCoreOffset.Maximum);
            SliderMemOffset.Value = Math.Clamp(prof.MemOffsetMhz, SliderMemOffset.Minimum, SliderMemOffset.Maximum);
            ChkClockCeiling.IsChecked = prof.ClockCeilingMhz > 0;
            SliderClockCeiling.Value = prof.ClockCeilingMhz > 0
                ? Math.Clamp(prof.ClockCeilingMhz, SliderClockCeiling.Minimum, SliderClockCeiling.Maximum)
                : 2850;
            ChkMaxPower.IsChecked = prof.UseMaxPower;
            SliderPowerLimit.Value = Math.Clamp(prof.UseMaxPower ? _ocState.PowerMaxPct : prof.PowerLimitPct, SliderPowerLimit.Minimum, SliderPowerLimit.Maximum);
            ChkAutoFan.IsChecked = prof.AutoFan;
            SliderManualFan.Value = Math.Clamp(prof.ManualFanPct, 30, 100);
            UpdateOcLabels();
        }
        finally
        {
            _loading = false;
        }
    }

    private void ApplyQuickLevel(string profileName)
    {
        var prof = _draft.OcProfiles.FirstOrDefault(p => p.Name.Equals(profileName, StringComparison.OrdinalIgnoreCase));
        if (prof == null) return;

        _loading = true;
        ComboOcProfile.SelectedItem = prof.Name;
        _loading = false;
        LoadProfileIntoOcSliders(prof);

        if (_ocService == null)
        {
            LblOcStatus.Text = "NVML Overclock service unavailable.";
            return;
        }

        var res = _ocService.ApplyProfile(prof);
        LblOcStatus.Text = res.Success ? $"{prof.Name} Applied: {res.Message}" : $"Warning ({prof.Name}): {res.Message}";
        _draft.ActiveOcProfileName = prof.Name;
        _onProfileApplied?.Invoke(prof.Name);
        _applyAndSave(_draft.Clone());
    }

    private void SetQuickVramOffset(int memMhz)
    {
        SliderMemOffset.Value = Math.Clamp(memMhz, SliderMemOffset.Minimum, SliderMemOffset.Maximum);
        UpdateOcLabels();

        string activeName = ComboOcProfile.SelectedItem as string ?? _draft.ActiveOcProfileName;
        var profile = BuildProfileFromOcSliders(activeName);
        string vramDesc = _ocState.MemNvmlMultiplier == 2
            ? $"{28.0 + (memMhz * 2) / 1000.0:F0} Gbps (+{memMhz} MHz)"
            : (NvmlOverclockService.IsPascalGpu(_ocState.GpuName)
                ? $"+{memMhz} MHz NVML (+{memMhz / 2} MHz AB)"
                : $"+{memMhz} MHz");
        if (_ocService != null)
        {
            var res = _ocService.ApplyProfile(profile);
            LblOcStatus.Text = res.Success
                ? $"VRAM set to {vramDesc}: {res.Message}"
                : $"VRAM Warning: {res.Message}";
        }
        else
        {
            LblOcStatus.Text = $"VRAM slider set to {vramDesc}.";
        }
    }

    private void BtnQuickVfSilent_Click(object sender, RoutedEventArgs e) => ApplyQuickLevel("VF Silent 950mV");
    private void BtnQuickVfSweetSpot_Click(object sender, RoutedEventArgs e) => ApplyQuickLevel("VF Sweet-Spot 1025mV");
    private void BtnQuickVfHighTier_Click(object sender, RoutedEventArgs e) => ApplyQuickLevel("VF High-Tier 1085mV");
    private void BtnQuickStock_Click(object sender, RoutedEventArgs e) => ApplyQuickLevel("Stock");
    private void BtnQuickSmartUv_Click(object sender, RoutedEventArgs e) => ApplyQuickLevel("Smart UV");
    private void BtnQuickLevel1_Click(object sender, RoutedEventArgs e) => ApplyQuickLevel("Level 1");
    private void BtnQuickLevel2_Click(object sender, RoutedEventArgs e) => ApplyQuickLevel("Level 2");
    private void BtnQuickLevel3_Click(object sender, RoutedEventArgs e) => ApplyQuickLevel("Level 3");

    private void BtnVram28_Click(object sender, RoutedEventArgs e) => SetQuickVramOffset(0);
    private void BtnVram32_Click(object sender, RoutedEventArgs e) => SetQuickVramOffset(2000);
    private void BtnVram33_Click(object sender, RoutedEventArgs e) => SetQuickVramOffset(2500);
    private void BtnVram34_Click(object sender, RoutedEventArgs e) => SetQuickVramOffset(3000);

    private void BtnPascalEco850_Click(object sender, RoutedEventArgs e) => ApplyQuickLevel("Pascal VF Ultra-Eco 850mV");
    private void BtnPascalSilent900_Click(object sender, RoutedEventArgs e) => ApplyQuickLevel("Pascal VF Silent 900mV");
    private void BtnPascalSweet950_Click(object sender, RoutedEventArgs e) => ApplyQuickLevel("Pascal VF Sweet-Spot 950mV");
    private void BtnPascalPeak1025_Click(object sender, RoutedEventArgs e) => ApplyQuickLevel("Pascal VF Peak 1025mV");
    private void BtnPascalMaxPower_Click(object sender, RoutedEventArgs e) => ApplyQuickLevel("Pascal Max Power");
    private void BtnPascalVram0_Click(object sender, RoutedEventArgs e) => SetQuickVramOffset(0);
    private void BtnPascalVram400_Click(object sender, RoutedEventArgs e) => SetQuickVramOffset(400);
    private void BtnPascalVram800_Click(object sender, RoutedEventArgs e) => SetQuickVramOffset(800);
    private void BtnPascalVram1200_Click(object sender, RoutedEventArgs e) => SetQuickVramOffset(1200);

    private void OnBenchUpdated(string _)
    {
        Dispatcher.BeginInvoke(RefreshBenchmarkLabels);
    }

    private void RefreshBenchmarkLabels()
    {
        if (_benchService == null) return;
        var a = _benchService.RunA;
        var b = _benchService.RunB;
        var cmp = _benchService.LatestComparison;

        LblBenchRunA.Text = a != null
            ? $"Run A ({a.ProfileName} · +{a.MemOffsetMhz} VRAM): {a.AvgFps:F1} FPS (1% {a.AvgOnePercentLowFps:F1}) · {a.AvgGpuClockMhz:F0}MHz · {a.AvgGpuPowerWatts:F0}W · {a.AvgGpuTempC:F0}°C"
            : "Run A: Not captured (press Alt+Shift+B in-game on baseline profile)";

        LblBenchRunB.Text = b != null
            ? $"Run B ({b.ProfileName} · +{b.MemOffsetMhz} VRAM): {b.AvgFps:F1} FPS (1% {b.AvgOnePercentLowFps:F1}) · {b.AvgGpuClockMhz:F0}MHz · {b.AvgGpuPowerWatts:F0}W · {b.AvgGpuTempC:F0}°C"
            : "Run B: Not captured (switch OC/UV profile, press Alt+Shift+B)";

        if (cmp != null)
        {
            LblBenchVerdict.Text = cmp.SummaryVerdict;
        }
        else if (_benchService.IsCapturing)
        {
            LblBenchVerdict.Text = _benchService.GetLiveProgressBanner(DateTimeOffset.UtcNow) ?? "Capturing...";
        }
        else
        {
            LblBenchVerdict.Text = "Tip: Detects silent VRAM ECC/EDC regression if higher memory clocks drop FPS.";
        }
    }

    private void BtnBenchRunA_Click(object sender, RoutedEventArgs e)
    {
        _benchService?.StartSlot("A", _draft.ActiveOcProfileName, (int)Math.Round(SliderMemOffset.Value), 15);
        RefreshBenchmarkLabels();
    }

    private void BtnBenchRunB_Click(object sender, RoutedEventArgs e)
    {
        _benchService?.StartSlot("B", _draft.ActiveOcProfileName, (int)Math.Round(SliderMemOffset.Value), 15);
        RefreshBenchmarkLabels();
    }

    private void BtnBenchClear_Click(object sender, RoutedEventArgs e)
    {
        _benchService?.Clear();
        RefreshBenchmarkLabels();
    }

    private void OcSlider_ValueChanged(object sender, EventArgs e)
    {
        if (_loading) return;
        UpdateOcLabels();
    }

    private void BtnRefreshOc_Click(object sender, RoutedEventArgs e)
    {
        RefreshOcState();
    }

    private void BtnOpenAutoTuneWeb_Click(object sender, RoutedEventArgs e)
    {
        _openAutoTuneWeb?.Invoke();
    }

    private void BtnSaveOcProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ComboOcProfile.SelectedItem is not string name) return;
        var existing = _draft.OcProfiles.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var updated = BuildProfileFromOcSliders(name);
        if (existing != null)
        {
            existing.CoreOffsetMhz = updated.CoreOffsetMhz;
            existing.MemOffsetMhz = updated.MemOffsetMhz;
            existing.PowerLimitPct = updated.PowerLimitPct;
            existing.UseMaxPower = updated.UseMaxPower;
            existing.ClockCeilingMhz = updated.ClockCeilingMhz;
            existing.ClockFloorMhz = updated.ClockFloorMhz;
            existing.AutoFan = updated.AutoFan;
            existing.ManualFanPct = updated.ManualFanPct;
        }
        _draft.ActiveOcProfileName = name;
        _applyAndSave(_draft.Clone());
        LblOcStatus.Text = $"Saved sliders to profile '{name}'. Click 'Apply OC Now' to activate.";
    }

    private void BtnApplyOc_Click(object sender, RoutedEventArgs e)
    {
        if (_ocService == null)
        {
            LblOcStatus.Text = "NVML Overclock service unavailable.";
            return;
        }

        string name = ComboOcProfile.SelectedItem as string ?? "Custom";
        var profile = BuildProfileFromOcSliders(name);
        var res = _ocService.ApplyProfile(profile);
        LblOcStatus.Text = res.Success ? $"Applied: {res.Message}" : $"Warning: {res.Message}";

        _draft.ActiveOcProfileName = name;
        _applyAndSave(_draft.Clone());
    }

    private void BtnResetOc_Click(object sender, RoutedEventArgs e)
    {
        if (_ocService == null) return;
        var res = _ocService.ResetToStock();
        _draft.ActiveOcProfileName = "Stock";
        ComboOcProfile.SelectedItem = "Stock";
        _applyAndSave(_draft.Clone());
        RefreshOcState();
        LblOcStatus.Text = res.Success ? $"Reset to Stock: {res.Message}" : $"Reset note: {res.Message}";
    }

    private void RefreshSensors()
    {
        var snap = _getSnapshot();
        var pinned = new HashSet<string>(_draft.PinnedSensorIds, StringComparer.OrdinalIgnoreCase);

        _allSensors = snap.ExtraSensors
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Select(s => new SensorRowItem
            {
                Id = s.Id,
                Source = s.Source,
                Group = s.Group,
                Name = s.Name,
                FormattedValue = s.FormattedValue,
                IsPinned = pinned.Contains(s.Id)
            })
            .OrderByDescending(r => r.IsPinned)
            .ThenBy(r => r.Source)
            .ThenBy(r => r.Group)
            .ThenBy(r => r.Name)
            .ToList();

        ApplySensorFilter();
    }

    private void ApplySensorFilter()
    {
        string q = TxtSensorFilter.Text?.Trim() ?? string.Empty;
        _visibleSensors.Clear();
        foreach (var item in _allSensors)
        {
            if (string.IsNullOrEmpty(q) ||
                item.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.Group.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.Source.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                _visibleSensors.Add(item);
            }
        }
    }

    private void AnyControlChanged(object sender, EventArgs e)
    {
        if (_loading) return;
        SyncDraftFromUi();
        _applyAndSave(_draft.Clone());
    }

    private void ChkStartWithWindows_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool wantEnabled = ChkStartWithWindows.IsChecked == true;
        var res = StartupManager.SetEnabled(wantEnabled);

        _loading = true;
        ChkStartWithWindows.IsChecked = res.IsEnabled;
        _loading = false;

        LblStartupStatus.Text = res.Message;
        LblStartupStatus.Visibility = Visibility.Visible;
        _applyAndSave(_draft.Clone());
    }

    private void HotkeyBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox tb) return;
        e.Handled = true;

        var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        if (key is System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl
            or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt
            or System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift
            or System.Windows.Input.Key.LWin or System.Windows.Input.Key.RWin)
        {
            return;
        }

        var parts = new List<string>(4);
        var mods = System.Windows.Input.Keyboard.Modifiers;
        if ((mods & System.Windows.Input.ModifierKeys.Control) != 0) parts.Add("Ctrl");
        if ((mods & System.Windows.Input.ModifierKeys.Alt) != 0) parts.Add("Alt");
        if ((mods & System.Windows.Input.ModifierKeys.Shift) != 0) parts.Add("Shift");
        parts.Add(key.ToString());

        tb.Text = string.Join("+", parts);
        SyncDraftFromUi();
        _applyAndSave(_draft.Clone());
    }

    private void TxtSensorFilter_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        ApplySensorFilter();
    }

    private void BtnRefreshSensors_Click(object sender, RoutedEventArgs e)
    {
        RefreshSensors();
    }

    private void SensorPin_Click(object sender, RoutedEventArgs e)
    {
        _draft.PinnedSensorIds = _allSensors
            .Where(s => s.IsPinned)
            .Select(s => s.Id)
            .ToList();
        _applyAndSave(_draft.Clone());
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        SyncDraftFromUi();
        _applyAndSave(_draft.Clone());
    }

    private void BtnPeekOverlay_Click(object sender, RoutedEventArgs e)
    {
        _togglePeek();
    }

    private void BtnRestartAdmin_Click(object sender, RoutedEventArgs e)
    {
        _restartElevated();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private static List<string> SplitCsv(string text)
    {
        return text
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static Dictionary<string, string> ParseKeyValueMap(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var idx = entry.IndexOf('=');
            if (idx <= 0 || idx >= entry.Length - 1) continue;
            var key = GameDetector.NormalizeProcessName(entry[..idx]);
            var val = entry[(idx + 1)..].Trim();
            if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(val))
            {
                map[key] = val;
            }
        }
        return map;
    }
}
