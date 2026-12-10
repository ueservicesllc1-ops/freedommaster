namespace FreedomMastering.Audio;

/// <summary>
/// ITU-R BS.1770-4 / EBU R128 loudness meter for 48 kHz stereo (K-weighting coefficients are the
/// normative 48 kHz values). Momentary = 400 ms, short-term = 3 s, integrated = two-stage gated
/// (-70 LUFS absolute, -10 LU relative), loudness range per EBU Tech 3342.
/// </summary>
public sealed class LoudnessMeter
{
    private const int SubBlock = MixerEngine.SampleRate / 10; // 100 ms
    private const int RingSize = 30;                          // 3 s

    private readonly bool _keepHistory;
    private readonly double[] _ring = new double[RingSize];
    private readonly List<double> _blocks400 = new();
    private readonly List<double> _blocks3s = new();

    // Per channel: stage 1 (high shelf) + stage 2 (RLB high-pass), direct form I.
    private readonly Biquad[] _s1 = [new(S1B, S1A), new(S1B, S1A)];
    private readonly Biquad[] _s2 = [new(S2B, S2A), new(S2B, S2A)];

    private static readonly double[] S1B = [1.53512485958697, -2.69169618940638, 1.19839281085285];
    private static readonly double[] S1A = [1.0, -1.69065929318241, 0.73248077421585];
    private static readonly double[] S2B = [1.0, -2.0, 1.0];
    private static readonly double[] S2A = [1.0, -1.99004745483398, 0.99007225036621];

    private double _acc;
    private int _accFrames;
    private int _count;
    private double _maxMomentary = double.NegativeInfinity, _maxShort = double.NegativeInfinity;

    public LoudnessMeter(bool keepHistory) => _keepHistory = keepHistory;

    public volatile float MomentaryLufs = float.NegativeInfinity;
    public volatile float ShortTermLufs = float.NegativeInfinity;
    public double MaxMomentaryLufs => _maxMomentary;
    public double MaxShortTermLufs => _maxShort;

    public static double ToLufs(double energy) => energy <= 0 ? double.NegativeInfinity : -0.691 + 10 * Math.Log10(energy);

    public void Reset()
    {
        foreach (var b in _s1) b.Reset();
        foreach (var b in _s2) b.Reset();
        Array.Clear(_ring);
        _blocks400.Clear(); _blocks3s.Clear();
        _acc = 0; _accFrames = 0; _count = 0;
        _maxMomentary = _maxShort = double.NegativeInfinity;
        MomentaryLufs = ShortTermLufs = float.NegativeInfinity;
    }

    /// <summary>Feed interleaved stereo float samples.</summary>
    public void Process(ReadOnlySpan<float> interleaved)
    {
        for (var i = 0; i + 1 < interleaved.Length; i += 2)
        {
            var l = _s2[0].Process(_s1[0].Process(interleaved[i]));
            var r = _s2[1].Process(_s1[1].Process(interleaved[i + 1]));
            _acc += l * l + r * r;
            if (++_accFrames == SubBlock) FinishSubBlock();
        }
    }

    private void FinishSubBlock()
    {
        _ring[_count % RingSize] = _acc / SubBlock;
        _acc = 0; _accFrames = 0;
        _count++;

        if (_count >= 4)
        {
            var e = MeanOfLast(4);
            var lufs = ToLufs(e);
            MomentaryLufs = (float)lufs;
            if (lufs > _maxMomentary) _maxMomentary = lufs;
            if (_keepHistory) _blocks400.Add(e);
        }
        if (_count >= RingSize)
        {
            var e = MeanOfLast(RingSize);
            var lufs = ToLufs(e);
            ShortTermLufs = (float)lufs;
            if (lufs > _maxShort) _maxShort = lufs;
            if (_keepHistory) _blocks3s.Add(e);
        }
    }

    private double MeanOfLast(int n)
    {
        double sum = 0;
        for (var k = 1; k <= n; k++) sum += _ring[(_count - k) % RingSize];
        return sum / n;
    }

    /// <summary>Gated integrated loudness of everything processed so far (needs keepHistory).</summary>
    public double IntegratedLufs()
    {
        var abs = _blocks400.Where(e => ToLufs(e) > -70).ToList();
        if (abs.Count == 0) return double.NegativeInfinity;
        var threshold = ToLufs(abs.Average()) - 10;
        var rel = abs.Where(e => ToLufs(e) > threshold).ToList();
        return rel.Count == 0 ? double.NegativeInfinity : ToLufs(rel.Average());
    }

    /// <summary>Loudness range (LU), EBU Tech 3342.</summary>
    public double LoudnessRange()
    {
        var abs = _blocks3s.Where(e => ToLufs(e) > -70).ToList();
        if (abs.Count < 2) return 0;
        var threshold = ToLufs(abs.Average()) - 20;
        var v = abs.Select(ToLufs).Where(l => l > threshold).OrderBy(l => l).ToList();
        if (v.Count < 2) return 0;
        double P(double p) { var idx = p * (v.Count - 1); var lo = (int)Math.Floor(idx); var hi = Math.Min(v.Count - 1, lo + 1); return v[lo] + (v[hi] - v[lo]) * (idx - lo); }
        return P(0.95) - P(0.10);
    }

    private sealed class Biquad(double[] b, double[] a)
    {
        private double _x1, _x2, _y1, _y2;
        public double Process(double x)
        {
            var y = b[0] * x + b[1] * _x1 + b[2] * _x2 - a[1] * _y1 - a[2] * _y2;
            _x2 = _x1; _x1 = x; _y2 = _y1; _y1 = y;
            return y;
        }
        public void Reset() { _x1 = _x2 = _y1 = _y2 = 0; }
    }
}
