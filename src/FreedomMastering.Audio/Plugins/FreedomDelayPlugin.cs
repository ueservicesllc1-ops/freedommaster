using FreedomMastering.Audio.Dsp;

namespace FreedomMastering.Audio.Plugins;

/// <summary>
/// Clean Studio Slapback / Ping-Pong Delay (Waves H-Delay style) with 300 Hz HPF + 4.5 kHz LPF on wet repeats
/// so vocals/leads get polished studio depth without metallic reverb wash.
/// </summary>
public sealed class FreedomDelayPlugin : IAudioPlugin
{
    public string Name => "Freedom Studio Delay";
    public bool Bypass { get; set; }

    public double DelayLeftMs { get; set; } = 95.0;
    public double DelayRightMs { get; set; } = 135.0;
    public double Feedback { get; set; } = 0.22;
    public double WetMix { get; set; } = 0.0;

    public void Reset() { }

    public string DescribeSettings()
        => WetMix <= 0.005 ? "Dry (0%)" : $"Slap/Stereo {DelayLeftMs:0}/{DelayRightMs:0} ms, fb {Feedback * 100:0}%, wet {WetMix * 100:0}%";

    public void ProcessInPlace(float[] stereo, CancellationToken ct = default)
    {
        if (Bypass || WetMix <= 0.005 || stereo.Length == 0) return;

        const double sr = MixerEngine.SampleRate;
        var frames = stereo.Length / 2;
        var lenL = Math.Max(64, (int)(DelayLeftMs * 0.001 * sr));
        var lenR = Math.Max(64, (int)(DelayRightMs * 0.001 * sr));
        var bufL = new double[lenL];
        var bufR = new double[lenR];
        int iL = 0, iR = 0;

        var hpfL = BiquadFilter.HighPass(sr, 300); var lpfL = BiquadFilter.LowPass(sr, 4500);
        var hpfR = BiquadFilter.HighPass(sr, 300); var lpfR = BiquadFilter.LowPass(sr, 4500);
        var fb = Math.Clamp(Feedback, 0.0, 0.65);
        var wet = Math.Clamp(WetMix, 0.0, 0.35);

        for (var i = 0; i < frames; i++)
        {
            if ((i & 0x7FFF) == 0) ct.ThrowIfCancellationRequested();
            double inL = stereo[i * 2], inR = stereo[i * 2 + 1];

            var tapL = lpfL.Process(hpfL.Process(bufL[iL]));
            var tapR = lpfR.Process(hpfR.Process(bufR[iR]));

            bufL[iL] = inL + tapR * fb; // subtle cross-feedback
            bufR[iR] = inR + tapL * fb;

            if (++iL >= lenL) iL = 0;
            if (++iR >= lenR) iR = 0;

            stereo[i * 2] = (float)(inL + tapL * wet);
            stereo[i * 2 + 1] = (float)(inR + tapR * wet);
        }
    }
}
