using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using PulseHUD.Core.Config;
using PulseHUD.Core.Models;

namespace PulseHUD.App.Services;

public sealed class TrayIconManager : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _peekItem;
    private readonly ToolStripMenuItem _gamesOnlyItem;
    private readonly ToolStripMenuItem _drawerItem;
    private readonly ToolStripMenuItem _dragItem;
    private readonly ToolStripMenuItem _barItem;
    private readonly ToolStripMenuItem _cornerItem;
    private readonly ToolStripMenuItem _graphItem;
    private readonly ToolStripMenuItem _ocMenu;
    private readonly ToolStripMenuItem _startupItem;
    private readonly ToolStripMenuItem _elevateItem;
    private readonly bool _isRtx50Series;

    public event Action? PeekClicked;
    public event Action<HudLayoutMode>? LayoutSelected;
    public event Action? DetailedDrawerClicked;
    public event Action? DragLockClicked;
    public event Action? GamesOnlyToggled;
    public event Action<string>? OcProfileSelected;
    public event Action<int>? VramOffsetSelected;
    public event Action? AutoTuneDashboardClicked;
    public event Action? BenchmarkClicked;
    public event Action? RecentSessionsClicked;
    public event Action? StartWithWindowsToggled;
    public event Action? SettingsClicked;
    public event Action? RestartElevatedClicked;
    public event Action? ExitClicked;

    public TrayIconManager(bool isElevated, string? gpuName = null)
    {
        _isRtx50Series = string.IsNullOrWhiteSpace(gpuName) || Core.Services.NvmlOverclockService.IsRtx50SeriesGpu(gpuName);
        var menu = new ContextMenuStrip();

        _peekItem = new ToolStripMenuItem("Peek Overlay on Desktop (Alt+Shift+H)", null, (_, _) => PeekClicked?.Invoke());
        _gamesOnlyItem = new ToolStripMenuItem("Auto-Hide Outside Games", null, (_, _) => GamesOnlyToggled?.Invoke()) { Checked = true };

        var layoutMenu = new ToolStripMenuItem("Layout (Alt+Shift+O)");
        _barItem = new ToolStripMenuItem("Minimal Horizontal Bar", null, (_, _) => LayoutSelected?.Invoke(HudLayoutMode.MinimalBar));
        _cornerItem = new ToolStripMenuItem("Compact Corner Block", null, (_, _) => LayoutSelected?.Invoke(HudLayoutMode.CornerBlock));
        _graphItem = new ToolStripMenuItem("Mini-Graph HUD", null, (_, _) => LayoutSelected?.Invoke(HudLayoutMode.GraphHud));
        layoutMenu.DropDownItems.AddRange(new ToolStripItem[] { _barItem, _cornerItem, _graphItem });

        _drawerItem = new ToolStripMenuItem("Detailed Inspector Drawer (Alt+Shift+D)", null, (_, _) => DetailedDrawerClicked?.Invoke());
        _dragItem = new ToolStripMenuItem("Unlock Drag / Reposition (Alt+Shift+L)", null, (_, _) => DragLockClicked?.Invoke());
        _ocMenu = new ToolStripMenuItem("Quick OC (GPU)");
        var autoTuneItem = new ToolStripMenuItem("Auto-Tune GPU Lab (Live Web Status)...", null, (_, _) => AutoTuneDashboardClicked?.Invoke());
        var benchItem = new ToolStripMenuItem("Run 15s A/B Benchmark (Alt+Shift+B)", null, (_, _) => BenchmarkClicked?.Invoke());
        var sessionsItem = new ToolStripMenuItem("Post-Game Session History...", null, (_, _) => RecentSessionsClicked?.Invoke());
        _startupItem = new ToolStripMenuItem("Start with Windows (Admin, No UAC)", null, (_, _) => StartWithWindowsToggled?.Invoke());

        var settingsItem = new ToolStripMenuItem("Settings & Sensor Browser...", null, (_, _) => SettingsClicked?.Invoke());
        _elevateItem = new ToolStripMenuItem("Restart as Admin (ETW + CPU Temps)", null, (_, _) => RestartElevatedClicked?.Invoke())
        {
            Visible = !isElevated
        };
        var exitItem = new ToolStripMenuItem("Exit PulseHUD", null, (_, _) => ExitClicked?.Invoke());

        menu.Items.AddRange(new ToolStripItem[]
        {
            _peekItem,
            _gamesOnlyItem,
            new ToolStripSeparator(),
            layoutMenu,
            _drawerItem,
            _dragItem,
            _ocMenu,
            autoTuneItem,
            benchItem,
            sessionsItem,
            new ToolStripSeparator(),
            _startupItem,
            settingsItem,
            _elevateItem,
            new ToolStripSeparator(),
            exitItem
        });

        _notifyIcon = new NotifyIcon
        {
            Icon = CreatePulseIcon(),
            Text = isElevated ? "PulseHUD (Admin · Games-Only Auto-Hide)" : "PulseHUD (Standard · Games-Only Auto-Hide)",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.DoubleClick += (_, _) => SettingsClicked?.Invoke();
    }

    public void UpdateState(OverlayConfig config, bool isPeek, bool isDrawerOpen, bool isDragUnlocked, bool isAutoStartEnabled = false)
    {
        _peekItem.Checked = isPeek;
        _gamesOnlyItem.Checked = config.GamesOnlyMode;
        _drawerItem.Checked = isDrawerOpen;
        _dragItem.Checked = isDragUnlocked;
        _startupItem.Checked = isAutoStartEnabled;
        _barItem.Checked = config.Layout == HudLayoutMode.MinimalBar;
        _cornerItem.Checked = config.Layout == HudLayoutMode.CornerBlock;
        _graphItem.Checked = config.Layout == HudLayoutMode.GraphHud;

        _ocMenu.DropDownItems.Clear();
        bool addedVfSeparator = false;
        bool hadVfProfiles = config.OcProfiles.Any(p => p.VfKneeVoltageMv > 0);
        foreach (var profile in config.OcProfiles)
        {
            if (hadVfProfiles && !addedVfSeparator && profile.VfKneeVoltageMv <= 0 &&
                !profile.Name.Equals("Stock", StringComparison.OrdinalIgnoreCase))
            {
                _ocMenu.DropDownItems.Add(new ToolStripSeparator());
                addedVfSeparator = true;
            }

            string name = profile.Name;
            string pwrText = profile.UseMaxPower ? "MAX W" : $"{profile.PowerLimitPct}%W";
            string vramText = _isRtx50Series
                ? $"{28 + (profile.MemOffsetMhz * 2) / 1000}G VRAM"
                : $"{profile.MemOffsetMhz:+#;-#;0} VRAM";
            string label;
            if (profile.VfKneeVoltageMv > 0 && profile.VfTaperHighShiftMhz > 0)
            {
                label = $"{profile.Name} (Taper >{profile.VfKneeVoltageMv}mV · {profile.CoreOffsetMhz:+#;-#;0}->{profile.VfTaperHighShiftMhz:+#;-#;0} · {vramText} · {pwrText})";
            }
            else if (profile.VfKneeVoltageMv > 0)
            {
                label = $"{profile.Name} ({profile.VfKneeVoltageMv}mV Flat · {profile.CoreOffsetMhz:+#;-#;0} · {vramText} · {pwrText})";
            }
            else
            {
                string capText = profile.ClockCeilingMhz > 0 ? $" · Cap {profile.ClockCeilingMhz}" : "";
                label = $"{profile.Name} ({profile.CoreOffsetMhz:+#;-#;0} Core{capText} · {vramText} · {pwrText})";
            }

            var item = new ToolStripMenuItem(label, null, (_, _) => OcProfileSelected?.Invoke(name))
            {
                Checked = string.Equals(config.ActiveOcProfileName, name, StringComparison.OrdinalIgnoreCase)
            };
            _ocMenu.DropDownItems.Add(item);
        }

        _ocMenu.DropDownItems.Add(new ToolStripSeparator());
        var vramMenu = new ToolStripMenuItem("VRAM Clock Selector");
        var activeProf = config.OcProfiles.FirstOrDefault(p => p.Name.Equals(config.ActiveOcProfileName, StringComparison.OrdinalIgnoreCase));
        int currentMem = activeProf?.MemOffsetMhz ?? 0;
        var vramChoices = _isRtx50Series
            ? new[] { ("28 Gbps (+0 MHz)", 0), ("32 Gbps (+2000 MHz)", 2000), ("33 Gbps (+2500 MHz)", 2500), ("34 Gbps (+3000 MHz)", 3000) }
            : new[] { ("Stock (+0 MHz)", 0), ("+400 NVML (+200 AB)", 400), ("+800 NVML (+400 AB · Daily Safe)", 800), ("+1200 NVML (+600 AB · Bench)", 1200) };
        foreach (var (gbpsLabel, offsetMhz) in vramChoices)
        {
            int mhz = offsetMhz;
            var vItem = new ToolStripMenuItem(gbpsLabel, null, (_, _) => VramOffsetSelected?.Invoke(mhz))
            {
                Checked = currentMem == mhz
            };
            vramMenu.DropDownItems.Add(vItem);
        }
        _ocMenu.DropDownItems.Add(vramMenu);
    }

    private static Icon CreatePulseIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgBrush = new SolidBrush(Color.FromArgb(245, 11, 15, 23));
            using var borderPen = new Pen(Color.FromArgb(255, 56, 189, 248), 2f);
            g.FillEllipse(bgBrush, 2, 2, 28, 28);
            g.DrawEllipse(borderPen, 2, 2, 28, 28);

            // Crisp pulse waveform
            using var pulsePen = new Pen(Color.FromArgb(255, 52, 211, 153), 2.4f)
            {
                LineJoin = LineJoin.Round,
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            var pts = new[]
            {
                new PointF(6, 17),
                new PointF(11, 17),
                new PointF(14, 9),
                new PointF(18, 23),
                new PointF(21, 15),
                new PointF(26, 15)
            };
            g.DrawLines(pulsePen, pts);
        }

        IntPtr hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
    }
}
