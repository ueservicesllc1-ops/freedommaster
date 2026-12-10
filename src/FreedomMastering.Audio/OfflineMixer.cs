namespace FreedomMastering.Audio;

/// <summary>Deterministic offline render of the current mixer settings (no gain ramps, no device).</summary>
public static class OfflineMixer
{
    public static float[] Render(IReadOnlyList<StemChannel> channels)
    {
        if (channels.Count == 0) return [];
        var frames = channels.Max(c => c.Frames);
        var output = new float[frames * 2];
        var anySolo = channels.Any(c => c.Solo);

        foreach (var c in channels)
        {
            MixerEngine.ComputeGains(c, anySolo, out var gl, out var gr);
            if (gl == 0 && gr == 0) continue;
            var width = c.Width;
            var src = c.Samples;
            for (long i = 0; i < c.Frames; i++)
            {
                var l = src[i * 2]; var r = src[i * 2 + 1];
                if (width != 1f)
                {
                    var m = (l + r) * 0.5f; var s = (l - r) * 0.5f * width;
                    l = m + s; r = m - s;
                }
                output[i * 2] += l * gl;
                output[i * 2 + 1] += r * gr;
            }
        }
        return output;
    }

    /// <summary>Raw unity sum of all stems (0 dB, pan C, width 100%, ignoring mute/solo) for consistent A · ORIG comparison.</summary>
    public static float[] RenderRawUnity(IReadOnlyList<StemChannel> channels)
    {
        if (channels.Count == 0) return [];
        var frames = channels.Max(c => c.Frames);
        var output = new float[frames * 2];
        foreach (var c in channels)
        {
            var src = c.Samples;
            for (long i = 0; i < c.Frames; i++)
            {
                output[i * 2] += src[i * 2];
                output[i * 2 + 1] += src[i * 2 + 1];
            }
        }
        return output;
    }
}
