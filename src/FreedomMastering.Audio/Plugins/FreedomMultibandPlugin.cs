using FreedomMastering.Audio.Dsp;

namespace FreedomMastering.Audio.Plugins;

/// <summary>
/// Phase-coherent 3-band Linkwitz-Riley (LR4) Mastering Multiband Compressor (Waves LinMB/C4 style).
/// Splits Low (<140 Hz), Mid (140 Hz – 3.5 kHz), and High (>3.5 kHz) so lows stay tight and highs stay smooth
/// without pumping the entire mix.
/// </summary>
public sealed class FreedomMultibandPlugin : IAudioPlugin
{
    public string Name => "Freedom Multiband-3";
    public bool Bypass { get; set; }

    public double LowCrossHz { get; set; } = 140.0;
    public double HighCrossHz { get; set; } = 3500.0;

    public double LowThreshDb { get; set; } = -18.0;
    public double LowRatio { get; set; } = 2.0;
    public double MidThreshDb { get; set; } = -17.0;
    public double MidRatio { get; set; } = 1.6;
    public double HighThreshDb { get; set; } = -20.0;
    public double HighRatio { get; set; } = 1.8;

    public double MaxGrLowDb { get; private set; }
    public double MaxGrMidDb { get; private set; }
    public double MaxGrHighDb { get; private set; }

    public void Reset() { MaxGrLowDb = MaxGrMidDb = MaxGrHighDb = 0; }

    public string DescribeSettings()
        => $"3-band LR4 @ {LowCrossHz:0}/{HighCrossHz:0} Hz (GR: L −{MaxGrLowDb:0.1}, M −{MaxGrMidDb:0.1}, H −{MaxGrHighDb:0.1} dB)";

    public void ProcessInPlace(float[] stereo, CancellationToken ct = default)
    {
        Reset();
        if (Bypass || stereo.Length == 0) return;

        const double sr = MixerEngine.SampleRate;
        var frames = stereo.Length / 2;

        // LR4 = two cascaded Butterworth 2nd-order filters (flat magnitude sum, phase-aligned).
        var lp1L = BiquadFilter.LowPass(sr, LowCrossHz); var lp2L = BiquadFilter.LowPass(sr, LowCrossHz);
        var lp1R = BiquadFilter.LowPass(sr, LowCrossHz); var lp2R = BiquadFilter.LowPass(sr, LowCrossHz);
        var hp1L = BiquadFilter.HighPass(sr, LowCrossHz); var hp2L = BiquadFilter.HighPass(sr, LowCrossHz);
        var hp1R = BiquadFilter.HighPass(sr, LowCrossHz); var hp2R = BiquadFilter.HighPass(sr, LowCrossHz);

        var lp3L = BiquadFilter.LowPass(sr, HighCrossHz); var lp4L = BiquadFilter.LowPass(sr, HighCrossHz);
        var lp3R = BiquadFilter.LowPass(sr, HighCrossHz); var lp4R = BiquadFilter.LowPass(sr, HighCrossHz);
        var hp3L = BiquadFilter.HighPass(sr, HighCrossHz); var hp4L = BiquadFilter.HighPass(sr, HighCrossHz);
        var hp3R = BiquadFilter.HighPass(sr, HighCrossHz); var hp4R = BiquadFilter.HighPass(sr, HighCrossHz);

        var bandLow = new BandComp(LowThreshDb, LowRatio, 25, 160, sr);
        var bandMid = new BandComp(MidThreshDb, MidRatio, 15, 120, sr);
        var bandHigh = new BandComp(HighThreshDb, HighRatio, 8, 80, sr);

        for (var i = 0; i < frames; i++)
        {
            if ((i & 0x7FFF) == 0) ct.ThrowIfCancellationRequested();
            double inL = stereo[i * 2], inR = stereo[i * 2 + 1];

            var lLow = lp2L.Process(lp1L.Process(inL));
            var rLow = lp2R.Process(lp1R.Process(inR));
            var lRest = hp2L.Process(hp1L.Process(inL));
            var rRest = hp2R.Process(hp1R.Process(inR));

            var lMid = lp4L.Process(lp3L.Process(lRest));
            var rMid = lp4R.Process(lp3R.Process(rRest));
            var lHigh = hp4L.Process(hp3L.Process(lRest));
            var rHigh = hp4R.Process(hp3R.Process(rRest));

            bandLow.Process(ref lLow, ref rLow);
            bandMid.Process(ref lMid, ref rMid);
            bandHigh.Process(ref lHigh, ref rHigh);

            stereo[i * 2] = (float)(lLow + lMid + lHigh);
            stereo[i * 2 + 1] = (float)(rLow + rMid + rHigh);
        }

        MaxGrLowDb = bandLow.MaxGrDb;
        MaxGrMidDb = bandMid.MaxGrDb;
        MaxGrHighDb = bandHigh.MaxGrDb;
    }

    private sealed class BandComp(double threshDb, double ratio, double attMs, double relMs, double sr)
    {
        private readonly double _att = Math.Exp(-1.0 / (attMs * 0.001 * sr));
        private readonly double _rel = Math.Exp(-1.0 / (relMs * 0.001 * sr));
        private double _envDb = -90.0;
        public double MaxGrDb { get; private set; }

        public void Process(ref double l, ref double r)
        {
            if (ratio <= 1.01) return;
            var det = Math.Max(Math.Abs(l), Math.Abs(r));
            var db = det <= 1e-9 ? -90.0 : 20.0 * Math.Log10(det);
            _envDb = db > _envDb ? _att * _envDb + (1 - _att) * db : _rel * _envDb + (1 - _rel) * db;
            var over = _envDb - threshDb;
            if (over > 0)
            {
                // Soft-knee capped at 3.5 dB per band so mastering stays musical and transparent.
                var gr = Math.Min(3.5, over * (1.0 - 1.0 / ratio));
                if (gr > MaxGrDb) MaxGrDb = gr;
                var g = Math.Pow(10.0, -gr / 20.0);
                l *= g; r *= g;
            }
        }
    }
}
