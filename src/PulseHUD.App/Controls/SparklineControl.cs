using System.Windows;
using System.Windows.Media;
using MediaColor = System.Windows.Media.Color;
using MediaPen = System.Windows.Media.Pen;
using MediaPoint = System.Windows.Point;
using MediaBrush = System.Windows.Media.Brush;

namespace PulseHUD.App.Controls;

/// <summary>
/// Lightweight DrawingContext-based sparkline control with zero child visual churn
/// and automatic stutter-spike highlighting.
/// </summary>
public sealed class SparklineControl : FrameworkElement
{
    private float[] _values = Array.Empty<float>();
    private MediaPen _strokePen;
    private MediaBrush _fillBrush;
    private MediaBrush _spikeBrush;
    private MediaPen _gridPen;
    private bool _highlightSpikes;
    private double _spikeMultiplier = 2.2;
    private double _minCeiling = 16.7;

    public SparklineControl()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;

        _strokePen = CreatePen(MediaColor.FromRgb(52, 211, 153), 1.4);
        _fillBrush = CreateFill(MediaColor.FromArgb(48, 52, 211, 153));
        _spikeBrush = CreateSolid(MediaColor.FromRgb(248, 113, 113));
        _gridPen = CreatePen(MediaColor.FromArgb(26, 255, 255, 255), 0.75);
    }

    public void ConfigureStyle(MediaColor strokeColor, MediaColor fillColor, bool highlightSpikes = false, double minCeiling = 16.7, double spikeMultiplier = 2.2)
    {
        _strokePen = CreatePen(strokeColor, 1.4);
        _fillBrush = CreateFill(fillColor);
        _highlightSpikes = highlightSpikes;
        _minCeiling = minCeiling;
        _spikeMultiplier = spikeMultiplier;
        InvalidateVisual();
    }

    public void UpdateValues(IReadOnlyList<float> values)
    {
        if (values.Count == 0)
        {
            if (_values.Length > 0)
            {
                _values = Array.Empty<float>();
                InvalidateVisual();
            }
            return;
        }

        if (_values.Length != values.Count)
        {
            _values = new float[values.Count];
        }

        for (int i = 0; i < values.Count; i++)
        {
            _values[i] = values[i];
        }

        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 4 || h <= 4) return;

        // Subtle mid baseline
        dc.DrawLine(_gridPen, new MediaPoint(0, h * 0.5), new MediaPoint(w, h * 0.5));

        if (_values.Length < 2) return;

        double maxVal = _minCeiling;
        double sum = 0;
        for (int i = 0; i < _values.Length; i++)
        {
            float v = _values[i];
            if (v > maxVal) maxVal = v;
            sum += v;
        }
        double avg = sum / _values.Length;
        double scaleMax = maxVal * 1.12;
        if (scaleMax <= 0.01) scaleMax = 1.0;

        int n = _values.Length;
        double stepX = w / (n - 1);

        var lineGeo = new StreamGeometry();
        var fillGeo = new StreamGeometry();

        using (var lctx = lineGeo.Open())
        using (var fctx = fillGeo.Open())
        {
            double y0 = h - Math.Clamp(_values[0] / scaleMax, 0, 1) * (h - 2) - 1;
            var p0 = new MediaPoint(0, y0);
            lctx.BeginFigure(p0, isFilled: false, isClosed: false);
            fctx.BeginFigure(new MediaPoint(0, h), isFilled: true, isClosed: true);
            fctx.LineTo(p0, isStroked: false, isSmoothJoin: false);

            for (int i = 1; i < n; i++)
            {
                double x = i * stepX;
                double y = h - Math.Clamp(_values[i] / scaleMax, 0, 1) * (h - 2) - 1;
                var pt = new MediaPoint(x, y);
                lctx.LineTo(pt, isStroked: true, isSmoothJoin: true);
                fctx.LineTo(pt, isStroked: false, isSmoothJoin: false);
            }

            fctx.LineTo(new MediaPoint(w, h), isStroked: false, isSmoothJoin: false);
        }

        lineGeo.Freeze();
        fillGeo.Freeze();

        dc.DrawGeometry(_fillBrush, null, fillGeo);
        dc.DrawGeometry(null, _strokePen, lineGeo);

        // Highlight severe frame-time spikes with crisp dots
        if (_highlightSpikes && avg > 0)
        {
            double spikeCutoff = Math.Max(avg * _spikeMultiplier, 18.0);
            for (int i = 0; i < n; i++)
            {
                if (_values[i] >= spikeCutoff)
                {
                    double x = i * stepX;
                    double y = h - Math.Clamp(_values[i] / scaleMax, 0, 1) * (h - 2) - 1;
                    dc.DrawEllipse(_spikeBrush, null, new MediaPoint(x, y), 2.1, 2.1);
                }
            }
        }
    }

    private static MediaPen CreatePen(MediaColor c, double thickness)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        var p = new MediaPen(b, thickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        p.Freeze();
        return p;
    }

    private static MediaBrush CreateSolid(MediaColor c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static MediaBrush CreateFill(MediaColor topColor)
    {
        var bottomColor = MediaColor.FromArgb(0, topColor.R, topColor.G, topColor.B);
        var b = new LinearGradientBrush(topColor, bottomColor, new MediaPoint(0, 0), new MediaPoint(0, 1));
        b.Freeze();
        return b;
    }
}
