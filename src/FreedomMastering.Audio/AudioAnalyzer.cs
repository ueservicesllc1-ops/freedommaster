using System.Numerics;

namespace FreedomMastering.Audio;

public sealed record Measurements(
    double IntegratedLufs,
    double MaxShortTermLufs,
    double MaxMomentaryLufs,
    double LoudnessRangeLu,
    double SamplePeakDbfs,
    double TruePeakDbtp,
    double RmsDbfs,
    double CrestFactorDb,
    double StereoCorrelation,
    double SideToMidDb,
    IReadOnlyList<(string Band, double RelativeDb)> BandBalance,
    double DurationSeconds)
{
    public static readonly Measurements Empty = new(double.NegativeInfinity, double.NegativeInfinity,
        double.NegativeInfinity, 0, double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity,
        0, 0, double.NegativeInfinity, [], 0);
}

public static class AudioAnalyzer
{
    private static double Db(double lin) => lin <= 1e-12 ? double.NegativeInfinity : 20 * Math.Log10(lin);

    /// <summary>Offline measurement of interleaved stereo float audio at 48 kHz.</summary>
    public static Measurements Analyze(float[] stereo, CancellationToken ct = default)
    {
        var frames = stereo.Length / 2;
        if (frames == 0) return Measurements.Empty;

        var lm = new LoudnessMeter(keepHistory: true);
        var tp = new TruePeakMeter();
        const int chunk = 48000;
        for (var o = 0; o < stereo.Length; o += chunk * 2)
        {
            ct.ThrowIfCancellationRequested();
            var span = stereo.AsSpan(o, Math.Min(chunk * 2, stereo.Length - o));
            lm.Process(span);
            tp.Process(span);
        }

        double sumSq = 0, sumL = 0, sumR = 0, sumLR = 0, sumM = 0, sumS = 0;
        float peak = 0;
        for (var i = 0; i < frames; i++)
        {
            double l = stereo[i * 2], r = stereo[i * 2 + 1];
            sumSq += l * l + r * r;
            sumL += l * l; sumR += r * r; sumLR += l * r;
            var m = (l + r) * 0.5; var s = (l - r) * 0.5;
            sumM += m * m; sumS += s * s;
            peak = Math.Max(peak, Math.Max((float)Math.Abs(l), (float)Math.Abs(r)));
        }
        var rms = Math.Sqrt(sumSq / (2.0 * frames));
        var corr = sumL > 0 && sumR > 0 ? sumLR / Math.Sqrt(sumL * sumR) : 0;
        var rmsDb = Db(rms);
        var peakDb = Db(peak);

        return new Measurements(
            lm.IntegratedLufs(), lm.MaxShortTermLufs, lm.MaxMomentaryLufs, lm.LoudnessRange(),
            peakDb, tp.MaxDbtp, rmsDb, peakDb - rmsDb, corr,
            sumM > 0 ? 10 * Math.Log10(Math.Max(sumS, 1e-20) / sumM) : double.NegativeInfinity,
            BandBalance(stereo, ct), frames / (double)MixerEngine.SampleRate);
    }

    private static IReadOnlyList<(string, double)> BandBalance(float[] stereo, CancellationToken ct)
    {
        var frames = stereo.Length / 2;
        var mono = new float[Spectrum.FftSize];
        var work = new Complex[Spectrum.FftSize];
        var power = new double[Spectrum.FftSize / 2 + 1];
        var avg = new double[power.Length];
        var hop = Spectrum.FftSize * 2; // sparse hop keeps long files fast
        var count = 0;
        for (var start = 0; start + Spectrum.FftSize <= frames; start += hop)
        {
            ct.ThrowIfCancellationRequested();
            for (var i = 0; i < Spectrum.FftSize; i++) mono[i] = (stereo[(start + i) * 2] + stereo[(start + i) * 2 + 1]) * 0.5f;
            Spectrum.PowerSpectrum(mono, work, power);
            for (var k = 0; k < power.Length; k++) avg[k] += power[k];
            count++;
        }
        if (count == 0) return [];

        var binHz = MixerEngine.SampleRate / (double)Spectrum.FftSize;
        var energies = Spectrum.Bands.Select(b =>
        {
            double e = 0;
            for (var k = (int)Math.Ceiling(b.F0 / binHz); k < avg.Length && k * binHz < b.F1; k++) e += avg[k];
            return e;
        }).ToArray();
        var total = energies.Sum();
        if (total <= 0) return [];
        return Spectrum.Bands.Select((b, i) => (b.Name, 10 * Math.Log10(Math.Max(energies[i], 1e-20) / total))).ToList();
    }
}
