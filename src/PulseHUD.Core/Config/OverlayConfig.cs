using PulseHUD.Core.Models;

namespace PulseHUD.Core.Config;

public sealed class AlertThresholds
{
    public double GpuTempWarnC { get; set; } = 78.0;
    public double GpuTempCriticalC { get; set; } = 85.0;
    public double CpuTempWarnC { get; set; } = 85.0;
    public double CpuTempCriticalC { get; set; } = 95.0;
    public double VramWarnPct { get; set; } = 85.0;
    public double VramCriticalPct { get; set; } = 95.0;
    public double FrameTimeSpikeMultiplier { get; set; } = 2.2;
}

public sealed class GpuOcProfile
{
    public string Name { get; set; } = "Stock";
    public int CoreOffsetMhz { get; set; } = 0;
    /// <summary>
    /// Memory clock offset in MSI Afterburner MHz units (e.g. +2000 MHz = +4 Gbps on RTX 5090 GDDR7: 28 -> 32 Gbps).
    /// </summary>
    public int MemOffsetMhz { get; set; } = 0;
    public int PowerLimitPct { get; set; } = 100;
    public bool UseMaxPower { get; set; } = false;
    /// <summary>
    /// Optional flat-top frequency ceiling in MHz via nvmlDeviceSetGpuLockedClocks(ClockFloorMhz, ClockCeilingMhz).
    /// 0 = uncapped (resets clock locks).
    /// </summary>
    public int ClockCeilingMhz { get; set; } = 0;
    public int ClockFloorMhz { get; set; } = 210;
    /// <summary>
    /// Optional NvAPI per-point V/F flat-top knee voltage in mV (e.g. 950, 1025, 1085).
    /// When &gt; 0, PulseHUD applies a native nvapi64.dll (0x0733E009) per-point V/F curve
    /// (all points &lt;= VfKneeVoltageMv receive +CoreOffsetMhz, higher voltages flattened to knee target).
    /// </summary>
    public int VfKneeVoltageMv { get; set; } = 0;
    /// <summary>
    /// Optional high-voltage taper endpoint shift in MHz (e.g. 270 for a +345 -> +270 MHz Taper-OC above VfKneeVoltageMv).
    /// When VfKneeVoltageMv &gt; 0 and VfTaperHighShiftMhz &gt; 0, PulseHUD applies a smooth linear taper instead of a flat top.
    /// </summary>
    public int VfTaperHighShiftMhz { get; set; } = 0;
    public bool AutoFan { get; set; } = true;
    public int ManualFanPct { get; set; } = 50;
}

public sealed class HotkeyBindings
{
    public string ToggleVisibility { get; set; } = "Alt+Shift+H";
    public string CycleLayout { get; set; } = "Alt+Shift+O";
    public string ToggleDetailedDrawer { get; set; } = "Alt+Shift+D";
    public string ToggleDragLock { get; set; } = "Alt+Shift+L";
    public string RunAbBenchmark { get; set; } = "Alt+Shift+B";
}

public sealed class OverlayConfig
{
    public HudLayoutMode Layout { get; set; } = HudLayoutMode.MinimalBar;
    public AnchorCorner Anchor { get; set; } = AnchorCorner.TopLeft;
    public double CustomLeft { get; set; } = 16;
    public double CustomTop { get; set; } = 16;
    public double EdgeMargin { get; set; } = 14;
    public double Opacity { get; set; } = 0.88;
    public double Scale { get; set; } = 1.0;
    public string ThemeName { get; set; } = "Obsidian";

    /// <summary>
    /// When true (default), auto-hides the overlay on Desktop, Chrome, Discord, IDEs, etc.,
    /// and automatically shows it only when an active game is in the foreground.
    /// </summary>
    public bool GamesOnlyMode { get; set; } = true;

    public int SensorRefreshMs { get; set; } = 1000;
    public int FrameUiRefreshMs { get; set; } = 100;

    public bool ShowInlineSparkline { get; set; } = true;
    public bool ShowPerCoreStrip { get; set; } = true;
    public bool ShowOnePercentLows { get; set; } = true;
    public bool ShowBottleneckIndicator { get; set; } = true;
    public bool ShowPowerDraw { get; set; } = true;
    public bool ShowClocks { get; set; } = true;
    public bool ShowVram { get; set; } = true;

    public List<string> PinnedSensorIds { get; set; } = new();

