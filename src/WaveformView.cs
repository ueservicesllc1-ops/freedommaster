using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace FreedomMastering.App;

/// <summary>
/// Draws a min/max waveform envelope with a playhead and mode badge (ORIG / MIX / MASTER).
/// Uses true amplitude scaling (relative to 0 dBFS, with gentle floor boost only for very quiet tracks)
/// so switching ORIG -> MIX -> MASTER visually shows the real loudness and dynamic density change!
/// </summary>
public sealed class WaveformView : FrameworkElement
{
    private float[] _peaks = [];
    private double _position;
    private double _loopStart = -1, _loopEnd = -1;
    private bool _draggingLoop;
    private string _modeBadge = "ORIG";
    private Color _waveColor = Color.FromRgb(0xB8, 0x86, 0x36);

    public event Action<double>? SeekRequested;
    public event Action<double, double>? LoopRegionChanged;

    public string Placeholder { get; set; } = "";

    public void ClearLoopRegion() { _loopStart = _loopEnd = -1; InvalidateVisual(); }

    public void SetPeaks(float[] peaks, string modeBadge = "ORIG", Color? waveColor = null)
    {
        _peaks = peaks;
        _modeBadge = modeBadge;
        if (waveColor is Color c) _waveColor = c;
        InvalidateVisual();
    }

    /// <summary>Playhead position, 0..1.</summary>
    public void SetPosition(double fraction)
    {
        if (Math.Abs(fraction - _position) < 0.0003) return;
        _position = fraction;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (ActualWidth > 0 && _peaks.Length > 0)
            SeekRequested?.Invoke(Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1));
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        if (ActualWidth <= 0 || _peaks.Length == 0) return;
        if (e.ClickCount == 2)
        {
            _loopStart = _loopEnd = -1;
            InvalidateVisual();
            LoopRegionChanged?.Invoke(-1, -1);
            return;
        }
        _draggingLoop = true;
        _loopStart = _loopEnd = Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1);
        CaptureMouse();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_draggingLoop || ActualWidth <= 0) return;
        _loopEnd = Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1);
        InvalidateVisual();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (!_draggingLoop) return;
        _draggingLoop = false;
        ReleaseMouseCapture();
        if (Math.Abs(_loopEnd - _loopStart) < 0.01)
        {
            _loopStart = _loopEnd = -1;
            LoopRegionChanged?.Invoke(-1, -1);
        }
        else
        {
            var a = Math.Min(_loopStart, _loopEnd);
            var b = Math.Max(_loopStart, _loopEnd);
            _loopStart = a; _loopEnd = b;
            LoopRegionChanged?.Invoke(a, b);
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x0B, 0x0C, 0x0E)), null, new Rect(0, 0, w, h));

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_peaks.Length == 0)
        {
            var ft = new FormattedText(Placeholder, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 12, new SolidColorBrush(Color.FromRgb(0x4C, 0x52, 0x58)), dpi);
            dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
            return;
        }

        var buckets = _peaks.Length / 2;
        var mid = h / 2;
        var amp = h / 2 * 0.92;

        // True-amplitude scaling (0 dBFS = full height; cap only if sum exceeds 1.0)
        // so ORIG, MIX and MASTER visually show real level & dynamic density differences!
        float peakMax = 1.0f;
        foreach (var p in _peaks) peakMax = Math.Max(peakMax, Math.Abs(p));
        var scale = amp / peakMax;

        // Subtle center zero-line
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)), 1), new Point(0, mid), new Point(w, mid));

        var pen = new Pen(new SolidColorBrush(_waveColor), 1);
        for (var x = 0; x < (int)w; x++)
        {
            var b = Math.Min(buckets - 1, (int)(x / w * buckets));
            var min = _peaks[b * 2]; var max = _peaks[b * 2 + 1];
            dc.DrawLine(pen, new Point(x + 0.5, mid - max * scale), new Point(x + 0.5, mid - min * scale - 1));
        }

        // A-B Loop Region bracket highlight (right-click drag to set, double right-click to clear)
        if (_loopStart >= 0 && _loopEnd > _loopStart + 0.005)
        {
            var x1 = _loopStart * w;
            var x2 = _loopEnd * w;
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x32, 0xF0, 0xA0, 0x2E)), null, new Rect(x1, 0, x2 - x1, h));
            var loopPen = new Pen(new SolidColorBrush(Color.FromRgb(0xF0, 0xA0, 0x2E)), 1.5);
            dc.DrawLine(loopPen, new Point(x1, 0), new Point(x1, h));
            dc.DrawLine(loopPen, new Point(x2, 0), new Point(x2, h));
        }

        // Playhead + played region tint
        var px = _position * w;
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)), null, new Rect(0, 0, px, h));
        dc.DrawLine(new Pen(Brushes.White, 1.5), new Point(px, 0), new Point(px, h));

        // Mode badge (ORIG / MIX / MASTER) in top-left corner
        var badgeFt = new FormattedText(_modeBadge, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            9.5, new SolidColorBrush(_waveColor), dpi);
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xCC, 0x10, 0x12, 0x15)),
            new Pen(new SolidColorBrush(_waveColor), 1),
            new Rect(6, 5, badgeFt.Width + 12, badgeFt.Height + 4));
        dc.DrawText(badgeFt, new Point(12, 7));
    }
}
