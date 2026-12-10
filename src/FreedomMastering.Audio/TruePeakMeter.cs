namespace FreedomMastering.Audio;

/// <summary>True-peak detector: 4x oversampling with a 48-tap windowed-sinc polyphase interpolator (BS.1770-4 Annex 2 style).</summary>
public sealed class TruePeakMeter
{
    private const int Phases = 4, Taps = 48, PerPhase = Taps / Phases; // 12
    private static readonly float[][] Coef = BuildCoefficients();

    private readonly float[][] _hist = [new float[PerPhase], new float[PerPhase]];

    public float MaxPeak { get; private set; }
    public double MaxDbtp => MaxPeak <= 0 ? double.NegativeInfinity : 20 * Math.Log10(MaxPeak);

    private static float[][] BuildCoefficients()
    {
        var h = new double[Taps];
        for (var n = 0; n < Taps; n++)
        {
            var x = (n - 24) / 4.0;
            var sinc = Math.Abs(x) < 1e-12 ? 1.0 : Math.Sin(Math.PI * x) / (Math.PI * x);
            var w = 0.5 * (1 + Math.Cos(Math.PI * (n - 24) / 24.0)); // Hann, zero at n=0
            h[n] = sinc * w;
        }
        var c = new float[Phases][];
        for (var p = 0; p < Phases; p++)
        {
            c[p] = new float[PerPhase];
            double sum = 0;
            for (var k = 0; k < PerPhase; k++) sum += h[Phases * k + p];
            for (var k = 0; k < PerPhase; k++) c[p][k] = (float)(h[Phases * k + p] / sum); // unity DC gain per phase
        }
        return c;
    }

    public void Process(ReadOnlySpan<float> interleaved)
    {
        var max = MaxPeak;
        for (var i = 0; i + 1 < interleaved.Length; i += 2)
        {
            for (var ch = 0; ch < 2; ch++)
            {
                var hist = _hist[ch];
                Array.Copy(hist, 0, hist, 1, PerPhase - 1);
                hist[0] = interleaved[i + ch];
                for (var p = 0; p < Phases; p++)
                {
                    var cp = Coef[p];
                    float s = 0;
                    for (var k = 0; k < PerPhase; k++) s += cp[k] * hist[k];
                    var a = Math.Abs(s);
                    if (a > max) max = a;
                }
            }
        }
        MaxPeak = max;
    }

    public void Reset() { MaxPeak = 0; foreach (var h in _hist) Array.Clear(h); }
}
