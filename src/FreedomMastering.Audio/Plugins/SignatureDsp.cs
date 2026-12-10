using FreedomMastering.Audio.Dsp;

namespace FreedomMastering.Audio.Plugins;

/// <summary>
/// 4x oversampled asymmetric tube/tape saturator.
/// Oversampling prevents harsh digital aliasing harmonics, yielding warm, musical analog density.
/// </summary>
public sealed class AnalogSaturator4x
{
    private readonly BiquadFilter _aaL = BiquadFilter.LowPass(MixerEngine.SampleRate * 4, 19000, 0.7071);
    private readonly BiquadFilter _aaR = BiquadFilter.LowPass(MixerEngine.SampleRate * 4, 19000, 0.7071);
    private readonly BiquadFilter _dcL = BiquadFilter.HighPass(MixerEngine.SampleRate, 15, 0.7071);
    private readonly BiquadFilter _dcR = BiquadFilter.HighPass(MixerEngine.SampleRate, 15, 0.7071);
    private double _prevL, _prevR;

    public void ProcessInPlace(float[] stereo, double driveDb, double wetMix, CancellationToken ct = default)
    {
        if (wetMix <= 0.005 || stereo.Length == 0) return;
        var frames = stereo.Length / 2;
        var drive = Math.Pow(10.0, Math.Clamp(driveDb, -6, 18) / 20.0);
        var invNorm = 1.0 / Math.Tanh(Math.Max(1.0, drive));
        var wet = Math.Clamp(wetMix, 0.0, 1.0);
        var dry = 1.0 - wet;

        for (var i = 0; i < frames; i++)
        {
            if ((i & 0x7FFF) == 0) ct.ThrowIfCancellationRequested();
            double inL = stereo[i * 2], inR = stereo[i * 2 + 1];

            double satL = 0, satR = 0;
            // 4x linear upsample -> asymmetric tube curve -> anti-alias LPF -> decimate
            for (var k = 1; k <= 4; k++)
            {
                var frac = k * 0.25;
                var uL = (_prevL + (inL - _prevL) * frac) * drive;
                var uR = (_prevR + (inR - _prevR) * frac) * drive;

                // Subtle asymmetric bias adds warm even (2nd) harmonics like a vacuum tube stage.
                var nlL = (Math.Tanh(uL + 0.06 * uL * uL) - 0.06 * uL * uL * 0.15) * invNorm;
                var nlR = (Math.Tanh(uR + 0.06 * uR * uR) - 0.06 * uR * uR * 0.15) * invNorm;

                satL = _aaL.Process(nlL);
                satR = _aaR.Process(nlR);
            }

            _prevL = inL;
            _prevR = inR;

            satL = _dcL.Process(satL);
            satR = _dcR.Process(satR);

            stereo[i * 2] = (float)(inL * dry + satL * wet);
            stereo[i * 2 + 1] = (float)(inR * dry + satR * wet);
        }
    }
}

/// <summary>
/// Psychoacoustic Bass Harmonic Exciter (B72 / MaxxBass style):
/// generates clean 2nd & 3rd upper harmonics from sub-110 Hz fundamentals so bass translates on small speakers.
/// </summary>
public static class BassHarmonicExciter
{
    public static void ProcessInPlace(float[] stereo, double amount, CancellationToken ct = default)
    {
        if (amount <= 0.01 || stereo.Length == 0) return;
        const double sr = MixerEngine.SampleRate;
        var frames = stereo.Length / 2;

        var subLp1 = BiquadFilter.LowPass(sr, 110);
        var subLp2 = BiquadFilter.LowPass(sr, 110);
        var harmHp = BiquadFilter.HighPass(sr, 95);
        var harmLp = BiquadFilter.LowPass(sr, 280);
        var blend = Math.Clamp(amount, 0.0, 1.0) * 0.32;

        for (var i = 0; i < frames; i++)
        {
            if ((i & 0x7FFF) == 0) ct.ThrowIfCancellationRequested();
            double inL = stereo[i * 2], inR = stereo[i * 2 + 1];
            var mono = (inL + inR) * 0.5;
            var sub = subLp2.Process(subLp1.Process(mono));
            // Full-wave + soft cube generates clean 2nd and 3rd harmonics of the bass fundamental.
            var gen = Math.Abs(sub) * 0.75 + Math.Tanh(sub * 2.5) * 0.25;
            var harm = harmLp.Process(harmHp.Process(gen)) * blend;

            stereo[i * 2] = (float)(inL + harm);
            stereo[i * 2 + 1] = (float)(inR + harm);
        }
    }
}

