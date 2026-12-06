using System.Windows;
using Microsoft.Win32;
using PulseHUD.Core.Models;
using PulseHUD.Core.Services;
using MediaColor = System.Windows.Media.Color;

namespace PulseHUD.App.Views;

public partial class SessionSummaryWindow : Window
{
    private readonly List<GameSessionSummary> _sessions;
    private readonly Action<bool> _onAutoPopupChanged;
    private GameSessionSummary? _current;
    private double _zoomFactor = 1.0;
    private bool _loading = true;

    public SessionSummaryWindow(
        List<GameSessionSummary> sessions,
        GameSessionSummary? initialSelection,
        bool autoPopupEnabled,
        Action<bool> onAutoPopupChanged)
    {
        InitializeComponent();
        _sessions = sessions;
        _onAutoPopupChanged = onAutoPopupChanged;

        ChartFps.Configure("FRAME RATE & 1% LOW (Red dots = stutters)", "", "FPS", MediaColor.FromRgb(52, 211, 153), "1% Low", MediaColor.FromRgb(56, 189, 248), minFloor: 0, minCeiling: 60);
        ChartPower.Configure("POWER DRAW", "W", "GPU W", MediaColor.FromRgb(251, 191, 36), "CPU W", MediaColor.FromRgb(167, 139, 250), minFloor: 0, minCeiling: 200);
        ChartTemps.Configure("TEMPERATURES", "°C", "GPU °C", MediaColor.FromRgb(248, 113, 113), "CPU °C", MediaColor.FromRgb(56, 189, 248), minFloor: 20, minCeiling: 85);

        ChartFps.HoverIndexChanged += SyncHoverAcrossCharts;
        ChartPower.HoverIndexChanged += SyncHoverAcrossCharts;
        ChartTemps.HoverIndexChanged += SyncHoverAcrossCharts;

        SizeChanged += (_, _) => UpdateChartZoomWidth();

        ChkAutoPopup.IsChecked = autoPopupEnabled;
        ComboSessions.ItemsSource = _sessions;
        ComboSessions.DisplayMemberPath = nameof(GameSessionSummary.DisplayTitle);

        if (initialSelection != null && _sessions.Contains(initialSelection))
        {
            ComboSessions.SelectedItem = initialSelection;
            LoadSession(initialSelection);
        }
        else if (_sessions.Count > 0)
        {
            ComboSessions.SelectedIndex = 0;
            LoadSession(_sessions[0]);
        }

        _loading = false;
    }

    private void LoadSession(GameSessionSummary s)
    {
        _current = s;
        TxtGameTitle.Text = s.GameName;
        TxtOcProfile.Text = s.OcProfileName;
        TxtSessionMeta.Text = $"{s.StartedAt.LocalDateTime:ddd MMM d, HH:mm} – {s.EndedAt.LocalDateTime:HH:mm} · Duration {s.FormattedDuration} · {s.Timeline.Count} samples";

        KpiAvgFps.Text = s.AvgFps > 0 ? $"{s.AvgFps:F0}" : "---";
        KpiLows.Text = s.AvgFps > 0 ? $"1%: {s.OnePercentLowFps:F0} · 0.1%: {s.PointOnePercentLowFps:F0}" : "No FPS data";

        KpiPower.Text = $"{s.AvgGpuPowerWatts:F0} W";
        KpiPowerSub.Text = $"Peak {s.PeakGpuPowerWatts:F0}W · {s.TotalEnergyWh:F1} Wh";

        KpiTemps.Text = $"{s.PeakGpuTempC:F0}°C";
        KpiTempsSub.Text = s.PeakCpuTempC > 0
            ? $"Avg {s.AvgGpuTempC:F0}°C · CPU {s.PeakCpuTempC:F0}°C"
            : $"Avg {s.AvgGpuTempC:F0}°C · CPU N/A";

        KpiBottleneck.Text = s.GpuBoundPct >= s.CpuBoundPct
            ? $"GPU {s.GpuBoundPct:F0}%"
            : $"CPU {s.CpuBoundPct:F0}%";
        KpiBottleneckSub.Text = $"GPU {s.GpuBoundPct:F0}% · CPU {s.CpuBoundPct:F0}% · Cap {s.FpsCappedPct:F0}%";

        KpiClock.Text = $"{s.AvgGpuClockMhz:F0} MHz";
        KpiVram.Text = $"Peak VRAM {s.PeakVramGb:F1} GB";

        KpiStutters.Text = s.StutterCount.ToString();
        KpiFpsRange.Text = s.AvgFps > 0 ? $"Min {s.MinFps:F0} · Max {s.MaxFps:F0}" : "--";

        var ts = s.Timeline.Select(p => p.ElapsedSeconds).ToArray();
        ChartFps.SetData(ts, s.Timeline.Select(p => p.Fps).ToArray(), s.Timeline.Select(p => p.OnePercentLowFps).ToArray(), s.Timeline.Select(p => p.IsStutter).ToArray());
        ChartPower.SetData(ts, s.Timeline.Select(p => p.GpuPowerWatts).ToArray(), s.Timeline.Select(p => p.CpuPowerWatts).ToArray());
        ChartTemps.SetData(ts, s.Timeline.Select(p => p.GpuTempC).ToArray(), s.Timeline.Select(p => p.CpuTempC).ToArray());

        UpdateChartZoomWidth();
        TxtScrubReadout.Text = "Hover over any timeline chart below to inspect timestamped FPS, Power Draw, and Temperatures.";
    }

