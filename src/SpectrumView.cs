using System.Windows;
using System.Windows.Media;

namespace FreedomMastering.App;

/// <summary>Real-time segmented log-frequency spectrum analyser (30 Hz – 18 kHz).</summary>
public sealed class SpectrumView : FrameworkElement
{
    private readonly double[] _smoothed = new double[24];
    private static readonly SolidColorBrush BgBrush = new(Color.FromRgb(0x0B, 0x0C, 0x0E));
    private static readonly SolidColorBrush GridBrush = new(Color.FromRgb(0x18, 0x1B, 0x1F));
    private static readonly SolidColorBrush LowBrush = new(Color.FromRgb(0x2A, 0x9D, 0xD8));
    private static readonly SolidColorBrush MidBrush = new(Color.FromRgb(0xED, 0xA2, 0x2F));
    private static readonly SolidColorBrush HighBrush = new(Color.FromRgb(0xE0, 0x4E, 0x3D));

    static SpectrumView()
    {
        BgBrush.Freeze();
        GridBrush.Freeze();
        LowBrush.Freeze();
        MidBrush.Freeze();
        HighBrush.Freeze();
    }

    public int BandCount => _smoothed.Length;

    /// <summary>Updates bars from dBFS values (-60..0 dB) with fast attack and smooth release.</summary>
    public void UpdateBands(ReadOnlySpan<double> bandsDb, bool active)
    {
        var changed = false;
        for (var i = 0; i < _smoothed.Length; i++)
        {
            var norm = active && i < bandsDb.Length ? Math.Clamp((bandsDb[i] + 60.0) / 60.0, 0.0, 1.0) : 0.0;
            var next = norm > _smoothed[i]
                ? _smoothed[i] + (norm - _smoothed[i]) * 0.55
                : Math.Max(0.0, _smoothed[i] - 0.045);
            if (Math.Abs(next - _smoothed[i]) > 0.002) changed = true;
            _smoothed[i] = next;
        }
        if (changed) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        dc.DrawRectangle(BgBrush, null, new Rect(0, 0, w, h));
        if (w <= 4 || h <= 4) return;

        const int pad = 4;
        var innerW = w - pad * 2;
        var innerH = h - pad * 2;
        var cols = _smoothed.Length;
        var colW = innerW / cols;
        var barW = Math.Max(1.0, colW - 2.0);
        const int rows = 14;
        var rowH = innerH / rows;
        var segH = Math.Max(1.0, rowH - 2.0);

        for (var c = 0; c < cols; c++)
        {
            var lit = (int)Math.Round(_smoothed[c] * rows);
            var x = pad + c * colW + 1;
            for (var r = 0; r < rows; r++)
            {
                var y = pad + (rows - 1 - r) * rowH + 1;
                var brush = r >= lit
                    ? GridBrush
                    : r >= rows - 2 ? HighBrush : r >= rows - 6 ? MidBrush : LowBrush;
                dc.DrawRectangle(brush, null, new Rect(x, y, barW, segH));
            }
        }
    }
}