    public List<string> NonGameProcessExclusions { get; set; } = new()
    {
        "explorer",
        "dwm",
        "shellexperiencehost",
        "searchhost",
        "startmenuexperiencehost",
        "applicationframehost",
        "lockapp",
        "textinputhost",
        "chrome",
        "msedge",
        "firefox",
        "brave",
        "opera",
        "vivaldi",
        "arc",
        "discord",
        "slack",
        "teams",
        "ms-teams",
        "telegram",
        "spotify",
        "code",
        "devenv",
        "rider64",
        "cursor",
        "antigravity",
        "windowsterminal",
        "powershell",
        "pwsh",
        "cmd",
        "notepad",
        "obs64",
        "taskmgr",
        "hwinfo64",
        "pulsehud",
        "pulsehud.app",
        "pulsehud.stressworker",
        "steamwebhelper",
        "epicgameslauncher",
        "battle.net",
        "riotclientux",
        "nvidia overlay",
        "nvidia app"
    };

    public List<string> AlwaysGameProcessInclusions { get; set; } = new();

    public AlertThresholds Thresholds { get; set; } = new();
    public HotkeyBindings Hotkeys { get; set; } = new();

    public string ActiveOcProfileName { get; set; } = "Stock";
    public bool ApplyOcOnStartup { get; set; } = false;
    public bool ShowOcBadgeInHud { get; set; } = true;
    public bool ShowPostGameSummaryPopup { get; set; } = true;
    public int MinSessionSummarySeconds { get; set; } = 30;

    // Smart OC Automation & Safety Guardrails
    public bool PerGameOcEnabled { get; set; } = false;
    public bool AutoResetStockOnDesktop { get; set; } = true;
    public string DefaultGameOcProfile { get; set; } = "Level 1";
    public Dictionary<string, string> PerGameOcProfiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool ThermalWatchdogEnabled { get; set; } = true;
    public double ThermalStepdownGpuTempC { get; set; } = 83.0;
    public double ThermalStepdownVramTempC { get; set; } = 96.0;

    public List<GpuOcProfile> OcProfiles { get; set; } = CreateDefaultOcProfiles();

    public static List<GpuOcProfile> CreateDefaultOcProfiles() => new()
    {
        new GpuOcProfile { Name = "Stock",                CoreOffsetMhz = 0,   MemOffsetMhz = 0,    PowerLimitPct = 100, UseMaxPower = false, ClockCeilingMhz = 0,    VfKneeVoltageMv = 0,    VfTaperHighShiftMhz = 0,   AutoFan = true, ManualFanPct = 50 },
        new GpuOcProfile { Name = "VF Ultra-Eco 875mV",   CoreOffsetMhz = 900, MemOffsetMhz = 3000, PowerLimitPct = 104, UseMaxPower = true,  ClockCeilingMhz = 0,    VfKneeVoltageMv = 875,  VfTaperHighShiftMhz = 0,   AutoFan = true, ManualFanPct = 50 },
        new GpuOcProfile { Name = "VF Silent 900mV",      CoreOffsetMhz = 900, MemOffsetMhz = 3000, PowerLimitPct = 104, UseMaxPower = true,  ClockCeilingMhz = 0,    VfKneeVoltageMv = 900,  VfTaperHighShiftMhz = 0,   AutoFan = true, ManualFanPct = 55 },
        new GpuOcProfile { Name = "VF Sweet-Spot 1025mV", CoreOffsetMhz = 315, MemOffsetMhz = 3000, PowerLimitPct = 104, UseMaxPower = true,  ClockCeilingMhz = 0,    VfKneeVoltageMv = 1025, VfTaperHighShiftMhz = 0,   AutoFan = true, ManualFanPct = 60 },
        new GpuOcProfile { Name = "VF High-Tier 1085mV",  CoreOffsetMhz = 315, MemOffsetMhz = 3000, PowerLimitPct = 104, UseMaxPower = true,  ClockCeilingMhz = 0,    VfKneeVoltageMv = 1085, VfTaperHighShiftMhz = 0,   AutoFan = true, ManualFanPct = 65 },
        new GpuOcProfile { Name = "VF Taper Peak",        CoreOffsetMhz = 390, MemOffsetMhz = 3000, PowerLimitPct = 104, UseMaxPower = true,  ClockCeilingMhz = 0,    VfKneeVoltageMv = 975,  VfTaperHighShiftMhz = 240, AutoFan = true, ManualFanPct = 65 },
        new GpuOcProfile { Name = "Smart UV",             CoreOffsetMhz = 250, MemOffsetMhz = 3000, PowerLimitPct = 104, UseMaxPower = true,  ClockCeilingMhz = 2850, VfKneeVoltageMv = 0,    VfTaperHighShiftMhz = 0,   AutoFan = true, ManualFanPct = 55 },
        new GpuOcProfile { Name = "Level 1",              CoreOffsetMhz = 100, MemOffsetMhz = 3000, PowerLimitPct = 104, UseMaxPower = true,  ClockCeilingMhz = 0,    VfKneeVoltageMv = 0,    VfTaperHighShiftMhz = 0,   AutoFan = true, ManualFanPct = 60 },
        new GpuOcProfile { Name = "Level 2",              CoreOffsetMhz = 200, MemOffsetMhz = 3000, PowerLimitPct = 104, UseMaxPower = true,  ClockCeilingMhz = 0,    VfKneeVoltageMv = 0,    VfTaperHighShiftMhz = 0,   AutoFan = true, ManualFanPct = 65 },
        new GpuOcProfile { Name = "Level 3",              CoreOffsetMhz = 250, MemOffsetMhz = 3000, PowerLimitPct = 104, UseMaxPower = true,  ClockCeilingMhz = 0,    VfKneeVoltageMv = 0,    VfTaperHighShiftMhz = 0,   AutoFan = true, ManualFanPct = 70 }
    };

