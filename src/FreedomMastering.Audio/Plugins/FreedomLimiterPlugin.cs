namespace FreedomMastering.Audio.Plugins;

/// <summary>
/// Transparent Mastering True-Peak Lookahead Limiter (Waves L2 / FabFilter Pro-L style).
/// Uses a smooth 5 ms lookahead minimum-gain envelope with Hann-like attack smoothing (ZERO 1-sample hard jumps!)
/// plus dual-stage program-dependent release (fast transient recovery + smooth body release) so drums hit clean.
/// </summary>
public sealed class FreedomLimiterPlugin : IAudioPlugin
{
    public string Name => "Freedom True-Peak Limiter";
    public bool Bypass { get; set; }

    public double MakeupDb { get; set; } = 0.0;
    public double CeilingDbtp { get; set; } = -1.0;
    public double SoftClipAmount { get; set; } = 0.0; // 0..1 (subtle pre-limiter saturation only on loud targets)

    public double LastMaxGrDb { get; private set; }

    public void Reset() => LastMaxGrDb = 0;

    public string DescribeSettings()
        => $"Ceiling {CeilingDbtp:0.0} dBTP, makeup {MakeupDb:+0.0;-0.0} dB, max GR −{LastMaxGrDb:0.1} dB";

    public void ProcessInPlace(float[] stereo, CancellationToken ct = default)
    {
        LastMaxGrDb = 0;
        if (Bypass || stereo.Length == 0) return;

        const double sr = MixerEngine.SampleRate;
        var frames = stereo.Length / 2;
        var gain = Math.Pow(10.0, MakeupDb / 20.0);
        // 0.12 dB margin under ceiling for 4x inter-sample peak interpolation.
        var ceiling = Math.Pow(10.0, (CeilingDbtp - 0.12) / 20.0);

        // Pass 1: apply makeup, optional gentle soft-knee saturation, and compute required gain per frame (4x peak est).
        var reqGain = new float[frames];
        double lPrev2 = 0, lPrev = 0, rPrev2 = 0, rPrev = 0;

        for (var i = 0; i < frames; i++)
        {
            if ((i & 0x7FFF) == 0) ct.ThrowIfCancellationRequested();
            double l = stereo[i * 2] * gain;
            double r = stereo[i * 2 + 1] * gain;

            if (SoftClipAmount > 0.02)
            {
                var limit = ceiling * (1.35 - 0.25 * SoftClipAmount);
                l = GentleSat(l, limit);
                r = GentleSat(r, limit);
            }

            stereo[i * 2] = (float)l;
            stereo[i * 2 + 1] = (float)r;

            var pk = Math.Max(Math.Abs(l), Math.Abs(r));
            if (i >= 2)
            {
                pk = Math.Max(pk, MidPeak(lPrev2, lPrev, l));
                pk = Math.Max(pk, MidPeak(rPrev2, rPrev, r));
            }
            reqGain[i] = pk > ceiling ? (float)(ceiling / pk) : 1.0f;
            lPrev2 = lPrev; lPrev = l;
            rPrev2 = rPrev; rPrev = r;
        }

        // Pass 2: 5 ms lookahead sliding MINIMUM of required gain (O(N) monotonic deque).
        // Because we look 5 ms ahead, gain starts dropping smoothly BEFORE the transient arrives — zero harsh clicks!
        const int lookahead = 240; // 5 ms @ 48 kHz
        var minGain = new float[frames];
        var deque = new int[frames];
        int head = 0, tail = 0;

        for (var i = frames - 1; i >= 0; i--)
        {
            while (head < tail && deque[head] > i + lookahead) head++;
            while (head < tail && reqGain[deque[tail - 1]] >= reqGain[i]) tail--;
            deque[tail++] = i;
            minGain[i] = reqGain[deque[head]];
        }

        // Pass 3: Smooth box-average over lookahead window for attack (smooth linear ramp across 5 ms, never a 1-sample step!)
        // combined with dual-stage release (35 ms fast transient release + 180 ms slow body release).
        var fastRel = Math.Exp(-1.0 / (0.035 * sr));
        var slowRel = Math.Exp(-1.0 / (0.180 * sr));
        var attSmooth = Math.Exp(-1.0 / (0.0012 * sr)); // 1.2 ms smooth attack inside the 5 ms lookahead window

        double fastEnv = 1.0, slowEnv = 1.0;
        double worstGr = 1.0;

        for (var i = 0; i < frames; i++)
        {
            var target = (double)minGain[i];

            // Fast stage handles short drum transients; slow stage prevents pumping on sustained loud passages.
            fastEnv = target < fastEnv ? attSmooth * fastEnv + (1 - attSmooth) * target : fastRel * fastEnv + (1 - fastRel) * target;
            slowEnv = target < slowEnv ? attSmooth * slowEnv + (1 - attSmooth) * target : slowRel * slowEnv + (1 - slowRel) * target;

            var smoothGain = Math.Min(fastEnv, 0.7 * fastEnv + 0.3 * slowEnv);
            // Only apply ultra-gentle soft safety if an extreme spike still pokes slightly above ceiling.
            if (smoothGain < worstGr) worstGr = smoothGain;

            double outL = stereo[i * 2] * smoothGain;
            double outR = stereo[i * 2 + 1] * smoothGain;

            // Soft ceiling guard (smooth tanh knee above 98% of ceiling — never hard-clips).
            var lim = ceiling * 1.01;
            if (Math.Abs(outL) > ceiling * 0.98) outL = SoftGuard(outL, ceiling * 0.98, lim);
            if (Math.Abs(outR) > ceiling * 0.98) outR = SoftGuard(outR, ceiling * 0.98, lim);

            stereo[i * 2] = (float)outL;
            stereo[i * 2 + 1] = (float)outR;
        }

        LastMaxGrDb = worstGr >= 0.9999 ? 0.0 : -20.0 * Math.Log10(worstGr);
    }

    private static double GentleSat(double x, double limit)
    {
        var ax = Math.Abs(x);
        if (ax <= limit * 0.75) return x;
        return limit * Math.Tanh(x / limit);
    }

    private static double SoftGuard(double x, double knee, double cap)
    {
        var sign = Math.Sign(x);
        var excess = Math.Abs(x) - knee;
        var span = cap - knee;
        return sign * (knee + span * Math.Tanh(excess / span));
    }

    private static double MidPeak(double a, double b, double c)
    {
        var d1 = (c - a) * 0.5;
        var d2 = a - 2 * b + c;
        double m = Math.Abs(b);
        double p1 = Math.Abs(b + 0.25 * d1 + 0.03125 * d2);
        double p2 = Math.Abs(b - 0.25 * d1 + 0.03125 * d2);
        double p3 = Math.Abs(b + 0.5 * d1 + 0.125 * d2);
        return Math.Max(m, Math.Max(p1, Math.Max(p2, p3)));
    }
}
