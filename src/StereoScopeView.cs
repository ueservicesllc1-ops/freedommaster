using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace FreedomMastering.App;

/// <summary>
/// Studio Correlation Arc (−1 · 0 · +1) + Live Phase / Goniometer scope (top-right panel of Master Console).
/// </summary>
public sealed class StereoScopeView : FrameworkElement
{
    private double _corr;
    private readonly float[] _stereo = new float[256 * 2];
    private bool _active;

    private static readonly Brush BgBrush = new SolidColorBrush(Color.FromRgb(0x0E, 0x10, 0x13));
    private static readonly Pen ArcGreen = new(new SolidColorBrush(Color.FromRgb(0x4C, 0xC9, 0x6E)), 2.5);
    private static readonly Pen ArcAmber = new(new SolidColorBrush(Color.FromRgb(0xF0, 0xA0, 0x2E)), 2.5);
    private static readonly Pen NeedlePen = new(new SolidColorBrush(Color.FromRgb(0xF0, 0xC0, 0x4A)), 2.0);
    private static readonly Pen PhasePen = new(new SolidColorBrush(Color.FromArgb(0xB0, 0x3B, 0xC4, 0xE6)), 1.2);
    private static readonly Pen AxisPen = new(new SolidColorBrush(Color.FromArgb(0x35, 0x9A, 0xA5, 0xB4)), 1.0);
    private static readonly Brush MutedText = new SolidColorBrush(Color.FromRgb(0x8E, 0x94, 0x9A));
    private static readonly Brush BrightText = new SolidColorBrush(Color.FromRgb(0xE9, 0xE8, 0xE4));
    private static readonly Typeface Font = new("Segoe UI");
    private static readonly Typeface MonoFont = new("Consolas");

    static StereoScopeView()
    {
        BgBrush.Freeze(); ArcGreen.Freeze(); ArcAmber.Freeze(); NeedlePen.Freeze();
        PhasePen.Freeze(); AxisPen.Freeze(); MutedText.Freeze(); BrightText.Freeze();
    }

    public void UpdateScope(double correlation, ReadOnlySpan<float> interleavedStereo, bool active)
    {
        _active = active;
        var target = active ? Math.Clamp(correlation, -1, 1) : 0;
        _corr = _corr + (target - _corr) * 0.25;
        var n = Math.Min(_stereo.Length, interleavedStereo.Length);
        if (active && n > 0) interleavedStereo.Slice(0, n).CopyTo(_stereo);
        else Array.Clear(_stereo);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        dc.DrawRectangle(BgBrush, null, new Rect(0, 0, w, h));
        if (w < 60 || h < 80) return;

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var midY = h * 0.56;

        // ---- TOP: CORRELATION ARC (−1 .. 0 .. +1) ----
        var title = new FormattedText("CORRELATION", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, 9.5, MutedText, dpi);
        dc.DrawText(title, new Point(8, 5));

        var cx = w * 0.5;
        var cy = midY - 6;
        var r = Math.Min(w * 0.36, midY * 0.68);
        DrawArc(dc, cx, cy, r, -60, 0, ArcGreen);
        DrawArc(dc, cx, cy, r, 0, 60, ArcAmber);

        // Labels -1, 0, +1
        void Lbl(string s, double deg, double dist)
        {
            var rad = (deg - 90) * Math.PI / 180;
            var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, 9, MutedText, dpi);
            dc.DrawText(ft, new Point(cx + Math.Cos(rad) * dist - ft.Width / 2, cy + Math.Sin(rad) * dist - ft.Height / 2));
        }
        Lbl("-1", -64, r + 13); Lbl("0", 0, r + 11); Lbl("+1", 64, r + 13);

        // Needle
        var nRad = (_corr * 60.0 - 90.0) * Math.PI / 180.0;
        dc.DrawLine(NeedlePen, new Point(cx, cy), new Point(cx + Math.Cos(nRad) * (r - 3), cy + Math.Sin(nRad) * (r - 3)));
        dc.DrawEllipse(BrightText, null, new Point(cx, cy), 3, 3);

        // Numeric badge
        var cTxt = new FormattedText(_active ? $"{_corr:+0.00;-0.00;0.00}" : "—", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, MonoFont, 10.5, BrightText, dpi);
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1B, 0x1E, 0x23)), AxisPen, new Rect(w - 50, midY - 22, 44, 18));
        dc.DrawText(cTxt, new Point(w - 46, midY - 20));

        // Divider
        dc.DrawLine(AxisPen, new Point(8, midY + 2), new Point(w - 8, midY + 2));

        // ---- BOTTOM: LIVE PHASE SCOPE ----
        var phTitle = new FormattedText("PHASE", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, 9, MutedText, dpi);
        dc.DrawText(phTitle, new Point(8, midY + 6));

        var pCy = midY + (h - midY) * 0.56;
        var pH = (h - midY) * 0.36;
        dc.DrawLine(AxisPen, new Point(10, pCy), new Point(w - 10, pCy));

        if (_active)
        {
            var frames = _stereo.Length / 2;
            var geom = new StreamGeometry();
            using (var ctx = geom.Open())
            {
                for (var i = 0; i < frames; i++)
                {
                    var l = _stereo[i * 2]; var rS = _stereo[i * 2 + 1];
                    var mid = (l + rS) * 0.5;
                    var side = (l - rS) * 0.5;
                    var x = 12 + (i / (double)(frames - 1)) * (w - 24);
                    var env = Math.Sin(Math.PI * i / (frames - 1)); // tapered scope window
                    var y = pCy - Math.Clamp((mid + side * 1.4) * 1.6, -1, 1) * pH * env;
                    if (i == 0) ctx.BeginFigure(new Point(x, y), false, false);
                    else ctx.LineTo(new Point(x, y), true, false);
                }
            }
            geom.Freeze();
            dc.DrawGeometry(null, PhasePen, geom);
        }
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