    public static List<GpuOcProfile> CreateDefaultOcProfilesForGpu(string? gpuName)
    {
        if (string.IsNullOrWhiteSpace(gpuName) || Services.NvmlOverclockService.IsRtx50SeriesGpu(gpuName))
        {
            return CreateDefaultOcProfiles();
        }

        if (Services.NvmlOverclockService.IsPascalGpu(gpuName))
        {
            return new()
            {
                new GpuOcProfile { Name = "Stock",                       CoreOffsetMhz = 0,   MemOffsetMhz = 0,   PowerLimitPct = 100, UseMaxPower = false, ClockCeilingMhz = 0, VfKneeVoltageMv = 0,    VfTaperHighShiftMhz = 0, AutoFan = true, ManualFanPct = 50 },
                new GpuOcProfile { Name = "Pascal VF Ultra-Eco 850mV",   CoreOffsetMhz = 165, MemOffsetMhz = 800, PowerLimitPct = 120, UseMaxPower = true,  ClockCeilingMhz = 0, VfKneeVoltageMv = 850,  VfTaperHighShiftMhz = 0, AutoFan = true, ManualFanPct = 45 },
                new GpuOcProfile { Name = "Pascal VF Silent 900mV",      CoreOffsetMhz = 114, MemOffsetMhz = 800, PowerLimitPct = 120, UseMaxPower = true,  ClockCeilingMhz = 0, VfKneeVoltageMv = 900,  VfTaperHighShiftMhz = 0, AutoFan = true, ManualFanPct = 50 },
                new GpuOcProfile { Name = "Pascal VF Sweet-Spot 950mV",  CoreOffsetMhz = 89,  MemOffsetMhz = 800, PowerLimitPct = 120, UseMaxPower = true,  ClockCeilingMhz = 0, VfKneeVoltageMv = 950,  VfTaperHighShiftMhz = 0, AutoFan = true, ManualFanPct = 55 },
                new GpuOcProfile { Name = "Pascal VF Peak 1025mV",       CoreOffsetMhz = 63,  MemOffsetMhz = 800, PowerLimitPct = 120, UseMaxPower = true,  ClockCeilingMhz = 0, VfKneeVoltageMv = 1025, VfTaperHighShiftMhz = 0, AutoFan = true, ManualFanPct = 65 },
                new GpuOcProfile { Name = "Pascal Max Power",            CoreOffsetMhz = 0,   MemOffsetMhz = 0,   PowerLimitPct = 120, UseMaxPower = true,  ClockCeilingMhz = 0, VfKneeVoltageMv = 0,    VfTaperHighShiftMhz = 0, AutoFan = true, ManualFanPct = 55 }
            };
        }

        return new()
        {
            new GpuOcProfile { Name = "Stock",     CoreOffsetMhz = 0, MemOffsetMhz = 0, PowerLimitPct = 100, UseMaxPower = false, ClockCeilingMhz = 0, VfKneeVoltageMv = 0, VfTaperHighShiftMhz = 0, AutoFan = true, ManualFanPct = 50 },
            new GpuOcProfile { Name = "Max Power", CoreOffsetMhz = 0, MemOffsetMhz = 0, PowerLimitPct = 110, UseMaxPower = true,  ClockCeilingMhz = 0, VfKneeVoltageMv = 0, VfTaperHighShiftMhz = 0, AutoFan = true, ManualFanPct = 60 }
        };
    }

    public OverlayConfig Clone()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(this);
        return System.Text.Json.JsonSerializer.Deserialize<OverlayConfig>(json) ?? new OverlayConfig();
    }
}
