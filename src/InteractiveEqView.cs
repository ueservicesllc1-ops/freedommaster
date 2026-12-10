using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace FreedomMastering.App;

/// <summary>
/// Interactive 4-band parametric Master EQ (20 Hz – 20 kHz, ±12 dB) matching the studio console mockup:
/// drag any of the 4 colored nodes to shape Low, Low-Mid, Presence, and High/Air manually; double-click to reset.
/// </summary>
public sealed class InteractiveEqView : FrameworkElement
{
    public sealed class EqNode(double freqHz, double gainDb, Color color, string name)
    {
        public double FreqHz = freqHz;
        public double GainDb = gainDb;
        public Color Color = color;
        public string Name = name;
    }

    public EqNode[] Nodes { get; } =
    [
        new(90, 0, Color.FromRgb(0xF0, 0xA0, 0x2E), "Low"),
        new(280, 0, Color.FromRgb(0x3B, 0xA4, 0xE6), "Low-Mid"),
        new(2400, 0, Color.FromRgb(0x4C, 0xC9, 0x6E), "Presence"),
        new(9500, 0, Color.FromRgb(0xA6, 0x6C, 0xE6), "High / Air"),
    ];

    public event Action? EqChanged;
    public event Action? EqDragCompleted;

    private int _dragIndex = -1;
    private readonly double[] _bgSpectrum = new double[24];
    private static readonly double[] FreqTicks = [20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000];
    private static readonly double[] DbTicks = [12, 6, 0, -6, -12];

    private static readonly Brush BgBrush = new SolidColorBrush(Color.FromRgb(0x0E, 0x10, 0x13));
    private static readonly Pen GridPen = new(new SolidColorBrush(Color.FromArgb(0x28, 0x9A, 0xA5, 0xB4)), 1);
    private static readonly Pen ZeroPen = new(new SolidColorBrush(Color.FromArgb(0x55, 0x9A, 0xA5, 0xB4)), 1);
    private static readonly Pen CurvePen = new(new SolidColorBrush(Color.FromRgb(0xF0, 0xA0, 0x2E)), 2.2);
    private static readonly Brush CurveFill = new LinearGradientBrush(
        Color.FromArgb(0x45, 0xF0, 0xA0, 0x2E),
        Color.FromArgb(0x02, 0xF0, 0xA0, 0x2E),
        new Point(0, 0), new Point(0, 1));
    private static readonly Brush SpecFill = new SolidColorBrush(Color.FromArgb(0x28, 0x3B, 0xA4, 0xE6));
    private static readonly Brush LabelBrush = new SolidColorBrush(Color.FromRgb(0x7A, 0x82, 0x8C));
    private static readonly Typeface Font = new("Segoe UI");

    static InteractiveEqView()
    {
        BgBrush.Freeze(); GridPen.Freeze(); ZeroPen.Freeze(); CurvePen.Freeze();
        CurveFill.Freeze(); SpecFill.Freeze(); LabelBrush.Freeze();
    }

    public void SetBands(double lowHz, double lowDb, double lowMidHz, double lowMidDb, double presHz, double presDb, double hiHz, double hiDb)
    {
        Nodes[0].FreqHz = lowHz; Nodes[0].GainDb = lowDb;
        Nodes[1].FreqHz = lowMidHz; Nodes[1].GainDb = lowMidDb;
        Nodes[2].FreqHz = presHz; Nodes[2].GainDb = presDb;
        Nodes[3].FreqHz = hiHz; Nodes[3].GainDb = hiDb;
        InvalidateVisual();
    }

    public void UpdateSpectrum(ReadOnlySpan<double> bandsDb, bool active)
    {
        var changed = false;
        for (var i = 0; i < _bgSpectrum.Length; i++)
        {
            var norm = active && i < bandsDb.Length ? Math.Clamp((bandsDb[i] + 60.0) / 60.0, 0, 1) : 0;
            var next = norm > _bgSpectrum[i] ? _bgSpectrum[i] + (norm - _bgSpectrum[i]) * 0.45 : Math.Max(0, _bgSpectrum[i] - 0.04);
            if (Math.Abs(next - _bgSpectrum[i]) > 0.004) changed = true;
            _bgSpectrum[i] = next;
        }
        if (changed) InvalidateVisual();
    }

    private Rect PlotRect => new(38, 10, Math.Max(40, ActualWidth - 52), Math.Max(40, ActualHeight - 30));

    private double FreqToX(double f, Rect r)
        => r.Left + Math.Log(Math.Clamp(f, 20, 20000) / 20.0) / Math.Log(1000.0) * r.Width;

    private double XToFreq(double x, Rect r)
        => 20.0 * Math.Pow(1000.0, Math.Clamp((x - r.Left) / r.Width, 0, 1));

    private double DbToY(double db, Rect r)
        => r.Top + (12.0 - Math.Clamp(db, -12, 12)) / 24.0 * r.Height;

    private double YToDb(double y, Rect r)
        => Math.Clamp(12.0 - (y - r.Top) / r.Height * 24.0, -12, 12);

