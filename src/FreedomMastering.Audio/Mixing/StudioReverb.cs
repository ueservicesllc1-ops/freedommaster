using FreedomMastering.Audio.Dsp;

namespace FreedomMastering.Audio.Mixing;

public enum ReverbSpace { Room, Plate, Hall }

/// <summary>
/// Stereo Schroeder/Freeverb-style algorithmic reverb with 3 studio spaces (Room, Plate, Hall)
/// and a mandatory 250 Hz high-pass on the wet return so reverb never muddies the low end.
/// </summary>
public sealed class StudioReverb
{
    private static readonly int[] BaseCombDelays = [1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617];
    private static readonly int[] BaseAllpassDelays = [556, 441, 341, 225];
    private const int StereoSpread = 23;

    private readonly Comb[] _combsL, _combsR;
    private readonly Allpass[] _allL, _allR;
    private readonly BiquadFilter _wetHpfL, _wetHpfR;
    private readonly double _wetGain;

    public StudioReverb(ReverbSpace space, double wetMix)
    {
        _wetGain = Math.Clamp(wetMix, 0.0, 0.5);
        var (scale, feedback, damp) = space switch
        {
            ReverbSpace.Room => (0.55, 0.72, 0.35),
            ReverbSpace.Plate => (0.95, 0.84, 0.22),
            _ => (1.35, 0.89, 0.30), // Hall
        };

        _combsL = BaseCombDelays.Select(d => new Comb((int)(d * scale), feedback, damp)).ToArray();
        _combsR = BaseCombDelays.Select(d => new Comb((int)(d * scale) + StereoSpread, feedback, damp)).ToArray();
        _allL = BaseAllpassDelays.Select(d => new Allpass((int)(d * scale))).ToArray();
        _allR = BaseAllpassDelays.Select(d => new Allpass((int)(d * scale) + StereoSpread)).ToArray();

        _wetHpfL = BiquadFilter.HighPass(MixerEngine.SampleRate, 250);
        _wetHpfR = BiquadFilter.HighPass(MixerEngine.SampleRate, 250);
    }

    public void ProcessSample(double inL, double inR, out double outL, out double outR)
    {
        if (_wetGain <= 0.001) { outL = inL; outR = inR; return; }

        var monoIn = (inL + inR) * 0.015;
        double wetL = 0, wetR = 0;
        for (var i = 0; i < _combsL.Length; i++)
        {
            wetL += _combsL[i].Process(monoIn);
            wetR += _combsR[i].Process(monoIn);
        }
        for (var i = 0; i < _allL.Length; i++)
        {
            wetL = _allL[i].Process(wetL);
            wetR = _allR[i].Process(wetR);
        }

        wetL = _wetHpfL.Process(wetL);
        wetR = _wetHpfR.Process(wetR);

        outL = inL + wetL * _wetGain;
        outR = inR + wetR * _wetGain;
    }

    private sealed class Comb(int size, double feedback, double damp)
    {
        private readonly double[] _buf = new double[Math.Max(16, size)];
        private int _idx;
        private double _store;

        public double Process(double input)
        {
            var output = _buf[_idx];
            _store = output * (1 - damp) + _store * damp;
            _buf[_idx] = input + _store * feedback;
            if (++_idx >= _buf.Length) _idx = 0;
            return output;
        }
    }

    private sealed class Allpass(int size)
    {
        private readonly double[] _buf = new double[Math.Max(8, size)];
        private int _idx;

        public double Process(double input)
        {
            var bufOut = _buf[_idx];
            var output = -input + bufOut;
            _buf[_idx] = input + bufOut * 0.5;
            if (++_idx >= _buf.Length) _idx = 0;
            return output;
        }
    }
}
