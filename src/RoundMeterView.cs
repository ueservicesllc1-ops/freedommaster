using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace FreedomMastering.App;

/// <summary>
/// Vintage circular analog meter (24 · 21 · 18 · 15 · 12 · 9 · 6 · 3 · 0 scale, chrome bezel, cream dial, red needle).
/// </summary>
public sealed class RoundMeterView : FrameworkElement
{
    private double _db = -24.0;

    private static readonly (double Db, string Label)[] Ticks =
    [
        (-24, "24"), (-21, "21"), (-18, "18"), (-15, "15"),
        (-12, "12"), (-9, "9"), (-6, "6"), (-3, "3"), (0, "0"),
    ];

    private static readonly Brush BezelBrush;
    private static readonly Brush DialBrush;
    private static readonly Pen TickPen = new(new SolidColorBrush(Color.FromRgb(0x36, 0x2F, 0x22)), 1.2);
    private static readonly Pen RedArcPen = new(new SolidColorBrush(Color.FromRgb(0xB8, 0x28, 0x22)), 4.0);
    private static readonly Pen NeedlePen = new(new SolidColorBrush(Color.FromRgb(0xC8, 0x22, 0x1E)), 2.2);
    private static readonly Brush TextBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x27, 0x1C));
    private static readonly Typeface Font = new(new FontFamily("Georgia"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    static RoundMeterView()
    {
        BezelBrush = new LinearGradientBrush(Color.FromRgb(0xC8, 0xC6, 0xBE), Color.FromRgb(0x4A, 0x48, 0x42), 45);
        DialBrush = new RadialGradientBrush(Color.FromRgb(0xF2, 0xE6, 0xBE), Color.FromRgb(0xB8, 0xA4, 0x72));
        BezelBrush.Freeze(); DialBrush.Freeze(); TickPen.Freeze(); RedArcPen.Freeze(); NeedlePen.Freeze(); TextBrush.Freeze();
    }

    public void UpdateLevel(double rmsDbfs, bool active)
    {
        var target = active ? Math.Clamp(rmsDbfs + 6.0, -24.0, 0.0) : -24.0;
        var next = target > _db ? _db + (target - _db) * 0.40 : _db + (target - _db) * 0.14;
        if (Math.Abs(next - _db) > 0.05) { _db = next; InvalidateVisual(); }
    }

    private static double DbToAngleDeg(double db) => -130.0 + Math.Clamp((db + 24.0) / 24.0, 0, 1) * 260.0;

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        var r = Math.Min(w, h) * 0.46;
        if (r < 24) return;

        var cx = w * 0.5; var cy = h * 0.5;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Chrome bezel + warm cream dial
        dc.DrawEllipse(BezelBrush, new Pen(new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x18)), 2), new Point(cx, cy), r + 4, r + 4);
        dc.DrawEllipse(DialBrush, new Pen(new SolidColorBrush(Color.FromRgb(0x52, 0x48, 0x36)), 1.5), new Point(cx, cy), r, r);

        // Red overload zone (-6 .. 0)
        DrawArc(dc, cx, cy, r * 0.62, DbToAngleDeg(-6), DbToAngleDeg(0), RedArcPen);

        // Scale numbers & ticks
        foreach (var (db, lbl) in Ticks)
        {
            var deg = DbToAngleDeg(db);
            var rad = (deg - 90) * Math.PI / 180;
            dc.DrawLine(TickPen,
                new Point(cx + Math.Cos(rad) * (r * 0.56), cy + Math.Sin(rad) * (r * 0.56)),
                new Point(cx + Math.Cos(rad) * (r * 0.68), cy + Math.Sin(rad) * (r * 0.68)));
            var ft = new FormattedText(lbl, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, Math.Max(7.5, r * 0.18), TextBrush, dpi);
            dc.DrawText(ft, new Point(cx + Math.Cos(rad) * (r * 0.82) - ft.Width / 2, cy + Math.Sin(rad) * (r * 0.82) - ft.Height / 2));
        }

        // Red needle
        var nRad = (DbToAngleDeg(_db) - 90) * Math.PI / 180;
        dc.DrawLine(NeedlePen, new Point(cx, cy), new Point(cx + Math.Cos(nRad) * (r * 0.72), cy + Math.Sin(nRad) * (r * 0.72)));
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x2A, 0x22, 0x1C)), new Pen(new SolidColorBrush(Color.FromRgb(0xC8, 0x22, 0x1E)), 2), new Point(cx, cy), r * 0.16, r * 0.16);
    }

    private static void DrawArc(DrawingContext dc, double cx, double cy, double r, double startDeg, double endDeg, Pen pen)
    {
        var sRad = (startDeg - 90) * Math.PI / 180;
        var eRad = (endDeg - 90) * Math.PI / 180;
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(new Point(cx + Math.Cos(sRad) * r, cy + Math.Sin(sRad) * r), false, false);
            ctx.ArcTo(new Point(cx + Math.Cos(eRad) * r, cy + Math.Sin(eRad) * r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
        }
        geom.Freeze();
        dc.DrawGeometry(null, pen, geom);
    }
}
