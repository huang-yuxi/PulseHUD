using System.Globalization;
using System.Windows;
using System.Windows.Media;
using MediaColor = System.Windows.Media.Color;
using MediaPen = System.Windows.Media.Pen;
using MediaPoint = System.Windows.Point;
using MediaBrush = System.Windows.Media.Brush;

namespace PulseHUD.App.Controls;

/// <summary>
/// Interactive V/F Curve visualizer showing baseline RTX 5090 curve vs Shifted + Clock-Ceiling curve,
/// plus a live glowing marker for the GPU's current graphics clock.
/// </summary>
public sealed class VfCurveControl : FrameworkElement
{
    private int _coreOffsetMhz;
    private int _clockCeilingMhz;
    private int _liveClockMhz;
    private string _liveThrottle = "None";
    private bool _isPascal;

    // Representative RTX 5090 Blackwell baseline V/F points (mV -> MHz)
    private static readonly (double Mv, double Mhz)[] StockCurveRtx5090 =
    {
        (725, 1800),
        (775, 2040),
        (825, 2265),
        (875, 2475),
        (925, 2655),
        (975, 2820),
        (1025, 2970),
        (1075, 3090)
    };

    // Representative GTX 1080 Ti Pascal baseline V/F points (mV -> MHz)
    private static readonly (double Mv, double Mhz)[] StockCurvePascal =
    {
        (731, 1354),
        (775, 1455),
        (850, 1620),
        (900, 1700),
        (950, 1797),
        (1000, 1860),
        (1050, 1924),
        (1094, 1962),
        (1131, 1987)
    };

    private (double Mv, double Mhz)[] StockCurve => _isPascal ? StockCurvePascal : StockCurveRtx5090;

    private readonly MediaBrush _bgBrush;
    private readonly MediaPen _gridPen;
    private readonly MediaPen _stockPen;
    private readonly MediaPen _activePen;
    private readonly MediaPen _capGuidePen;
    private readonly MediaBrush _fillBrush;
    private readonly MediaBrush _dotBrush;
    private readonly MediaBrush _dotHaloBrush;
    private readonly MediaBrush _labelBrush;
    private readonly Typeface _typeface;

