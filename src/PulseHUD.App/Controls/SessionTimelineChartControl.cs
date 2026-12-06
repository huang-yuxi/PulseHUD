using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MediaColor = System.Windows.Media.Color;
using MediaPen = System.Windows.Media.Pen;
using MediaPoint = System.Windows.Point;
using MediaBrush = System.Windows.Media.Brush;

namespace PulseHUD.App.Controls;

/// <summary>
/// Interactive, scroll-friendly dual-series timeline chart with synchronized hover crosshair
/// and stutter markers for Post-Game Session Summaries.
/// </summary>
public sealed class SessionTimelineChartControl : FrameworkElement
{
    private double[] _timestamps = Array.Empty<double>();
    private float[] _primary = Array.Empty<float>();
    private float[] _secondary = Array.Empty<float>();
    private bool[] _stutters = Array.Empty<bool>();

    private string _title = string.Empty;
    private string _unit = string.Empty;
    private string _primaryName = string.Empty;
    private string _secondaryName = string.Empty;
    private double _minFloor;
    private double _minCeiling = 100;
    private int _hoveredIndex = -1;

    private MediaPen _primaryPen;
    private MediaBrush _primaryFill;
    private MediaPen _secondaryPen;
    private readonly MediaBrush _bgBrush;
    private readonly MediaPen _gridPen;
    private readonly MediaPen _crosshairPen;
    private readonly MediaBrush _stutterBrush;
    private readonly MediaBrush _labelBrush;
    private readonly MediaBrush _titleBrush;
    private readonly Typeface _monoTypeface;
    private readonly Typeface _uiTypeface;

    public event Action<int>? HoverIndexChanged;

    public SessionTimelineChartControl()
    {
        SnapsToDevicePixels = true;
        ClipToBounds = true;

        _bgBrush = Freeze(MediaColor.FromRgb(13, 19, 29));
        _gridPen = CreatePen(MediaColor.FromArgb(28, 148, 163, 184), 0.75);
        _crosshairPen = CreatePen(MediaColor.FromArgb(170, 248, 250, 252), 1.0, dashed: true);
        _stutterBrush = Freeze(MediaColor.FromRgb(248, 113, 113));
        _labelBrush = Freeze(MediaColor.FromRgb(148, 163, 184));
        _titleBrush = Freeze(MediaColor.FromRgb(226, 232, 240));
        _primaryPen = CreatePen(MediaColor.FromRgb(52, 211, 153), 1.6);
        _primaryFill = CreateFill(MediaColor.FromArgb(42, 52, 211, 153));
        _secondaryPen = CreatePen(MediaColor.FromRgb(56, 189, 248), 1.3);

        _monoTypeface = new Typeface(new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _uiTypeface = new Typeface(new System.Windows.Media.FontFamily("Segoe UI Variable, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        MouseMove += OnMouseMove;
        MouseLeave += (_, _) => HoverIndexChanged?.Invoke(-1);
    }

    public void Configure(
        string title,
        string unit,
        string primaryName,
        MediaColor primaryColor,
        string? secondaryName = null,
        MediaColor? secondaryColor = null,
        double minFloor = 0,
        double minCeiling = 100)
    {
        _title = title;
        _unit = unit;
        _primaryName = primaryName;
        _secondaryName = secondaryName ?? string.Empty;
        _minFloor = minFloor;
        _minCeiling = minCeiling;

        _primaryPen = CreatePen(primaryColor, 1.7);
        _primaryFill = CreateFill(MediaColor.FromArgb(44, primaryColor.R, primaryColor.G, primaryColor.B));
        if (secondaryColor.HasValue)
        {
            _secondaryPen = CreatePen(secondaryColor.Value, 1.3);
        }
        InvalidateVisual();
    }

    public void SetData(double[] timestampsSec, float[] primary, float[]? secondary = null, bool[]? stutters = null)
    {
        _timestamps = timestampsSec;
        _primary = primary;
        _secondary = secondary ?? Array.Empty<float>();
        _stutters = stutters ?? Array.Empty<bool>();
        _hoveredIndex = -1;
        InvalidateVisual();
    }

    public void SetHoveredIndex(int index)
    {
        if (_hoveredIndex == index) return;
        _hoveredIndex = index;
        InvalidateVisual();
    }

    private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_primary.Length < 2) return;
        const double padL = 46, padR = 14;
        double plotW = ActualWidth - padL - padR;
        if (plotW <= 10) return;

        double x = e.GetPosition(this).X - padL;
        double ratio = Math.Clamp(x / plotW, 0.0, 1.0);
        int idx = (int)Math.Round(ratio * (_primary.Length - 1));
        HoverIndexChanged?.Invoke(idx);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 60 || h <= 40) return;

        dc.DrawRoundedRectangle(_bgBrush, null, new Rect(0, 0, w, h), 6, 6);

        const double padL = 46, padR = 14, padT = 22, padB = 20;
        double plotW = w - padL - padR;
        double plotH = h - padT - padB;
        if (plotW <= 10 || plotH <= 10) return;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Title + legend
        var titleFt = new FormattedText(_title, CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, _uiTypeface, 11, _titleBrush, dpi);
        dc.DrawText(titleFt, new MediaPoint(10, 4));

        string legendText = string.IsNullOrEmpty(_secondaryName)
            ? $"━ {_primaryName}"
            : $"━ {_primaryName}    ━ {_secondaryName}";
        var legFt = new FormattedText(legendText, CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, _monoTypeface, 9.5, _labelBrush, dpi);
        dc.DrawText(legFt, new MediaPoint(w - legFt.Width - 10, 5));

        if (_primary.Length < 2)
        {
            var emptyFt = new FormattedText("Not enough samples", CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, _monoTypeface, 10, _labelBrush, dpi);
            dc.DrawText(emptyFt, new MediaPoint(padL + plotW / 2 - emptyFt.Width / 2, padT + plotH / 2 - emptyFt.Height / 2));
            return;
        }

        double maxVal = _minCeiling;
        for (int i = 0; i < _primary.Length; i++) if (_primary[i] > maxVal) maxVal = _primary[i];
        for (int i = 0; i < _secondary.Length; i++) if (_secondary[i] > maxVal) maxVal = _secondary[i];
        maxVal *= 1.08;
        if (maxVal <= _minFloor + 1) maxVal = _minFloor + 10;

        double MapY(double v) => padT + (1.0 - Math.Clamp((v - _minFloor) / (maxVal - _minFloor), 0, 1)) * plotH;
        double stepX = plotW / (_primary.Length - 1);

        // Horizontal Y grid lines (0%, 50%, 100%)
        for (int g = 0; g <= 2; g++)
        {
            double val = _minFloor + (maxVal - _minFloor) * (g / 2.0);
            double y = MapY(val);
            dc.DrawLine(_gridPen, new MediaPoint(padL, y), new MediaPoint(padL + plotW, y));
            var yFt = new FormattedText($"{val:F0}{_unit}", CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, _monoTypeface, 9, _labelBrush, dpi);
            dc.DrawText(yFt, new MediaPoint(4, y - yFt.Height / 2));
        }

        // X axis time ticks
        int tickCount = Math.Clamp((int)(plotW / 90), 3, 12);
        for (int t = 0; t <= tickCount; t++)
        {
            double frac = t / (double)tickCount;
            int idx = (int)Math.Round(frac * (_timestamps.Length - 1));
            double x = padL + idx * stepX;
            dc.DrawLine(_gridPen, new MediaPoint(x, padT), new MediaPoint(x, padT + plotH));
            var ts = TimeSpan.FromSeconds(Math.Max(0, _timestamps[idx]));
            string tLabel = ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}" : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
            var xFt = new FormattedText(tLabel, CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, _monoTypeface, 9, _labelBrush, dpi);
            dc.DrawText(xFt, new MediaPoint(Math.Clamp(x - xFt.Width / 2, padL, w - xFt.Width - 2), padT + plotH + 3));
        }

