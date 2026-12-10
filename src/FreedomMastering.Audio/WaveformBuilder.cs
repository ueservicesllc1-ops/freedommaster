namespace FreedomMastering.Audio;

public static class WaveformBuilder
{
    /// <summary>Min/max envelope of the unity sum of all channels, as [min0,max0,min1,max1,...].</summary>
    public static float[] Build(IReadOnlyList<StemChannel> channels, int buckets)
    {
        var result = new float[buckets * 2];
        if (channels.Count == 0) return result;
        var frames = channels.Max(c => c.Frames);
        if (frames == 0) return result;
        var per = Math.Max(1.0, frames / (double)buckets);

        for (var b = 0; b < buckets; b++)
        {
            long start = (long)(b * per), end = Math.Min(frames, (long)((b + 1) * per));
            var step = Math.Max(1, (int)((end - start) / 64)); // sample ≤64 points per bucket
            float min = 0, max = 0;
            for (var f = start; f < end; f += step)
            {
                float v = 0;
                foreach (var c in channels)
                    if (f < c.Frames) v += (c.Samples[f * 2] + c.Samples[f * 2 + 1]) * 0.5f;
                if (v < min) min = v; if (v > max) max = v;
            }
            result[b * 2] = min; result[b * 2 + 1] = max;
        }
        return result;
    }

    /// <summary>Min/max envelope directly from a rendered stereo buffer (MIX or MASTER).</summary>
    public static float[] BuildFromStereo(float[] interleavedStereo, int buckets)
    {
        var result = new float[buckets * 2];
        var frames = interleavedStereo.Length / 2;
        if (frames == 0) return result;
        var per = Math.Max(1.0, frames / (double)buckets);

        for (var b = 0; b < buckets; b++)
        {
            long start = (long)(b * per), end = Math.Min(frames, (long)((b + 1) * per));
            var step = Math.Max(1, (int)((end - start) / 64));
            float min = 0, max = 0;
            for (var f = start; f < end; f += step)
            {
                var v = (interleavedStereo[f * 2] + interleavedStereo[f * 2 + 1]) * 0.5f;
                if (v < min) min = v;
                if (v > max) max = v;
            }
            result[b * 2] = min;
            result[b * 2 + 1] = max;
        }
        return result;
    }
}