    private double EvaluateCurveDb(double freqHz)
    {
        var logF = Math.Log2(freqHz);
        double total = 0;
        // Band 0: Low shelf
        var d0 = (logF - Math.Log2(Nodes[0].FreqHz));
        total += Nodes[0].GainDb * (1.0 / (1.0 + Math.Exp(d0 * 2.4)));
        // Band 1 & 2: Parametric bells
        for (var b = 1; b <= 2; b++)
        {
            var dist = (logF - Math.Log2(Nodes[b].FreqHz)) / 0.85;
            total += Nodes[b].GainDb * Math.Exp(-dist * dist);
        }
        // Band 3: High shelf
        var d3 = (logF - Math.Log2(Nodes[3].FreqHz));
        total += Nodes[3].GainDb * (1.0 / (1.0 + Math.Exp(-d3 * 2.4)));
        return Math.Clamp(total, -12, 12);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var pt = e.GetPosition(this);
        var r = PlotRect;

        var hit = -1;
        double bestDist = 18;
        for (var i = 0; i < Nodes.Length; i++)
        {
            var nx = FreqToX(Nodes[i].FreqHz, r);
            var ny = DbToY(Nodes[i].GainDb, r);
            var dx = pt.X - nx; var dy = pt.Y - ny;
            var dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < bestDist) { bestDist = dist; hit = i; }
        }

        if (hit >= 0)
        {
            if (e.ClickCount == 2)
            {
                Nodes[hit].GainDb = 0;
                InvalidateVisual();
                EqChanged?.Invoke();
                EqDragCompleted?.Invoke();
                return;
            }
            _dragIndex = hit;
            CaptureMouse();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragIndex < 0) return;
        var pt = e.GetPosition(this);
        var r = PlotRect;
        var (minF, maxF) = _dragIndex switch
        {
            0 => (30.0, 220.0),
            1 => (120.0, 1200.0),
            2 => (800.0, 6500.0),
            _ => (3500.0, 16000.0),
        };
        Nodes[_dragIndex].FreqHz = Math.Round(Math.Clamp(XToFreq(pt.X, r), minF, maxF));
        Nodes[_dragIndex].GainDb = Math.Round(YToDb(pt.Y, r), 1);
        InvalidateVisual();
        EqChanged?.Invoke();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragIndex >= 0)
        {
            _dragIndex = -1;
            ReleaseMouseCapture();
            EqDragCompleted?.Invoke();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        dc.DrawRectangle(BgBrush, null, new Rect(0, 0, w, h));
        if (w < 80 || h < 60) return;

        var r = PlotRect;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Vertical frequency grid & labels.
        foreach (var f in FreqTicks)
        {
            var x = FreqToX(f, r);
            dc.DrawLine(GridPen, new Point(x, r.Top), new Point(x, r.Bottom));
            var txt = f >= 1000 ? $"{f / 1000:0}k" : $"{f:0}";
            var ft = new FormattedText(txt, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, 9.5, LabelBrush, dpi);
            dc.DrawText(ft, new Point(x - ft.Width / 2, r.Bottom + 4));
        }

        // Horizontal dB grid & labels.
        foreach (var db in DbTicks)
        {
            var y = DbToY(db, r);
            dc.DrawLine(db == 0 ? ZeroPen : GridPen, new Point(r.Left, y), new Point(r.Right, y));
            var txt = db > 0 ? $"+{db:0} dB" : $"{db:0} dB";
            var ft = new FormattedText(txt, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, 9, LabelBrush, dpi);
            dc.DrawText(ft, new Point(4, y - ft.Height / 2));
        }

        // Subtle live background spectrum.
        var specGeom = new StreamGeometry();
        using (var ctx = specGeom.Open())
        {
            ctx.BeginFigure(new Point(r.Left, r.Bottom), true, true);
            for (var i = 0; i < _bgSpectrum.Length; i++)
            {
                var x = r.Left + i / (double)(_bgSpectrum.Length - 1) * r.Width;
                var y = r.Bottom - _bgSpectrum[i] * r.Height * 0.85;
                ctx.LineTo(new Point(x, y), false, false);
            }
            ctx.LineTo(new Point(r.Right, r.Bottom), false, false);
        }
        specGeom.Freeze();
        dc.DrawGeometry(SpecFill, null, specGeom);

        // Composite EQ curve + soft amber area fill.
        var zeroY = DbToY(0, r);
        var curveGeom = new StreamGeometry();
        var fillGeom = new StreamGeometry();
        const int steps = 120;
        using (var cCtx = curveGeom.Open())
        using (var fCtx = fillGeom.Open())
        {
            for (var i = 0; i <= steps; i++)
            {
                var x = r.Left + i / (double)steps * r.Width;
                var f = XToFreq(x, r);
                var y = DbToY(EvaluateCurveDb(f), r);
                if (i == 0)
                {
                    cCtx.BeginFigure(new Point(x, y), false, false);
                    fCtx.BeginFigure(new Point(x, zeroY), true, true);
                    fCtx.LineTo(new Point(x, y), false, false);
                }
                else
                {
                    cCtx.LineTo(new Point(x, y), true, false);
                    fCtx.LineTo(new Point(x, y), false, false);
                }
            }
            fCtx.LineTo(new Point(r.Right, zeroY), false, false);
        }
        curveGeom.Freeze(); fillGeom.Freeze();
        dc.DrawGeometry(CurveFill, null, fillGeom);
        dc.DrawGeometry(null, CurvePen, curveGeom);

        // 4 draggable colored nodes.
        foreach (var n in Nodes)
        {
            var nx = FreqToX(n.FreqHz, r);
            var ny = DbToY(n.GainDb, r);
            var brush = new SolidColorBrush(n.Color);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x55, n.Color.R, n.Color.G, n.Color.B)), null, new Point(nx, ny), 10, 10);
            dc.DrawEllipse(brush, new Pen(Brushes.White, 1.4), new Point(nx, ny), 5.5, 5.5);
        }
    }
}
