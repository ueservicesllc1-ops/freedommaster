namespace FreedomMastering.Audio.Dsp;

/// <summary>Double-precision RBJ Audio EQ Cookbook biquad filter (direct form II transposed).</summary>
public sealed class BiquadFilter
{
    private double _b0 = 1, _b1, _b2, _a1, _a2;
    private double _z1, _z2;

    public void Reset() { _z1 = _z2 = 0; }

    public double Process(double x)
    {
        var y = _b0 * x + _z1;
        _z1 = _b1 * x - _a1 * y + _z2;
        _z2 = _b2 * x - _a2 * y;
        return y;
    }

    public static BiquadFilter HighPass(double sampleRate, double freqHz, double q = 0.70710678)
    {
        var f = new BiquadFilter();
        var w0 = 2 * Math.PI * freqHz / sampleRate;
        var cos = Math.Cos(w0);
        var alpha = Math.Sin(w0) / (2 * q);
        var a0 = 1 + alpha;
        f._b0 = ((1 + cos) / 2) / a0;
        f._b1 = -(1 + cos) / a0;
        f._b2 = ((1 + cos) / 2) / a0;
        f._a1 = (-2 * cos) / a0;
        f._a2 = (1 - alpha) / a0;
        return f;
    }

    public static BiquadFilter LowPass(double sampleRate, double freqHz, double q = 0.70710678)
    {
        var f = new BiquadFilter();
        var w0 = 2 * Math.PI * freqHz / sampleRate;
        var cos = Math.Cos(w0);
        var alpha = Math.Sin(w0) / (2 * q);
        var a0 = 1 + alpha;
        f._b0 = ((1 - cos) / 2) / a0;
        f._b1 = (1 - cos) / a0;
        f._b2 = ((1 - cos) / 2) / a0;
        f._a1 = (-2 * cos) / a0;
        f._a2 = (1 - alpha) / a0;
        return f;
    }

    public static BiquadFilter Peaking(double sampleRate, double freqHz, double q, double gainDb)
    {
        var f = new BiquadFilter();
        if (Math.Abs(gainDb) < 0.01) return f;
        var a = Math.Pow(10, gainDb / 40.0);
        var w0 = 2 * Math.PI * freqHz / sampleRate;
        var cos = Math.Cos(w0);
        var alpha = Math.Sin(w0) / (2 * q);
        var a0 = 1 + alpha / a;
        f._b0 = (1 + alpha * a) / a0;
        f._b1 = (-2 * cos) / a0;
        f._b2 = (1 - alpha * a) / a0;
        f._a1 = (-2 * cos) / a0;
        f._a2 = (1 - alpha / a) / a0;
        return f;
    }

    public static BiquadFilter LowShelf(double sampleRate, double freqHz, double gainDb, double slope = 0.70710678)
    {
        var f = new BiquadFilter();
        if (Math.Abs(gainDb) < 0.01) return f;
        var a = Math.Pow(10, gainDb / 40.0);
        var w0 = 2 * Math.PI * freqHz / sampleRate;
        var cos = Math.Cos(w0);
        var alpha = Math.Sin(w0) / 2 * Math.Sqrt((a + 1 / a) * (1 / slope - 1) + 2);
        var twoSqrtAAlpha = 2 * Math.Sqrt(a) * alpha;
        var a0 = (a + 1) + (a - 1) * cos + twoSqrtAAlpha;
        f._b0 = (a * ((a + 1) - (a - 1) * cos + twoSqrtAAlpha)) / a0;
        f._b1 = (2 * a * ((a - 1) - (a + 1) * cos)) / a0;
        f._b2 = (a * ((a + 1) - (a - 1) * cos - twoSqrtAAlpha)) / a0;
        f._a1 = (-2 * ((a - 1) + (a + 1) * cos)) / a0;
        f._a2 = ((a + 1) + (a - 1) * cos - twoSqrtAAlpha) / a0;
        return f;
    }

    public static BiquadFilter HighShelf(double sampleRate, double freqHz, double gainDb, double slope = 0.70710678)
    {
        var f = new BiquadFilter();
        if (Math.Abs(gainDb) < 0.01) return f;
        var a = Math.Pow(10, gainDb / 40.0);
        var w0 = 2 * Math.PI * freqHz / sampleRate;
        var cos = Math.Cos(w0);
        var alpha = Math.Sin(w0) / 2 * Math.Sqrt((a + 1 / a) * (1 / slope - 1) + 2);
        var twoSqrtAAlpha = 2 * Math.Sqrt(a) * alpha;
        var a0 = (a + 1) - (a - 1) * cos + twoSqrtAAlpha;
        f._b0 = (a * ((a + 1) + (a - 1) * cos + twoSqrtAAlpha)) / a0;
        f._b1 = (-2 * a * ((a - 1) + (a + 1) * cos)) / a0;
        f._b2 = (a * ((a + 1) + (a - 1) * cos - twoSqrtAAlpha)) / a0;
        f._a1 = (2 * ((a - 1) - (a + 1) * cos)) / a0;
        f._a2 = ((a + 1) - (a - 1) * cos - twoSqrtAAlpha) / a0;
        return f;
    }
}