/// <summary>
/// Dual-envelope Transient Shaper (DRM style) for drum punch & attack definition.
/// </summary>
public static class TransientShaper
{
    public static void ProcessInPlace(float[] stereo, double attackAmount, CancellationToken ct = default)
    {
        if (Math.Abs(attackAmount) <= 0.01 || stereo.Length == 0) return;
        const double sr = MixerEngine.SampleRate;
        var frames = stereo.Length / 2;

        var fastAtt = Math.Exp(-1.0 / (0.0025 * sr));
        var fastRel = Math.Exp(-1.0 / (0.025 * sr));
        var slowAtt = Math.Exp(-1.0 / (0.035 * sr));
        var slowRel = Math.Exp(-1.0 / (0.140 * sr));

        double fastEnv = 0, slowEnv = 0;
        var maxBoostDb = Math.Clamp(attackAmount, -1.0, 1.0) * 4.5;

        for (var i = 0; i < frames; i++)
        {
            if ((i & 0x7FFF) == 0) ct.ThrowIfCancellationRequested();
            double l = stereo[i * 2], r = stereo[i * 2 + 1];
            var det = Math.Max(Math.Abs(l), Math.Abs(r));

            fastEnv = det > fastEnv ? fastAtt * fastEnv + (1 - fastAtt) * det : fastRel * fastEnv + (1 - fastRel) * det;
            slowEnv = det > slowEnv ? slowAtt * slowEnv + (1 - slowAtt) * det : slowRel * slowEnv + (1 - slowRel) * det;

            var ratio = slowEnv > 1e-6 ? Math.Clamp((fastEnv - slowEnv) / slowEnv, 0.0, 1.0) : 0.0;
            var g = Math.Pow(10.0, (ratio * maxBoostDb) / 20.0);

            stereo[i * 2] = (float)(l * g);
            stereo[i * 2 + 1] = (float)(r * g);
        }
    }
}

/// <summary>
/// Dynamic Vocal De-Esser (VX1 style): attenuates harsh 5.5–9 kHz sibilance dynamically up to −5 dB.
/// </summary>
public static class VocalDeEsser
{
    public static void ProcessInPlace(float[] stereo, double amount, CancellationToken ct = default)
    {
        if (amount <= 0.01 || stereo.Length == 0) return;
        const double sr = MixerEngine.SampleRate;
        var frames = stereo.Length / 2;

        var detHp = BiquadFilter.HighPass(sr, 5500);
        var detLp = BiquadFilter.LowPass(sr, 9500);
        var sibCutL = BiquadFilter.Peaking(sr, 7000, 1.4, -5.0 * Math.Clamp(amount, 0, 1));
        var sibCutR = BiquadFilter.Peaking(sr, 7000, 1.4, -5.0 * Math.Clamp(amount, 0, 1));

        var att = Math.Exp(-1.0 / (0.002 * sr));
        var rel = Math.Exp(-1.0 / (0.045 * sr));
        double sibEnv = 0, fullEnv = 0;

        for (var i = 0; i < frames; i++)
        {
            if ((i & 0x7FFF) == 0) ct.ThrowIfCancellationRequested();
            double l = stereo[i * 2], r = stereo[i * 2 + 1];
            var mono = (l + r) * 0.5;
            var sib = Math.Abs(detLp.Process(detHp.Process(mono)));
            var full = Math.Abs(mono);

            sibEnv = sib > sibEnv ? att * sibEnv + (1 - att) * sib : rel * sibEnv + (1 - rel) * sib;
            fullEnv = full > fullEnv ? att * fullEnv + (1 - att) * full : rel * fullEnv + (1 - rel) * full;

            // Engage only when sibilant energy is a high fraction of total vocal energy.
            var frac = fullEnv > 1e-5 ? sibEnv / fullEnv : 0;
            var engage = Math.Clamp((frac - 0.18) * 3.5, 0.0, 1.0);

            var cutL = sibCutL.Process(l);
            var cutR = sibCutR.Process(r);

            stereo[i * 2] = (float)(l * (1 - engage) + cutL * engage);
            stereo[i * 2 + 1] = (float)(r * (1 - engage) + cutR * engage);
        }
    }
}

/// <summary>
/// Subtle Stereo Micro-Doubler (GTi style): adds polished studio width to mono guitars/keys without wash.
/// </summary>
public static class MicroDoubler
{
    public static void ProcessInPlace(float[] stereo, double wetMix, CancellationToken ct = default)
    {
        if (wetMix <= 0.01 || stereo.Length == 0) return;
        const double sr = MixerEngine.SampleRate;
        var frames = stereo.Length / 2;
        var lenL = (int)(0.014 * sr); // 14 ms
        var lenR = (int)(0.021 * sr); // 21 ms
        var bufL = new double[lenL];
        var bufR = new double[lenR];
        var hpL = BiquadFilter.HighPass(sr, 280);
        var hpR = BiquadFilter.HighPass(sr, 280);
        int iL = 0, iR = 0;
        var wet = Math.Clamp(wetMix, 0.0, 0.25);

        for (var i = 0; i < frames; i++)
        {
            if ((i & 0x7FFF) == 0) ct.ThrowIfCancellationRequested();
            double inL = stereo[i * 2], inR = stereo[i * 2 + 1];
            var dL = hpL.Process(bufL[iL]);
            var dR = hpR.Process(bufR[iR]);
            bufL[iL] = inL; bufR[iR] = inR;
            if (++iL >= lenL) iL = 0;
            if (++iR >= lenR) iR = 0;

            stereo[i * 2] = (float)(inL + dL * wet);
            stereo[i * 2 + 1] = (float)(inR + dR * wet);
        }
    }
}
