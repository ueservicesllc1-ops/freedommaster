using FreedomMastering.Audio.Dsp;

namespace FreedomMastering.Audio.Tools;

public sealed record CleanStemReport(
    string StemName,
    double RemovedDcOffsetDb,
    double GatedPercent,
    double PeakBeforeDbfs,
    double PeakAfterDbfs);

/// <summary>
/// Non-destructive stem cleaner: removes DC offset, filters sub-25 Hz rumble, and gently gates
/// silent gaps (below -52 dBFS) with smooth 15 ms attack / 120 ms release to reduce mic bleed & hiss.
/// </summary>
public static class StemCleaner
{
    public static (StemChannel Cleaned, CleanStemReport Report) Clean(
        StemChannel source,
        string stemName,
        double gateThresholdDb = -52.0,
        CancellationToken ct = default)
    {
        var frames = source.Frames;
        if (frames == 0)
            return (source, new CleanStemReport(stemName, -120, 0, -120, -120));

        // 1. Measure DC offset and peak before.
        double sumL = 0, sumR = 0;
        float pkBefore = 0;
        for (long i = 0; i < frames; i++)
        {
            var l = source.Samples[i * 2];
            var r = source.Samples[i * 2 + 1];
            sumL += l; sumR += r;
            pkBefore = Math.Max(pkBefore, Math.Max(Math.Abs(l), Math.Abs(r)));
        }
        var dcL = sumL / frames;
        var dcR = sumR / frames;
        var dcMag = Math.Max(Math.Abs(dcL), Math.Abs(dcR));

        // 2. DC removal + 25 Hz HPF + smooth noise gate.
        var dst = new float[source.Samples.Length];
        const double sr = MixerEngine.SampleRate;
        var hpfL = BiquadFilter.HighPass(sr, 25.0);
        var hpfR = BiquadFilter.HighPass(sr, 25.0);

        var envAtt = Math.Exp(-1.0 / (0.008 * sr));
        var envRel = Math.Exp(-1.0 / (0.080 * sr));
        var gateAtt = Math.Exp(-1.0 / (0.015 * sr));
        var gateRel = Math.Exp(-1.0 / (0.120 * sr));
        var threshLin = Math.Pow(10.0, gateThresholdDb / 20.0);

        double env = 0;
        double gateGain = 1.0;
        long gatedFrames = 0;
        float pkAfter = 0;

        for (long i = 0; i < frames; i++)
        {
            if ((i & 0x7FFF) == 0) ct.ThrowIfCancellationRequested();

            var l = hpfL.Process(source.Samples[i * 2] - dcL);
            var r = hpfR.Process(source.Samples[i * 2 + 1] - dcR);

            var level = Math.Max(Math.Abs(l), Math.Abs(r));
            env = level > env ? envAtt * env + (1 - envAtt) * level : envRel * env + (1 - envRel) * level;

            var targetGate = env >= threshLin ? 1.0 : 0.05; // -26 dB floor (natural, never dead digital mute)
            gateGain = targetGate > gateGain
                ? gateAtt * gateGain + (1 - gateAtt) * targetGate
                : gateRel * gateGain + (1 - gateRel) * targetGate;
            if (gateGain < 0.3) gatedFrames++;

            var ol = (float)(l * gateGain);
            var or = (float)(r * gateGain);
            dst[i * 2] = ol;
            dst[i * 2 + 1] = or;
            pkAfter = Math.Max(pkAfter, Math.Max(Math.Abs(ol), Math.Abs(or)));
        }

        var cleaned = new StemChannel(source.Path, dst)
        {
            GainDb = source.GainDb,
            Pan = source.Pan,
            Width = source.Width,
            Muted = source.Muted,
            Solo = source.Solo,
        };

        static double Db(double v) => v <= 1e-9 ? -120 : 20 * Math.Log10(v);
        var report = new CleanStemReport(
            stemName,
            Math.Round(Db(dcMag), 1),
            Math.Round(100.0 * gatedFrames / frames, 1),
            Math.Round(Db(pkBefore), 1),
            Math.Round(Db(pkAfter), 1));

        return (cleaned, report);
    }
}
