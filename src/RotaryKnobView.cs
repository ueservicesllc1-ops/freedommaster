using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace FreedomMastering.App;

/// <summary>
/// Vintage hardware rotary knob (drag vertically up/down to adjust, double-click to reset).
/// </summary>
public sealed class RotaryKnobView : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(RotaryKnobView),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnValuePropChanged));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get; set; } = -6.0;
    public double Maximum { get; set; } = 6.0;
    public double DefaultValue { get; set; } = 0.0;
    public string Label { get; set; } = "KNOB";
    public string Unit { get; set; } = "dB";

    public event Action<double>? ValueChanged;

    private bool _dragging;
    private double _dragStartY;
    private double _dragStartVal;

    private static readonly Brush BezelBrush;
    private static readonly Brush CapBrush;
    private static readonly Pen TickPen = new(new SolidColorBrush(Color.FromRgb(0x7A, 0x76, 0x6E)), 1.2);
    private static readonly Pen ActiveArcPen = new(new SolidColorBrush(Color.FromRgb(0xF0, 0xA0, 0x2E)), 2.2);
    private static readonly Pen PointerPen = new(new SolidColorBrush(Color.FromRgb(0xF5, 0xE8, 0xC8)), 2.6);
    private static readonly Brush LabelBrush = new SolidColorBrush(Color.FromRgb(0xC8, 0xC2, 0xB6));
    private static readonly Typeface Font = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    static RotaryKnobView()
    {
        BezelBrush = new RadialGradientBrush(Color.FromRgb(0x3B, 0x3D, 0x42), Color.FromRgb(0x14, 0x15, 0x18));
        CapBrush = new LinearGradientBrush(Color.FromRgb(0x2E, 0x30, 0x35), Color.FromRgb(0x10, 0x11, 0x14), 90);
        BezelBrush.Freeze(); CapBrush.Freeze(); TickPen.Freeze(); ActiveArcPen.Freeze(); PointerPen.Freeze(); LabelBrush.Freeze();
    }

    private static void OnValuePropChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var k = (RotaryKnobView)d;
        k.ValueChanged?.Invoke((double)e.NewValue);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ClickCount == 2)
        {
            Value = DefaultValue;
            return;
        }
        _dragging = true;
        _dragStartY = e.GetPosition(this).Y;
        _dragStartVal = Value;
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        var dy = _dragStartY - e.GetPosition(this).Y;
        var span = Maximum - Minimum;
        var next = Math.Clamp(_dragStartVal + (dy / 110.0) * span, Minimum, Maximum);
        Value = Math.Round(next, 1);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragging) { _dragging = false; ReleaseMouseCapture(); }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w < 30 || h < 36) return;

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var cx = w * 0.5;
        var r = Math.Min(w * 0.34, (h - 18) * 0.42);
        var cy = r + 7;

        // 11 radial dial ticks (-135° .. +135°)
        for (var t = 0; t <= 10; t++)
        {
            var deg = -135.0 + t * 27.0;
            var rad = (deg - 90.0) * Math.PI / 180.0;
            dc.DrawLine(TickPen,
                new Point(cx + Math.Cos(rad) * (r + 2), cy + Math.Sin(rad) * (r + 2)),
                new Point(cx + Math.Cos(rad) * (r + 5), cy + Math.Sin(rad) * (r + 5)));
        }

        // Knob body + metallic shadow
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)), null, new Point(cx + 1.5, cy + 2.5), r + 1, r + 1);
        dc.DrawEllipse(BezelBrush, new Pen(new SolidColorBrush(Color.FromRgb(0x4E, 0x52, 0x5A)), 1.2), new Point(cx, cy), r, r);
        dc.DrawEllipse(CapBrush, null, new Point(cx, cy), r * 0.78, r * 0.78);

        // Pointer line
        var norm = Maximum > Minimum ? Math.Clamp((Value - Minimum) / (Maximum - Minimum), 0, 1) : 0.5;
        var angleDeg = -135.0 + norm * 270.0;
        var pRad = (angleDeg - 90.0) * Math.PI / 180.0;
        dc.DrawLine(PointerPen,
            new Point(cx + Math.Cos(pRad) * (r * 0.18), cy + Math.Sin(pRad) * (r * 0.18)),
            new Point(cx + Math.Cos(pRad) * (r * 0.84), cy + Math.Sin(pRad) * (r * 0.84)));

        // Label below knob
        var ft = new FormattedText(Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, 8.5, LabelBrush, dpi);
        dc.DrawText(ft, new Point(cx - ft.Width / 2, cy + r + 5));
    }
}
