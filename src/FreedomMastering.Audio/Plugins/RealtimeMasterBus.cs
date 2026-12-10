using FreedomMastering.Audio.Dsp;

namespace FreedomMastering.Audio.Plugins;

/// <summary>
/// Real-time, zero-allocation Master Bus processor running block-by-block inside <see cref="MixerEngine.Read"/>.
/// Gives Studio One-style 0 ms instant response when dragging Master EQ nodes, moving faders,
/// or toggling De-Esser / Multiband-3 / Limiter — no offline re-render wait!
/// </summary>
public sealed class RealtimeMasterBus
{
    private sealed class FilterSet
    {
        public BiquadFilter HpfL = BiquadFilter.HighPass(MixerEngine.SampleRate, 26);
        public BiquadFilter HpfR = BiquadFilter.HighPass(MixerEngine.SampleRate, 26);
        public BiquadFilter LowL = new(), LowR = new();
        public BiquadFilter LowMidL = new(), LowMidR = new();
        public BiquadFilter PresL = new(), PresR = new();
        public BiquadFilter HighL = new(), HighR = new();
        public BiquadFilter MidCut = new(), SideAir = new();
        // Vintage Master Tone (6-knob GRP-style bus color stage)
        public BiquadFilter ToneLowL = new(), ToneLowR = new();
        public BiquadFilter ToneMidL = new(), ToneMidR = new();
        public BiquadFilter ToneHighL = new(), ToneHighR = new();
        // 10-band Reference EQ Match filters (Ozone style)
        public BiquadFilter[] RefMatchL = [];
        public BiquadFilter[] RefMatchR = [];
    }

    private volatile FilterSet _eq = new();

    // Parameters (updated atomically from UI thread, read by audio thread).
    public volatile bool GlobalBypass;
    public volatile bool EnableDeEsser;
    public volatile float DeEsserAmount = 0.45f;
    public volatile bool EnableMultiband = true;
    public volatile float MultibandStrength = 1.0f;
    public volatile bool EnableLimiter = true;
    public volatile float CeilingDbtp = -1.0f;
    public volatile float MakeupDb = 0.0f;
    public volatile float StereoWidth = 1.0f;
    public volatile bool EnableMonoBass = true;

    // Master Tone (6-knob vintage bus processor — applies ONLY to Master Bus in 0 ms!)
    public volatile bool EnableTone = true;
    public volatile float ToneSensitivityDb = 0.0f; // -6..+12 dB
    public volatile float ToneCompress = 0.25f;     // 0..1
    public volatile float ToneOutputDb = 0.0f;      // -12..+12 dB
    private double _toneCompEnv = -90.0;

    // Persistent audio-thread states (zero allocation per block!).
    private readonly BiquadFilter _deHp = BiquadFilter.HighPass(MixerEngine.SampleRate, 5500);
    private readonly BiquadFilter _deLp = BiquadFilter.LowPass(MixerEngine.SampleRate, 9500);
    private readonly BiquadFilter _deCutL = BiquadFilter.Peaking(MixerEngine.SampleRate, 7000, 1.4, -4.5);
    private readonly BiquadFilter _deCutR = BiquadFilter.Peaking(MixerEngine.SampleRate, 7000, 1.4, -4.5);
    private double _deSibEnv, _deFullEnv;

    // Phase-coherent LR4 mono-bass (<110 Hz)
    private readonly BiquadFilter _mbLp1L = BiquadFilter.LowPass(MixerEngine.SampleRate, 110);
    private readonly BiquadFilter _mbLp2L = BiquadFilter.LowPass(MixerEngine.SampleRate, 110);
    private readonly BiquadFilter _mbLp1R = BiquadFilter.LowPass(MixerEngine.SampleRate, 110);
    private readonly BiquadFilter _mbLp2R = BiquadFilter.LowPass(MixerEngine.SampleRate, 110);
    private readonly BiquadFilter _mbHp1L = BiquadFilter.HighPass(MixerEngine.SampleRate, 110);
    private readonly BiquadFilter _mbHp2L = BiquadFilter.HighPass(MixerEngine.SampleRate, 110);
    private readonly BiquadFilter _mbHp1R = BiquadFilter.HighPass(MixerEngine.SampleRate, 110);
    private readonly BiquadFilter _mbHp2R = BiquadFilter.HighPass(MixerEngine.SampleRate, 110);

