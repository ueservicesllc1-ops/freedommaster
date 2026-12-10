using System.Numerics;

namespace FreedomMastering.Audio.Dsp;

/// <summary>
/// 10-band ISO octave Reference EQ Matcher (Ozone Master Assistant style):
/// measures fine spectral balance of a commercial reference track vs the user's mix,
/// computes a smooth, bounded (±4.5 dB) matching curve with zero narrow ringing,
/// and applies it in real time (0 ms) and offline bounce for 100% parity.
/// </summary>
public sealed record ReferenceEqCurve(
    string ReferenceName,
    double[] BandFreqsHz,
    double[] CorrectionDb)
{
    public static readonly double[] OctaveFreqs = [32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

    public static ReferenceEqCurve Compute(float[] mixStereo, float[] refStereo, string refName, CancellationToken ct = default)
    {
        var mixSpec = MeasureOctaveBands(mixStereo, ct);
        var refSpec = MeasureOctaveBands(refStereo, ct);

        var raw = new double[OctaveFreqs.Length];
        for (var i = 0; i < OctaveFreqs.Length; i++)
            raw[i] = Math.Clamp((refSpec[i] - mixSpec[i]) * 0.65, -4.5, 4.5);

        // 3-tap binomial smoothing (0.25, 0.5, 0.25) so the matching curve is always wide, musical, and never resonant.
        var smooth = new double[OctaveFreqs.Length];
        for (var i = 0; i < OctaveFreqs.Length; i++)
        {
            var prev = i > 0 ? raw[i - 1] : raw[i];
            var next = i < OctaveFreqs.Length - 1 ? raw[i + 1] : raw[i];
            smooth[i] = Math.Round(Math.Clamp(0.25 * prev + 0.50 * raw[i] + 0.25 * next, -4.5, 4.5), 2);
        }

        // Remove average DC tilt so EQ matching preserves overall loudness.
        var mean = smooth.Average();
        for (var i = 0; i < smooth.Length; i++)
            smooth[i] = Math.Round(Math.Clamp(smooth[i] - mean, -4.5, 4.5), 2);

        return new ReferenceEqCurve(refName, OctaveFreqs, smooth);
    }

    private static double[] MeasureOctaveBands(float[] stereo, CancellationToken ct)
    {
        var frames = stereo.Length / 2;
        var res = new double[OctaveFreqs.Length];
        if (frames < Spectrum.FftSize) return res;

        var mono = new float[Spectrum.FftSize];
        var work = new Complex[Spectrum.FftSize];
        var power = new double[Spectrum.FftSize / 2 + 1];
        var avg = new double[power.Length];
        var hop = Spectrum.FftSize * 2;
        var count = 0;

        for (var start = 0; start + Spectrum.FftSize <= frames; start += hop)
        {
            ct.ThrowIfCancellationRequested();
            for (var i = 0; i < Spectrum.FftSize; i++)
                mono[i] = (stereo[(start + i) * 2] + stereo[(start + i) * 2 + 1]) * 0.5f;
            Spectrum.PowerSpectrum(mono, work, power);
            for (var k = 0; k < power.Length; k++) avg[k] += power[k];
            count++;
        }
        if (count == 0) return res;

        var binHz = MixerEngine.SampleRate / (double)Spectrum.FftSize;
        var energies = new double[OctaveFreqs.Length];
        for (var b = 0; b < OctaveFreqs.Length; b++)
        {
            var f0 = OctaveFreqs[b] / 1.4142;
            var f1 = OctaveFreqs[b] * 1.4142;
            double e = 0;
            for (var k = Math.Max(1, (int)Math.Floor(f0 / binHz)); k < avg.Length && k * binHz <= f1; k++)
                e += avg[k];
            energies[b] = e;
        }
        var total = energies.Sum();
        if (total <= 0) return res;

        for (var b = 0; b < OctaveFreqs.Length; b++)
            res[b] = 10.0 * Math.Log10(Math.Max(energies[b], 1e-20) / total);

        return res;
    }

    public string Summary()
        => $"Ref EQ Match ({ReferenceName}): " + string.Join(", ",
            BandFreqsHz.Zip(CorrectionDb).Where(x => Math.Abs(x.Second) >= 0.4)
                .Select(x => $"{(x.First >= 1000 ? $"{x.First / 1000:0}k" : $"{x.First:0}")}:{x.Second:+0.0;-0.0}dB"));
}
