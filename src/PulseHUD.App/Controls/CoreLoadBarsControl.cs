using System.Windows;
using System.Windows.Media;
using MediaColor = System.Windows.Media.Color;
using MediaBrush = System.Windows.Media.Brush;

namespace PulseHUD.App.Controls;

/// <summary>
/// Ultra-compact 24-core (or N-core) CPU load bar strip rendered directly via DrawingContext.
/// </summary>
public sealed class CoreLoadBarsControl : FrameworkElement
{
    private float[] _loads = Array.Empty<float>();
    private readonly MediaBrush _trackBrush;
    private readonly MediaBrush _lowBrush;
    private readonly MediaBrush _medBrush;
    private readonly MediaBrush _highBrush;

    public CoreLoadBarsControl()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;

        _trackBrush = Freeze(MediaColor.FromArgb(36, 255, 255, 255));
        _lowBrush = Freeze(MediaColor.FromRgb(56, 189, 248));   // Sky Cyan
        _medBrush = Freeze(MediaColor.FromRgb(251, 191, 36));  // Amber
        _highBrush = Freeze(MediaColor.FromRgb(248, 113, 113)); // Coral
    }

    public void UpdateLoads(float[] perCoreLoads)
    {
        if (perCoreLoads == null || perCoreLoads.Length == 0) return;

        if (_loads.Length != perCoreLoads.Length)
        {
            _loads = new float[perCoreLoads.Length];
        }
        Array.Copy(perCoreLoads, _loads, perCoreLoads.Length);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth;
        double h = ActualHeight;
        int n = _loads.Length;
        if (w <= 4 || h <= 4 || n == 0) return;

        double gap = n > 16 ? 1.5 : 2.0;
        double barW = Math.Max(1.5, (w - gap * (n - 1)) / n);

        for (int i = 0; i < n; i++)
        {
            double x = i * (barW + gap);
            dc.DrawRoundedRectangle(_trackBrush, null, new Rect(x, 0, barW, h), 1, 1);

            double pct = Math.Clamp(_loads[i] / 100.0, 0.0, 1.0);
            double barH = Math.Max(1.5, pct * h);
            var brush = _loads[i] >= 85 ? _highBrush : (_loads[i] >= 55 ? _medBrush : _lowBrush);

            dc.DrawRoundedRectangle(brush, null, new Rect(x, h - barH, barW, barH), 1, 1);
        }
    }

    private static MediaBrush Freeze(MediaColor c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