    // 3-band LR4 Multiband (140 Hz / 3500 Hz)
    private readonly BiquadFilter _x1Lp1L = BiquadFilter.LowPass(MixerEngine.SampleRate, 140);
    private readonly BiquadFilter _x1Lp2L = BiquadFilter.LowPass(MixerEngine.SampleRate, 140);
    private readonly BiquadFilter _x1Lp1R = BiquadFilter.LowPass(MixerEngine.SampleRate, 140);
    private readonly BiquadFilter _x1Lp2R = BiquadFilter.LowPass(MixerEngine.SampleRate, 140);
    private readonly BiquadFilter _x1Hp1L = BiquadFilter.HighPass(MixerEngine.SampleRate, 140);
    private readonly BiquadFilter _x1Hp2L = BiquadFilter.HighPass(MixerEngine.SampleRate, 140);
    private readonly BiquadFilter _x1Hp1R = BiquadFilter.HighPass(MixerEngine.SampleRate, 140);
    private readonly BiquadFilter _x1Hp2R = BiquadFilter.HighPass(MixerEngine.SampleRate, 140);

    private readonly BiquadFilter _x2Lp1L = BiquadFilter.LowPass(MixerEngine.SampleRate, 3500);
    private readonly BiquadFilter _x2Lp2L = BiquadFilter.LowPass(MixerEngine.SampleRate, 3500);
    private readonly BiquadFilter _x2Lp1R = BiquadFilter.LowPass(MixerEngine.SampleRate, 3500);
    private readonly BiquadFilter _x2Lp2R = BiquadFilter.LowPass(MixerEngine.SampleRate, 3500);
    private readonly BiquadFilter _x2Hp1L = BiquadFilter.HighPass(MixerEngine.SampleRate, 3500);
    private readonly BiquadFilter _x2Hp2L = BiquadFilter.HighPass(MixerEngine.SampleRate, 3500);
    private readonly BiquadFilter _x2Hp1R = BiquadFilter.HighPass(MixerEngine.SampleRate, 3500);
    private readonly BiquadFilter _x2Hp2R = BiquadFilter.HighPass(MixerEngine.SampleRate, 3500);

    private double _envLow = -90, _envMid = -90, _envHigh = -90;
    private double _limEnv = 1.0;

