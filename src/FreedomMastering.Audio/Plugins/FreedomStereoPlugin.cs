using FreedomMastering.Audio.Dsp;

namespace FreedomMastering.Audio.Plugins;

/// <summary>
/// Phase-coherent Stereo Imager & Mono-Bass (Waves S1 / Ozone Imager style).
/// Splits L and R identically with Linkwitz-Riley LR4 crossover at MonoBassHz so LOW band and HIGH band
/// have matching phase before collapsing LOW to mono — ZERO comb-filtering or hollow bass!
/// </summary>
public sealed class FreedomStereoPlugin : IAudioPlugin
{
    public string Name => "Freedom Stereo Imager";
    public bool Bypass { get; set; }

    /// <summary>Frequencies below this are summed cleanly to mono (0 = disabled).</summary>
    public double MonoBassHz { get; set; } = 110.0;
    /// <summary>Stereo width above MonoBassHz (1.0 = unchanged, 0.8..1.25).</summary>
    public double Width { get; set; } = 1.0;

    public void Reset() { }

    public string DescribeSettings()
    {
        var parts = new List<string>();
        if (MonoBassHz >= 40) parts.Add($"Phase-coherent mono-bass < {MonoBassHz:0} Hz");
        if (Math.Abs(Width - 1.0) >= 0.02) parts.Add($"Width {Width * 100:0}%");
        return parts.Count == 0 ? "Bypassed (no stereo change)" : string.Join(", ", parts);
    }

    public void ProcessInPlace(float[] stereo, CancellationToken ct = default)
    {
        if (Bypass || stereo.Length == 0) return;
        if (MonoBassHz < 40 && Math.Abs(Width - 1.0) < 0.005) return;

        const double sr = MixerEngine.SampleRate;
        var frames = stereo.Length / 2;

        if (MonoBassHz < 40)
        {
            for (var i = 0; i < frames; i++)
            {
                var l = stereo[i * 2]; var r = stereo[i * 2 + 1];
                var m = (l + r) * 0.5; var s = (l - r) * 0.5 * Width;
                stereo[i * 2] = (float)(m + s);
                stereo[i * 2 + 1] = (float)(m - s);
            }
            return;
        }

        // Identical LR4 crossover on L and R guarantees zero phase mismatch between Mid and Side!
        var lp1L = BiquadFilter.LowPass(sr, MonoBassHz); var lp2L = BiquadFilter.LowPass(sr, MonoBassHz);
        var lp1R = BiquadFilter.LowPass(sr, MonoBassHz); var lp2R = BiquadFilter.LowPass(sr, MonoBassHz);
        var hp1L = BiquadFilter.HighPass(sr, MonoBassHz); var hp2L = BiquadFilter.HighPass(sr, MonoBassHz);
        var hp1R = BiquadFilter.HighPass(sr, MonoBassHz); var hp2R = BiquadFilter.HighPass(sr, MonoBassHz);

        for (var i = 0; i < frames; i++)
        {
            if ((i & 0x7FFF) == 0) ct.ThrowIfCancellationRequested();
            double inL = stereo[i * 2], inR = stereo[i * 2 + 1];

            var lLow = lp2L.Process(lp1L.Process(inL));
            var rLow = lp2R.Process(lp1R.Process(inR));
            var monoLow = (lLow + rLow) * 0.5; // strictly mono, phase-aligned with high band!

            var lHi = hp2L.Process(hp1L.Process(inL));
            var rHi = hp2R.Process(hp1R.Process(inR));
            var midHi = (lHi + rHi) * 0.5;
            var sideHi = (lHi - rHi) * 0.5 * Width;

            stereo[i * 2] = (float)(monoLow + midHi + sideHi);
            stereo[i * 2 + 1] = (float)(monoLow + midHi - sideHi);
        }
    }
}