    public VfCurveControl()
    {
        SnapsToDevicePixels = true;

        _bgBrush = Freeze(MediaColor.FromRgb(13, 19, 29));
        _gridPen = CreatePen(MediaColor.FromArgb(30, 148, 163, 184), 0.8);
        _stockPen = CreatePen(MediaColor.FromArgb(140, 148, 163, 184), 1.3, dashed: true);
        _activePen = CreatePen(MediaColor.FromRgb(56, 189, 248), 2.1);
        _capGuidePen = CreatePen(MediaColor.FromArgb(180, 52, 211, 153), 1.1, dashed: true);

        var fill = new LinearGradientBrush(
            MediaColor.FromArgb(46, 56, 189, 248),
            MediaColor.FromArgb(0, 56, 189, 248),
            new MediaPoint(0, 0), new MediaPoint(0, 1));
        fill.Freeze();
        _fillBrush = fill;

        _dotBrush = Freeze(MediaColor.FromRgb(52, 211, 153));
        _dotHaloBrush = Freeze(MediaColor.FromArgb(75, 52, 211, 153));
        _labelBrush = Freeze(MediaColor.FromRgb(148, 163, 184));
        _typeface = new Typeface(new System.Windows.Media.FontFamily("Cascadia Mono, Consolas, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    }

    public void UpdateCurve(int coreOffsetMhz, int clockCeilingMhz, int liveClockMhz = 0, string liveThrottle = "None", bool isPascal = false)
    {
        _coreOffsetMhz = coreOffsetMhz;
        _clockCeilingMhz = clockCeilingMhz;
        _liveClockMhz = liveClockMhz;
        _liveThrottle = liveThrottle;
        _isPascal = isPascal;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 60 || h <= 40) return;

        dc.DrawRoundedRectangle(_bgBrush, null, new Rect(0, 0, w, h), 6, 6);

        const double padL = 42, padR = 14, padT = 12, padB = 20;
        double plotW = w - padL - padR;
        double plotH = h - padT - padB;
        if (plotW <= 10 || plotH <= 10) return;

        double minMv = 700, maxMv = _isPascal ? 1150 : 1100;
        double minMhz = _isPascal ? 1200 : 1600;
        double maxMhz = _isPascal ? 2200 : 3400;

        double MapX(double mv) => padL + Math.Clamp((mv - minMv) / (maxMv - minMv), 0, 1) * plotW;
        double MapY(double mhz) => padT + (1.0 - Math.Clamp((mhz - minMhz) / (maxMhz - minMhz), 0, 1)) * plotH;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Horizontal frequency grid lines
        double[] freqTicks = _isPascal ? new[] { 1400.0, 1700.0, 2000.0 } : new[] { 2000.0, 2500.0, 3000.0 };
        foreach (double mhz in freqTicks)
        {
            double y = MapY(mhz);
            dc.DrawLine(_gridPen, new MediaPoint(padL, y), new MediaPoint(padL + plotW, y));
            var ft = new FormattedText($"{mhz:F0}", CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, _typeface, 9, _labelBrush, dpi);
            dc.DrawText(ft, new MediaPoint(6, y - ft.Height / 2));
        }

        // Vertical voltage labels
        foreach (double mv in new[] { 750, 850, 950, 1050 })
        {
            double x = MapX(mv);
            dc.DrawLine(_gridPen, new MediaPoint(x, padT), new MediaPoint(x, padT + plotH));
            var ft = new FormattedText($"{mv:F0}mV", CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, _typeface, 9, _labelBrush, dpi);
            dc.DrawText(ft, new MediaPoint(x - ft.Width / 2, padT + plotH + 3));
        }

        // Draw Stock baseline curve (dashed)
        var stockGeo = new StreamGeometry();
        using (var ctx = stockGeo.Open())
        {
            for (int i = 0; i < StockCurve.Length; i++)
            {
                var pt = new MediaPoint(MapX(StockCurve[i].Mv), MapY(StockCurve[i].Mhz));
                if (i == 0) ctx.BeginFigure(pt, false, false);
                else ctx.LineTo(pt, true, true);
            }
        }
        stockGeo.Freeze();
        dc.DrawGeometry(null, _stockPen, stockGeo);

        // Build Active (Shifted + Optional Clock Ceiling) curve
        var activePts = new List<MediaPoint>(StockCurve.Length);
        for (int i = 0; i < StockCurve.Length; i++)
        {
            double shifted = StockCurve[i].Mhz + _coreOffsetMhz;
            if (_clockCeilingMhz > 0 && shifted > _clockCeilingMhz)
            {
                shifted = _clockCeilingMhz;
            }
            activePts.Add(new MediaPoint(MapX(StockCurve[i].Mv), MapY(shifted)));
        }

        var activeGeo = new StreamGeometry();
        var fillGeo = new StreamGeometry();
        using (var actx = activeGeo.Open())
        using (var fctx = fillGeo.Open())
        {
            actx.BeginFigure(activePts[0], false, false);
            fctx.BeginFigure(new MediaPoint(activePts[0].X, padT + plotH), true, true);
            fctx.LineTo(activePts[0], false, false);

            for (int i = 1; i < activePts.Count; i++)
            {
                actx.LineTo(activePts[i], true, true);
                fctx.LineTo(activePts[i], false, false);
            }
            fctx.LineTo(new MediaPoint(activePts[^1].X, padT + plotH), false, false);
        }
        activeGeo.Freeze();
        fillGeo.Freeze();

        dc.DrawGeometry(_fillBrush, null, fillGeo);
        dc.DrawGeometry(null, _activePen, activeGeo);

        // Draw Clock Ceiling horizontal guide if active
        if (_clockCeilingMhz > 0)
        {
            double capY = MapY(_clockCeilingMhz);
            dc.DrawLine(_capGuidePen, new MediaPoint(padL, capY), new MediaPoint(padL + plotW, capY));
            var capLabel = new FormattedText($"FLAT CAP {_clockCeilingMhz} MHz", CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, _typeface, 9, _dotBrush, dpi);
            dc.DrawText(capLabel, new MediaPoint(padL + 6, Math.Max(padT + 1, capY - capLabel.Height - 2)));
        }

        // Draw live operating point indicator (clamped onto active curve if above idle)
        if (_liveClockMhz >= minMhz)
        {
            double estMv = EstimateVoltageForClock(_liveClockMhz);
            var dot = new MediaPoint(MapX(estMv), MapY(_liveClockMhz));
            dc.DrawEllipse(_dotHaloBrush, null, dot, 7, 7);
            dc.DrawEllipse(_dotBrush, null, dot, 3.2, 3.2);
        }

        // Legend top-right
        string legend = _liveClockMhz > 0
            ? $"Live: {_liveClockMhz} MHz · Throttle: {_liveThrottle}"
            : "Dashed: Stock · Solid: Active Profile";
        var legFt = new FormattedText(legend, CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, _typeface, 9, _labelBrush, dpi);
        dc.DrawText(legFt, new MediaPoint(padL + plotW - legFt.Width - 4, padT + 2));
    }

    private double EstimateVoltageForClock(double clockMhz)
    {
        for (int i = 0; i < StockCurve.Length - 1; i++)
        {
            double c0 = StockCurve[i].Mhz + _coreOffsetMhz;
            double c1 = StockCurve[i + 1].Mhz + _coreOffsetMhz;
            if (clockMhz <= c1)
            {
                double t = c1 > c0 ? Math.Clamp((clockMhz - c0) / (c1 - c0), 0, 1) : 0;
                return StockCurve[i].Mv + t * (StockCurve[i + 1].Mv - StockCurve[i].Mv);
            }
        }
        return StockCurve[^1].Mv;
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
        if (dashed) p.DashStyle = new DashStyle(new double[] { 4, 3 }, 0);
        p.Freeze();
        return p;
    }
}