    /// <summary>Updates all Master Bus + 6-knob Vintage Master Tone parameters atomically (<0.05 ms).</summary>
    public void UpdateParams(
        MasterManualOverrides ov,
        double makeupDb,
        double stereoWidth = 1.0,
        double midCutDb = 0,
        double sideAirDb = 0,
        double toneSensDb = 0,
        double toneLowsDb = 0,
        double toneMidsDb = 0,
        double toneHighsDb = 0,
        double toneCompress = 0.25,
        double toneOutDb = 0,
        string voicing = "MASTER",
        bool enableTone = true,
        ReferenceEqCurve? refCurve = null,
        double refAmount = 0.75)
    {
        // Knobs directly hold the voicing values so what you see on the 6 knobs IS 100% what you hear.
        const double vLow = 0, vMid = 0, vHigh = 0, vSens = 0;

        const double sr = MixerEngine.SampleRate;
        var refL = new List<BiquadFilter>();
        var refR = new List<BiquadFilter>();
        if (refCurve is not null && refAmount > 0.02)
        {
            for (var i = 0; i < refCurve.BandFreqsHz.Length; i++)
            {
                var g = refCurve.CorrectionDb[i] * Math.Clamp(refAmount, 0, 1);
                if (Math.Abs(g) < 0.25) continue;
                refL.Add(BiquadFilter.Peaking(sr, refCurve.BandFreqsHz[i], 1.1, g));
                refR.Add(BiquadFilter.Peaking(sr, refCurve.BandFreqsHz[i], 1.1, g));
            }
        }

        var fs = new FilterSet
        {
            LowL = BiquadFilter.LowShelf(sr, ov.LowHz, ov.LowDb),
            LowR = BiquadFilter.LowShelf(sr, ov.LowHz, ov.LowDb),
            LowMidL = BiquadFilter.Peaking(sr, ov.LowMidHz, 1.1, ov.LowMidDb),
            LowMidR = BiquadFilter.Peaking(sr, ov.LowMidHz, 1.1, ov.LowMidDb),
            PresL = BiquadFilter.Peaking(sr, ov.PresenceHz, 1.0, ov.PresenceDb),
            PresR = BiquadFilter.Peaking(sr, ov.PresenceHz, 1.0, ov.PresenceDb),
            HighL = BiquadFilter.HighShelf(sr, ov.HighHz, ov.HighDb),
            HighR = BiquadFilter.HighShelf(sr, ov.HighHz, ov.HighDb),
            MidCut = BiquadFilter.Peaking(sr, 280, 1.1, midCutDb),
            SideAir = BiquadFilter.HighShelf(sr, 11000, sideAirDb),
            ToneLowL = BiquadFilter.LowShelf(sr, 110, toneLowsDb + vLow),
            ToneLowR = BiquadFilter.LowShelf(sr, 110, toneLowsDb + vLow),
            ToneMidL = BiquadFilter.Peaking(sr, 1400, 0.7, toneMidsDb + vMid),
            ToneMidR = BiquadFilter.Peaking(sr, 1400, 0.7, toneMidsDb + vMid),
            ToneHighL = BiquadFilter.HighShelf(sr, 7500, toneHighsDb + vHigh),
            ToneHighR = BiquadFilter.HighShelf(sr, 7500, toneHighsDb + vHigh),
            RefMatchL = refL.ToArray(),
            RefMatchR = refR.ToArray(),
        };
        _eq = fs;

        EnableDeEsser = ov.EnableDeEsser;
        DeEsserAmount = (float)ov.DeEsserAmount;
        EnableMultiband = ov.EnableMultiband;
        MultibandStrength = (float)ov.MultibandStrength;
        EnableLimiter = ov.EnableLimiter;
        CeilingDbtp = (float)(ov.CustomCeilingDbtp ?? -1.0);
        MakeupDb = (float)Math.Clamp(makeupDb, -24, 24);
        StereoWidth = (float)Math.Clamp(stereoWidth, 0.7, 1.4);

        EnableTone = enableTone;
        ToneSensitivityDb = (float)Math.Clamp(toneSensDb + vSens, -12, 14);
        ToneCompress = (float)Math.Clamp(toneCompress, 0, 1);
        ToneOutputDb = (float)Math.Clamp(toneOutDb, -12, 12);
    }

