namespace FreedomMastering.Audio.Mixing;

/// <summary>
/// Slow, bounded envelope-following Vocal Rider (±maxRangeDb, never pumps) that keeps lead vocals
/// riding cleanly on top of the backing track word-by-word.
/// </summary>
public static class VocalRider
{
    public static float[] ComputeGainCurve(
        StemChannel vocal,
        IReadOnlyList<StemChannel> backing,
        double maxRangeDb,
        out double minAppliedDb,
        out double maxAppliedDb,
        CancellationToken ct = default)
    {
        var frames = vocal.Frames;
        var curve = new float[frames];
        minAppliedDb = 0; maxAppliedDb = 0;
        if (frames == 0 || maxRangeDb <= 0.1)
        {
            Array.Fill(curve, 1f);
            return curve;
        }

        const double sr = MixerEngine.SampleRate;
        // Slow 250 ms RMS detector so words stay natural and never pump.
        var alpha = Math.Exp(-1.0 / (0.250 * sr));
        var gainSmooth = Math.Exp(-1.0 / (0.180 * sr));

        double vocSq = 0, backSq = 0;
        double curDb = 0;
        double minDb = 0, maxDb = 0;

        for (long i = 0; i < frames; i++)
        {
            if ((i & 0x7FFF) == 0) ct.ThrowIfCancellationRequested();

            var vl = vocal.Samples[i * 2];
            var vr = vocal.Samples[i * 2 + 1];
            var vEnergy = (vl * vl + vr * vr) * 0.5;
            vocSq = alpha * vocSq + (1 - alpha) * vEnergy;

            double bl = 0, br = 0;
            foreach (var b in backing)
            {
                if (i < b.Frames) { bl += b.Samples[i * 2]; br += b.Samples[i * 2 + 1]; }
            }
            var bEnergy = (bl * bl + br * br) * 0.5;
            backSq = alpha * backSq + (1 - alpha) * bEnergy;

            var vocDb = vocSq <= 1e-10 ? -90 : 10 * Math.Log10(vocSq);
            var backDb = backSq <= 1e-10 ? -90 : 10 * Math.Log10(backSq);

            // Only ride while the vocal is actually singing (> -45 dBFS); return smoothly to 0 dB in silence.
            double targetDb = 0;
            if (vocDb > -45 && backDb > -55)
            {
                // Keep vocal within a comfortable +1 dB pocket above the backing RMS, bounded to ±maxRangeDb.
                var desired = (backDb + 1.0) - vocDb;
                targetDb = Math.Clamp(desired * 0.45, -maxRangeDb, maxRangeDb);
            }

            curDb = gainSmooth * curDb + (1 - gainSmooth) * targetDb;
            if (curDb < minDb) minDb = curDb;
            if (curDb > maxDb) maxDb = curDb;
            curve[i] = (float)Math.Pow(10.0, curDb / 20.0);
        }

        minAppliedDb = minDb;
        maxAppliedDb = maxDb;
        return curve;
    }
}