        // Primary series + gradient fill
        var pLine = new StreamGeometry();
        var pFill = new StreamGeometry();
        using (var lctx = pLine.Open())
        using (var fctx = pFill.Open())
        {
            var p0 = new MediaPoint(padL, MapY(_primary[0]));
            lctx.BeginFigure(p0, false, false);
            fctx.BeginFigure(new MediaPoint(padL, padT + plotH), true, true);
            fctx.LineTo(p0, false, false);

            for (int i = 1; i < _primary.Length; i++)
            {
                var pt = new MediaPoint(padL + i * stepX, MapY(_primary[i]));
                lctx.LineTo(pt, true, true);
                fctx.LineTo(pt, false, false);
            }
            fctx.LineTo(new MediaPoint(padL + plotW, padT + plotH), false, false);
        }
        pLine.Freeze();
        pFill.Freeze();
        dc.DrawGeometry(_primaryFill, null, pFill);
        dc.DrawGeometry(null, _primaryPen, pLine);

        // Optional secondary series
        if (_secondary.Length == _primary.Length && _secondary.Any(v => v > 0.1f))
        {
            var sLine = new StreamGeometry();
            using (var sctx = sLine.Open())
            {
                sctx.BeginFigure(new MediaPoint(padL, MapY(_secondary[0])), false, false);
                for (int i = 1; i < _secondary.Length; i++)
                {
                    sctx.LineTo(new MediaPoint(padL + i * stepX, MapY(_secondary[i])), true, true);
                }
            }
            sLine.Freeze();
            dc.DrawGeometry(null, _secondaryPen, sLine);
        }

        // Optional stutter dots
        if (_stutters.Length == _primary.Length)
        {
            for (int i = 0; i < _stutters.Length; i++)
            {
                if (_stutters[i])
                {
                    dc.DrawEllipse(_stutterBrush, null, new MediaPoint(padL + i * stepX, MapY(_primary[i])), 2.6, 2.6);
                }
            }
        }

        // Synchronized hover crosshair
        if (_hoveredIndex >= 0 && _hoveredIndex < _primary.Length)
        {
            double cx = padL + _hoveredIndex * stepX;
            dc.DrawLine(_crosshairPen, new MediaPoint(cx, padT), new MediaPoint(cx, padT + plotH));
            dc.DrawEllipse(_primaryPen.Brush, null, new MediaPoint(cx, MapY(_primary[_hoveredIndex])), 3.6, 3.6);
            if (_secondary.Length == _primary.Length && _secondary[_hoveredIndex] > 0.1f)
            {
                dc.DrawEllipse(_secondaryPen.Brush, null, new MediaPoint(cx, MapY(_secondary[_hoveredIndex])), 3.2, 3.2);
            }
        }
    }

    private static MediaBrush Freeze(MediaColor c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static MediaPen CreatePen(MediaColor c, double thickness, bool dashed = false)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        var p = new MediaPen(b, thickness) { LineJoin = PenLineJoin.Round };
        if (dashed) p.DashStyle = new DashStyle(new double[] { 3, 3 }, 0);
        p.Freeze();
        return p;
    }

    private static MediaBrush CreateFill(MediaColor top)
    {
        var b = new LinearGradientBrush(top, MediaColor.FromArgb(0, top.R, top.G, top.B), new MediaPoint(0, 0), new MediaPoint(0, 1));
        b.Freeze();
        return b;
    }
}
