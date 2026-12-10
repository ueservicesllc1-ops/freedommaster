using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace FreedomMastering.App;

/// <summary>
/// Studio analog VU meter (standard −20..+3 VU scale, 0 VU = −14 dBFS RMS) with graduated ticks,
/// red overload zone, corner screws, tapered needle with shadow, and PEAK LED indicator.
/// </summary>
public sealed class VuMeterView : FrameworkElement
{
    private double _vu = -20.0; // -20 .. +3 VU
    private double _peakHold;   // 0..1 LED brightness

    private static readonly (double Vu, string Label, bool Major)[] Scale =
    [
        (-20, "20", true),
        (-15, "", false),
        (-10, "10", true),
        (-7, "7", true),
        (-5, "5", true),
        (-3, "3", true),
        (-2, "2", false),
        (-1, "1", false),
        (0, "0", true),
        (1, "+1", false),
        (2, "+2", false),
        (3, "+3", true),
    ];

    private static readonly Brush DialBg;
    private static readonly Brush VignetteBg;
    private static readonly Pen BlackArcPen = new(new SolidColorBrush(Color.FromRgb(0x2A, 0x24, 0x1A)), 1.6);
    private static readonly Pen RedArcPen = new(new SolidColorBrush(Color.FromRgb(0xC0, 0x2B, 0x24)), 3.2);
    private static readonly Pen TickPen = new(new SolidColorBrush(Color.FromRgb(0x2A, 0x24, 0x1A)), 1.3);
    private static readonly Pen RedTickPen = new(new SolidColorBrush(Color.FromRgb(0xC0, 0x2B, 0x24)), 1.6);
    private static readonly Brush DarkText = new SolidColorBrush(Color.FromRgb(0x24, 0x1F, 0x17));
    private static readonly Brush RedText = new SolidColorBrush(Color.FromRgb(0xB8, 0x25, 0x1E));
    private static readonly Brush ScrewBrush = new SolidColorBrush(Color.FromRgb(0x88, 0x82, 0x72));
    private static readonly Pen ScrewPen = new(new SolidColorBrush(Color.FromRgb(0x46, 0x42, 0x38)), 1.0);
    private static readonly Pen ShadowPen = new(new SolidColorBrush(Color.FromArgb(0x45, 0x00, 0x00, 0x00)), 2.8);
    private static readonly Pen NeedlePen = new(new SolidColorBrush(Color.FromRgb(0x16, 0x14, 0x12)), 2.0);
    private static readonly Typeface LabelFont = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface VuTitleFont = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    static VuMeterView()
    {
        DialBg = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromRgb(0xF6, 0xEC, 0xD1), 0.0),
                new(Color.FromRgb(0xEC, 0xDF, 0xBC), 0.55),
                new(Color.FromRgb(0xD8, 0xC6, 0x99), 1.0),
            },
            new Point(0, 0), new Point(0, 1));
        VignetteBg = new RadialGradientBrush(
            Color.FromArgb(0x00, 0x00, 0x00, 0x00),
            Color.FromArgb(0x38, 0x2B, 0x20, 0x0E))
        {
            RadiusX = 0.72,
            RadiusY = 0.85,
        };
        DialBg.Freeze(); VignetteBg.Freeze();
        BlackArcPen.Freeze(); RedArcPen.Freeze(); TickPen.Freeze(); RedTickPen.Freeze();
        DarkText.Freeze(); RedText.Freeze(); ScrewBrush.Freeze(); ScrewPen.Freeze();
        ShadowPen.Freeze(); NeedlePen.Freeze();
    }

    /// <summary>Updates needle from RMS dBFS (0 VU = −14 dBFS) and peak linear (PEAK LED > −1 dBFS).</summary>
    public void UpdateLevel(double rmsDbfs, float peakLinear, bool active)
    {
        var targetVu = active ? Math.Clamp(rmsDbfs + 14.0, -20.0, 3.0) : -20.0;
        var nextVu = targetVu > _vu
            ? _vu + (targetVu - _vu) * 0.35   // ~300 ms VU ballistics feel
            : _vu + (targetVu - _vu) * 0.14;

        var peakTrig = active && peakLinear >= 0.89f ? 1.0 : 0.0;
        var nextPeak = peakTrig > _peakHold ? 1.0 : Math.Max(0.0, _peakHold - 0.06);

        if (Math.Abs(nextVu - _vu) > 0.03 || Math.Abs(nextPeak - _peakHold) > 0.02)
        {
            _vu = nextVu;
            _peakHold = nextPeak;
            InvalidateVisual();
        }
    }

    // Standard non-linear VU meter deflection (-46° at -20 VU, +22° at 0 VU, +46° at +3 VU).
    private static double VuToAngleDeg(double vu)
    {
        var norm = Math.Pow(10.0, vu / 20.0) / Math.Pow(10.0, 3.0 / 20.0); // 0.0708 .. 1.0
        var t = Math.Clamp((norm - 0.0708) / (1.0 - 0.0708), 0.0, 1.0);
        // Gentle perceptual blend so -20..-7 has readable spacing like a real analog scale.
        var lin = Math.Clamp((vu + 20.0) / 23.0, 0.0, 1.0);
        var blended = 0.45 * t + 0.55 * lin;
        return -46.0 + blended * 92.0;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 40 || h < 40) return;

        // Warm backlit dial + subtle vignette.
        dc.DrawRectangle(DialBg, null, new Rect(0, 0, w, h));
        dc.DrawRectangle(VignetteBg, null, new Rect(0, 0, w, h));

        // 4 corner screws.
        foreach (var (sx, sy) in new[] { (8.0, 8.0), (w - 8.0, 8.0), (8.0, h - 8.0), (w - 8.0, h - 8.0) })
        {
            dc.DrawEllipse(ScrewBrush, ScrewPen, new Point(sx, sy), 3.0, 3.0);
            dc.DrawLine(ScrewPen, new Point(sx - 2, sy - 1), new Point(sx + 2, sy + 1));
        }

        var cx = w * 0.5;
        var cy = h * 1.12;
        var radius = Math.Min(w * 0.48, h * 0.86);

        // Draw black arc (-20..0 VU) and red arc (0..+3 VU).
        DrawArc(dc, cx, cy, radius, VuToAngleDeg(-20), VuToAngleDeg(0), BlackArcPen);
        DrawArc(dc, cx, cy, radius, VuToAngleDeg(0), VuToAngleDeg(3), RedArcPen);

        // Draw graduated ticks and numbers.
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var (vu, label, major) in Scale)
        {
            var deg = VuToAngleDeg(vu);
            var rad = (deg - 90.0) * Math.PI / 180.0;
            var cos = Math.Cos(rad);
            var sin = Math.Sin(rad);
            var isRed = vu >= 0;

            var rIn = radius - (major ? 7.0 : 4.5);
            var rOut = radius + (major ? 5.5 : 3.0);
            dc.DrawLine(isRed ? RedTickPen : TickPen,
                new Point(cx + cos * rIn, cy + sin * rIn),
                new Point(cx + cos * rOut, cy + sin * rOut));

            if (!string.IsNullOrEmpty(label))
            {
                var ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    LabelFont, major ? 9.5 : 8.5, isRed ? RedText : DarkText, dpi);
                var rText = radius + 15.0;
                dc.DrawText(ft, new Point(cx + cos * rText - ft.Width / 2, cy + sin * rText - ft.Height / 2));
            }
        }

        // "VU" center badge.
        var vuFt = new FormattedText("VU", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            VuTitleFont, 16, DarkText, dpi);
        dc.DrawText(vuFt, new Point(cx - vuFt.Width / 2, h * 0.62));

        // PEAK LED (top right).
        var ledCenter = new Point(w - 22, 19);
        var ledFill = _peakHold > 0.1
            ? new SolidColorBrush(Color.FromRgb((byte)(120 + 135 * _peakHold), (byte)(20 + 25 * _peakHold), 20))
            : new SolidColorBrush(Color.FromRgb(0x4A, 0x1D, 0x1A));
        dc.DrawEllipse(ledFill, ScrewPen, ledCenter, 4.2, 4.2);
        var pkFt = new FormattedText("PEAK", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            LabelFont, 7.5, DarkText, dpi);
        dc.DrawText(pkFt, new Point(ledCenter.X - pkFt.Width / 2, ledCenter.Y + 6));

        // Needle (with soft shadow).
        var nDeg = VuToAngleDeg(_vu);
        var nRad = (nDeg - 90.0) * Math.PI / 180.0;
        var tipLen = radius + 2.0;
        var tipX = cx + Math.Cos(nRad) * tipLen;
        var tipY = cy + Math.Sin(nRad) * tipLen;
        dc.DrawLine(ShadowPen, new Point(cx + 2, cy), new Point(tipX + 2, tipY + 1));
        dc.DrawLine(NeedlePen, new Point(cx, cy), new Point(tipX, tipY));

        // Metallic pivot cover at bottom center.
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x26, 0x28, 0x2C)), ScrewPen, new Point(cx, h - 2), 14, 14);
    }

    private static void DrawArc(DrawingContext dc, double cx, double cy, double r, double startDeg, double endDeg, Pen pen)
    {
        var sRad = (startDeg - 90.0) * Math.PI / 180.0;
        var eRad = (endDeg - 90.0) * Math.PI / 180.0;
        var p0 = new Point(cx + Math.Cos(sRad) * r, cy + Math.Sin(sRad) * r);
        var p1 = new Point(cx + Math.Cos(eRad) * r, cy + Math.Sin(eRad) * r);
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(p0, false, false);
            ctx.ArcTo(p1, new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
        }
        geom.Freeze();
        dc.DrawGeometry(null, pen, geom);
    }
}
