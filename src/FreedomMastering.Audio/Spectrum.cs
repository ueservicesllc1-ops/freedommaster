using System.Numerics;

namespace FreedomMastering.Audio;

public static class Spectrum
{
    public const int FftSize = 4096;
    private static readonly double[] Hann = Enumerable.Range(0, FftSize)
        .Select(i => 0.5 * (1 - Math.Cos(2 * Math.PI * i / FftSize))).ToArray();

    /// <summary>In-place radix-2 FFT.</summary>
    public static void Fft(Complex[] a)
    {
        var n = a.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (a[i], a[j]) = (a[j], a[i]);
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            var ang = -2 * Math.PI / len;
            var wl = new Complex(Math.Cos(ang), Math.Sin(ang));
            for (var i = 0; i < n; i += len)
            {
                var w = Complex.One;
                for (var k = 0; k < len / 2; k++)
                {
                    var u = a[i + k]; var v = a[i + k + len / 2] * w;
                    a[i + k] = u + v; a[i + k + len / 2] = u - v;
                    w *= wl;
                }
            }
        }
    }

    /// <summary>Power spectrum (|X|^2, bins 0..N/2) of one Hann-windowed frame.</summary>
    public static void PowerSpectrum(ReadOnlySpan<float> frame, Complex[] work, double[] power)
    {
        for (var i = 0; i < FftSize; i++) work[i] = new Complex(i < frame.Length ? frame[i] * Hann[i] : 0, 0);
        Fft(work);
        for (var k = 0; k <= FftSize / 2; k++) power[k] = work[k].Real * work[k].Real + work[k].Imaginary * work[k].Imaginary;
    }

    /// <summary>Log-spaced display bands (dBFS, a full-scale sine reads 0 dB) between 30 Hz and 18 kHz.</summary>
    public static void DisplayBands(double[] power, double[] bandsDb, int sampleRate = MixerEngine.SampleRate)
    {
        var n = bandsDb.Length;
        var binHz = sampleRate / (double)FftSize;
        const double lo = 30, hi = 18000;
        for (var b = 0; b < n; b++)
        {
            var f0 = lo * Math.Pow(hi / lo, b / (double)n);
            var f1 = lo * Math.Pow(hi / lo, (b + 1) / (double)n);
            var k0 = (int)Math.Floor(f0 / binHz);
            var k1 = Math.Max(k0, (int)Math.Floor(f1 / binHz));
            double peak = 0;
            for (var k = k0; k <= k1 && k < power.Length; k++) peak = Math.Max(peak, power[k]);
            var amp = Math.Sqrt(peak) * 4.0 / FftSize; // Hann coherent gain 0.5 → A*N/4
            bandsDb[b] = amp <= 1e-9 ? -120 : 20 * Math.Log10(amp);
        }
    }

    public static readonly (string Name, double F0, double F1)[] Bands =
    [
        ("Sub", 20, 60), ("Low", 60, 250), ("Low-mid", 250, 500), ("Mid", 500, 2000),
        ("High-mid", 2000, 6000), ("High", 6000, 12000), ("Air", 12000, 20000),
    ];
}