    private void SyncHoverAcrossCharts(int index)
    {
        ChartFps.SetHoveredIndex(index);
        ChartPower.SetHoveredIndex(index);
        ChartTemps.SetHoveredIndex(index);

        if (_current == null || index < 0 || index >= _current.Timeline.Count)
        {
            TxtScrubReadout.Text = "Hover over any timeline chart below to inspect timestamped FPS, Power Draw, and Temperatures.";
            return;
        }

        var pt = _current.Timeline[index];
        var ts = TimeSpan.FromSeconds(Math.Max(0, pt.ElapsedSeconds));
        string timeStr = ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}" : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
        string cpuStr = pt.CpuTempC > 0 ? $" · CPU {pt.CpuTempC:F0}°C/{pt.CpuPowerWatts:F0}W" : "";
        string bnStr = pt.Bottleneck != BottleneckKind.None ? $" · {pt.Bottleneck}" : "";
        TxtScrubReadout.Text = $"[{timeStr}]  {pt.Fps:F0} FPS (1% {pt.OnePercentLowFps:F0}) · GPU {pt.GpuPowerWatts:F0}W {pt.GpuTempC:F0}°C {pt.GpuClockMhz}MHz{cpuStr}{bnStr}";
    }

    private void UpdateChartZoomWidth()
    {
        double baseWidth = Math.Max(680, ChartsScrollViewer.ViewportWidth > 40 ? ChartsScrollViewer.ViewportWidth - 8 : ActualWidth - 48);
        ChartsStack.Width = baseWidth * _zoomFactor;
    }

    private void ComboSessions_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (ComboSessions.SelectedItem is GameSessionSummary selected)
        {
            LoadSession(selected);
        }
    }

    private void BtnZoom1x_Click(object sender, RoutedEventArgs e) { _zoomFactor = 1.0; UpdateChartZoomWidth(); }
    private void BtnZoom2x_Click(object sender, RoutedEventArgs e) { _zoomFactor = 2.0; UpdateChartZoomWidth(); }
    private void BtnZoom4x_Click(object sender, RoutedEventArgs e) { _zoomFactor = 4.0; UpdateChartZoomWidth(); }

    private void BtnExportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export Session Telemetry CSV",
            FileName = $"{_current.SessionId}.csv",
            Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            SessionRecorder.ExportToCsv(_current, dlg.FileName);
            TxtScrubReadout.Text = $"Exported CSV to {dlg.FileName}";
        }
    }

    private void ChkAutoPopup_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _onAutoPopupChanged(ChkAutoPopup.IsChecked == true);
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