    /// <summary>Processes an interleaved stereo audio block in place on the audio thread (zero allocations).</summary>
    public void ProcessBlock(Span<float> buffer, int frames)
    {
        if (GlobalBypass) return;
        var eq = _eq;
        var useDe = EnableDeEsser && DeEsserAmount > 0.02f;
        var deAmt = DeEsserAmount;
        var useMb = EnableMultiband && MultibandStrength > 0.05f;
        var mbStr = (double)MultibandStrength;
        var useLim = EnableLimiter;
        var width = (double)StereoWidth;
        var useMono = EnableMonoBass;
        var makeup = Math.Pow(10.0, (MakeupDb + (EnableTone ? ToneOutputDb : 0)) / 20.0);
        var ceil = Math.Pow(10.0, (CeilingDbtp - 0.15) / 20.0);
        var useTone = EnableTone;
        var toneDrive = Math.Pow(10.0, Math.Clamp(ToneSensitivityDb, -6, 14) / 20.0);
        var toneInv = 1.0 / Math.Tanh(Math.Max(1.0, toneDrive));
        var toneWet = useTone && ToneSensitivityDb > -4 ? Math.Clamp(0.14 + Math.Max(0, ToneSensitivityDb) * 0.025, 0, 0.45) : 0.0;
        var toneComp = (double)ToneCompress;

        const double sr = MixerEngine.SampleRate;
        var deAtt = Math.Exp(-1.0 / (0.002 * sr));
        var deRel = Math.Exp(-1.0 / (0.045 * sr));
        var limAtt = Math.Exp(-1.0 / (0.0006 * sr));
        var limRel = Math.Exp(-1.0 / (0.085 * sr));

        for (var i = 0; i < frames; i++)
        {
            double l = buffer[i * 2];
            double r = buffer[i * 2 + 1];

            // 1. 4-Band Master EQ + Sub HPF + M/S polish + 10-Band Reference EQ Match
            l = eq.HighL.Process(eq.PresL.Process(eq.LowMidL.Process(eq.LowL.Process(eq.HpfL.Process(l)))));
            r = eq.HighR.Process(eq.PresR.Process(eq.LowMidR.Process(eq.LowR.Process(eq.HpfR.Process(r)))));
            for (var k = 0; k < eq.RefMatchL.Length; k++)
            {
                l = eq.RefMatchL[k].Process(l);
                r = eq.RefMatchR[k].Process(r);
            }
            var m = eq.MidCut.Process((l + r) * 0.5);
            var s = eq.SideAir.Process((l - r) * 0.5);
            l = m + s; r = m - s;

            // 2. Optional Master De-Esser
            if (useDe)
            {
                var mono = (l + r) * 0.5;
                var sib = Math.Abs(_deLp.Process(_deHp.Process(mono)));
                var full = Math.Abs(mono);
                _deSibEnv = sib > _deSibEnv ? deAtt * _deSibEnv + (1 - deAtt) * sib : deRel * _deSibEnv + (1 - deRel) * sib;
                _deFullEnv = full > _deFullEnv ? deAtt * _deFullEnv + (1 - deAtt) * full : deRel * _deFullEnv + (1 - deRel) * full;
                var engage = Math.Clamp(((_deFullEnv > 1e-5 ? _deSibEnv / _deFullEnv : 0) - 0.18) * 3.5, 0, 1) * deAmt;
                var cl = _deCutL.Process(l); var cr = _deCutR.Process(r);
                l = l * (1 - engage) + cl * engage;
                r = r * (1 - engage) + cr * engage;
            }

            // 3. Phase-Coherent LR4 Mono-Bass + Width
            if (useMono)
            {
                var lLo = _mbLp2L.Process(_mbLp1L.Process(l));
                var rLo = _mbLp2R.Process(_mbLp1R.Process(r));
                var monoLo = (lLo + rLo) * 0.5;
                var lHi = _mbHp2L.Process(_mbHp1L.Process(l));
                var rHi = _mbHp2R.Process(_mbHp1R.Process(r));
                var mHi = (lHi + rHi) * 0.5;
                var sHi = (lHi - rHi) * 0.5 * width;
                l = monoLo + mHi + sHi;
                r = monoLo + mHi - sHi;
            }

            // 4. 3-Band LR4 Multiband Compressor (runs BEFORE Master Tone so it never undoes your Tone knobs!)
            if (useMb)
            {
                var lLo = _x1Lp2L.Process(_x1Lp1L.Process(l));
                var rLo = _x1Lp2R.Process(_x1Lp1R.Process(r));
                var lRest = _x1Hp2L.Process(_x1Hp1L.Process(l));
                var rRest = _x1Hp2R.Process(_x1Hp1R.Process(r));
                var lMid = _x2Lp2L.Process(_x2Lp1L.Process(lRest));
                var rMid = _x2Lp2R.Process(_x2Lp1R.Process(rRest));
                var lHi = _x2Hp2L.Process(_x2Hp1L.Process(lRest));
                var rHi = _x2Hp2R.Process(_x2Hp1R.Process(rRest));

                ApplyBand(ref lLo, ref rLo, ref _envLow, -18 - (mbStr - 1) * 4, 1 + 0.8 * mbStr, 0.9991, 0.9998);
                ApplyBand(ref lMid, ref rMid, ref _envMid, -16 - (mbStr - 1) * 4, 1 + 0.5 * mbStr, 0.9986, 0.9998);
                ApplyBand(ref lHi, ref rHi, ref _envHigh, -19 - (mbStr - 1) * 4, 1 + 0.6 * mbStr, 0.9974, 0.9997);

                l = lLo + lMid + lHi;
                r = rLo + rMid + rHi;
            }

            // 4b. Vintage Master Tone (6-knob GRP-style bus color — AFTER Multiband so every knob is 100% audible!)
            if (useTone)
            {
                if (toneWet > 0.01)
                {
                    var sl = Math.Tanh(l * toneDrive + 0.05 * l * l) * toneInv;
                    var sr2 = Math.Tanh(r * toneDrive + 0.05 * r * r) * toneInv;
                    l = l * (1 - toneWet) + sl * toneWet;
                    r = r * (1 - toneWet) + sr2 * toneWet;
                }
                l = eq.ToneHighL.Process(eq.ToneMidL.Process(eq.ToneLowL.Process(l)));
                r = eq.ToneHighR.Process(eq.ToneMidR.Process(eq.ToneLowR.Process(r)));

                if (toneComp > 0.02)
                {
                    ApplyBand(ref l, ref r, ref _toneCompEnv, -12 - toneComp * 12, 1.0 + toneComp * 3.0, 0.9988, 0.9997);
                }
            }

            // 5. Real-time Makeup + Smooth Limiter
            l *= makeup;
            r *= makeup;

            if (useLim)
            {
                var pk = Math.Max(Math.Abs(l), Math.Abs(r));
                var needed = pk > ceil ? ceil / pk : 1.0;
                _limEnv = needed < _limEnv
                    ? limAtt * _limEnv + (1 - limAtt) * needed
                    : limRel * _limEnv + (1 - limRel) * needed;
                l *= _limEnv;
                r *= _limEnv;

                // Soft tanh ceiling guard (never hard-clips).
                var knee = ceil * 0.96;
                if (Math.Abs(l) > knee) l = Math.Sign(l) * (knee + (ceil * 1.02 - knee) * Math.Tanh((Math.Abs(l) - knee) / (ceil * 1.02 - knee)));
                if (Math.Abs(r) > knee) r = Math.Sign(r) * (knee + (ceil * 1.02 - knee) * Math.Tanh((Math.Abs(r) - knee) / (ceil * 1.02 - knee)));
            }

            buffer[i * 2] = (float)l;
            buffer[i * 2 + 1] = (float)r;
        }
    }

    private static void ApplyBand(ref double l, ref double r, ref double envDb, double threshDb, double ratio, double att, double rel)
    {
        var det = Math.Max(Math.Abs(l), Math.Abs(r));
        var db = det <= 1e-9 ? -90 : 20 * Math.Log10(det);
        envDb = db > envDb ? att * envDb + (1 - att) * db : rel * envDb + (1 - rel) * db;
        var over = envDb - threshDb;
        if (over > 0)
        {
            var gr = Math.Min(3.5, over * (1.0 - 1.0 / ratio));
            var g = Math.Pow(10.0, -gr / 20.0);
            l *= g; r *= g;
        }
    }
}
