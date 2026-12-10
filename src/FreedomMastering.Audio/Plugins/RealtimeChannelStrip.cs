using FreedomMastering.Audio.Dsp;

namespace FreedomMastering.Audio.Plugins;

public sealed record VintageStripParams(
    SignatureStripKind Kind,
    string Mode,
    bool Bypass,
    double SensitivityDb, // -6..+12
    double Knob1,         // VX: Bass | B: Bass | DRM: Thump | GT: Presence
    double Knob2,         // VX: Compress/Air | B: Treble | DRM: Snap | GT: Tame
    double Knob3,         // VX: Treble | B: FxTone | DRM: Treble | GT: FxMix
    double Knob4,         // VX: FxSend | B: FxLevel | DRM: (unused) | GT: Depth
    double OutputDb,      // -12..+12
    double DelayMs = 110, // VX: DLY
    double DelayMix = 0.25, // VX: DLY MIX
    double Decay = 0.45,  // VX: DECAY
    double VrbTone = 0.5) // VX: VRB TONE (0=dark..1=bright)
{
    public static VintageStripParams DefaultFor(SignatureStripKind kind) => kind switch
    {
        SignatureStripKind.VoxPro => new(kind, "CONTOUR 1", false, 2.0, 0.5, 40, 2.0, 22, 0.0, 110, 0.25, 0.40, 0.55),
        SignatureStripKind.BassFat => new(kind, "DI", false, 2.5, 2.5, 0.5, 50, 15, 0.0),
        SignatureStripKind.DrumSlam => new(kind, "KICK", false, 2.0, 3.0, 50, 1.5, 0, 0.0),
        SignatureStripKind.GuitarTone => new(kind, "CLEAN", false, 2.0, 2.0, 35, 0, 30, 0.0),
        _ => new(SignatureStripKind.GuitarTone, "CLEAN", false, 1.0, 1.0, 20, 0, 20, 0.0),
    };
}

/// <summary>
/// Real-time 0 ms per-channel vintage hardware strip (VX-Pro / B-Fat / DRM-Slam / GT-Tone).
/// Runs directly on the audio thread in MixerEngine with zero allocations per block!
/// </summary>
public sealed class RealtimeChannelStrip
{
    private sealed class Snapshot
    {
        public VintageStripParams P = VintageStripParams.DefaultFor(SignatureStripKind.StudioPolish);
        public BiquadFilter HpfL = new(), HpfR = new();
        public BiquadFilter LowL = new(), LowR = new();
        public BiquadFilter MidL = new(), MidR = new();
        public BiquadFilter HighL = new(), HighR = new();
        public BiquadFilter FxToneL = new(), FxToneR = new();
    }

    private volatile Snapshot _snap = new();
    private double _compEnv = -90.0;
    private double _fastEnv, _slowEnv; // transient shaper
    private double _lfoPhase;

    // Delay / modulation ring buffers (max 0.5s @ 48 kHz = 24000 samples)
    private readonly float[] _dlyL = new float[24000];
    private readonly float[] _dlyR = new float[24000];
    private int _dlyW;

    public VintageStripParams Current => _snap.P;

    public void Update(VintageStripParams p)
    {
        const double sr = MixerEngine.SampleRate;
        var s = new Snapshot { P = p };

        switch (p.Kind)
        {
            case SignatureStripKind.VoxPro:
                // Contour 1 (studio), Contour 2 (lush chamber), Contour 3 (in-your-face + Air instead of Compress)
                var cLow = p.Mode == "CONTOUR 3" ? -1.0 : 0.0;
                var cMid = p.Mode == "CONTOUR 3" ? +1.8 : p.Mode == "CONTOUR 2" ? +0.5 : +1.0;
                var cAir = p.Mode == "CONTOUR 3" ? (p.Knob2 / 100.0) * 5.0 : 0.0;
                s.HpfL = BiquadFilter.HighPass(sr, 85); s.HpfR = BiquadFilter.HighPass(sr, 85);
                s.LowL = BiquadFilter.LowShelf(sr, 180, p.Knob1 + cLow); s.LowR = BiquadFilter.LowShelf(sr, 180, p.Knob1 + cLow);
                s.MidL = BiquadFilter.Peaking(sr, 3000, 1.0, cMid); s.MidR = BiquadFilter.Peaking(sr, 3000, 1.0, cMid);
                s.HighL = BiquadFilter.HighShelf(sr, 8500, p.Knob3 + cAir); s.HighR = BiquadFilter.HighShelf(sr, 8500, p.Knob3 + cAir);
                var toneHz = 1200 + p.VrbTone * 7500;
                s.FxToneL = BiquadFilter.LowPass(sr, toneHz); s.FxToneR = BiquadFilter.LowPass(sr, toneHz);
                break;

            case SignatureStripKind.BassFat:
                var isSynth = p.Mode == "SYNTH";
                s.HpfL = BiquadFilter.HighPass(sr, 28); s.HpfR = BiquadFilter.HighPass(sr, 28);
                s.LowL = BiquadFilter.LowShelf(sr, isSynth ? 70 : 90, p.Knob1 + (isSynth ? 1.5 : 0.8));
                s.LowR = BiquadFilter.LowShelf(sr, isSynth ? 70 : 90, p.Knob1 + (isSynth ? 1.5 : 0.8));
                s.MidL = BiquadFilter.Peaking(sr, isSynth ? 750 : 950, 0.9, isSynth ? 1.5 : 0.6);
                s.MidR = BiquadFilter.Peaking(sr, isSynth ? 750 : 950, 0.9, isSynth ? 1.5 : 0.6);
                s.HighL = BiquadFilter.HighShelf(sr, 2800, p.Knob2); s.HighR = BiquadFilter.HighShelf(sr, 2800, p.Knob2);
                s.FxToneL = BiquadFilter.LowPass(sr, 400 + (p.Knob3 / 100.0) * 3600);
                s.FxToneR = BiquadFilter.LowPass(sr, 400 + (p.Knob3 / 100.0) * 3600);
                break;

            case SignatureStripKind.DrumSlam:
                var (hpfHz, thumpHz, treHz) = p.Mode switch
                {
                    "KICK" => (28.0, 62.0, 4200.0),
                    "SNARE" => (80.0, 190.0, 5500.0),
                    "HI-HAT" => (260.0, 400.0, 9500.0),
                    "TOMS" => (55.0, 110.0, 4000.0),
                    "OVERHEADS" => (120.0, 220.0, 8500.0),
                    _ => (45.0, 95.0, 6500.0), // ROOM
                };
                s.HpfL = BiquadFilter.HighPass(sr, hpfHz); s.HpfR = BiquadFilter.HighPass(sr, hpfHz);
                s.LowL = BiquadFilter.Peaking(sr, thumpHz, 1.1, p.Knob1); s.LowR = BiquadFilter.Peaking(sr, thumpHz, 1.1, p.Knob1);
                s.HighL = BiquadFilter.HighShelf(sr, treHz, p.Knob3); s.HighR = BiquadFilter.HighShelf(sr, treHz, p.Knob3);
                break;

            default: // GuitarTone (CLEAN / CHORUS / HEAVY / THICK / FLANGE)
                var gLow = p.Mode == "THICK" ? 2.5 : p.Mode == "HEAVY" ? 1.5 : 0.0;
                var gMid = p.Mode == "HEAVY" ? 2.2 : p.Mode == "CLEAN" ? 1.0 : 0.5;
                s.HpfL = BiquadFilter.HighPass(sr, 85); s.HpfR = BiquadFilter.HighPass(sr, 85);
                s.LowL = BiquadFilter.LowShelf(sr, 160, gLow); s.LowR = BiquadFilter.LowShelf(sr, 160, gLow);
                s.MidL = BiquadFilter.Peaking(sr, 2400, 0.9, p.Knob1 + gMid); s.MidR = BiquadFilter.Peaking(sr, 2400, 0.9, p.Knob1 + gMid);
                s.HighL = BiquadFilter.HighShelf(sr, 6500, p.Mode == "HEAVY" ? -1.5 : 0.8);
                s.HighR = BiquadFilter.HighShelf(sr, 6500, p.Mode == "HEAVY" ? -1.5 : 0.8);
                break;
        }

        _snap = s;
    }

    public void ProcessSample(ref float fL, ref float fR)
    {
        var s = _snap;
        var p = s.P;
        if (p.Bypass) return;

        double l = fL, r = fR;

        // 1. Input Sensitivity -> warm tube/transformer saturation
        var driveDb = p.SensitivityDb + (p.Kind == SignatureStripKind.GuitarTone && p.Mode == "HEAVY" ? 6.0 : 0.0);
        if (driveDb > -4.0)
        {
            var drv = Math.Pow(10.0, Math.Clamp(driveDb, -4, 18) / 20.0);
            var inv = 1.0 / Math.Tanh(Math.Max(1.0, drv));
            var wet = Math.Clamp(0.18 + Math.Max(0, driveDb) * 0.025, 0, 0.65);
            var sl = Math.Tanh(l * drv + 0.05 * l * l) * inv;
            var sr = Math.Tanh(r * drv + 0.05 * r * r) * inv;
            l = l * (1 - wet) + sl * wet;
            r = r * (1 - wet) + sr * wet;
        }

        // 2. Tailored EQ
        l = s.HighL.Process(s.MidL.Process(s.LowL.Process(s.HpfL.Process(l))));
        r = s.HighR.Process(s.MidR.Process(s.LowR.Process(s.HpfR.Process(r))));

        // 3. Mode-specific dynamics & FX
        switch (p.Kind)
        {
            case SignatureStripKind.VoxPro:
                // Compress in Contour 1 & 2 (Contour 3 uses Knob2 as Air shelf above!)
                if (p.Mode != "CONTOUR 3" && p.Knob2 > 2)
                    ApplyComp(ref l, ref r, -16 - (p.Knob2 / 100.0) * 14, 1.5 + (p.Knob2 / 100.0) * 3.5);
                // Parallel Delay + Chamber Ambiance (FX, DLY, DLY MIX, DECAY, VRB TONE)
                if (p.Knob4 > 1)
                {
                    var fxSend = (p.Knob4 / 100.0) * 0.45;
                    var dlySamplesL = Math.Clamp((int)(p.DelayMs * 48.0), 480, 22000);
                    var dlySamplesR = Math.Clamp((int)(p.DelayMs * (p.Mode == "CONTOUR 2" ? 1.38 : 1.22) * 48.0), 480, 23500);
                    var rL = _dlyL[(_dlyW - dlySamplesL + _dlyL.Length) % _dlyL.Length];
                    var rR = _dlyR[(_dlyW - dlySamplesR + _dlyR.Length) % _dlyR.Length];
                    var fb = Math.Clamp(0.15 + p.Decay * (p.Mode == "CONTOUR 2" ? 0.55 : 0.35), 0.1, 0.72);
                    var wetL = s.FxToneL.Process(rL);
                    var wetR = s.FxToneR.Process(rR);
                    _dlyL[_dlyW] = (float)(l + wetR * fb);
                    _dlyR[_dlyW] = (float)(r + wetL * fb);
                    if (++_dlyW >= _dlyL.Length) _dlyW = 0;
                    l += wetL * fxSend * (0.4 + p.DelayMix * 0.9);
                    r += wetR * fxSend * (0.4 + p.DelayMix * 0.9);
                }
                break;

            case SignatureStripKind.BassFat:
                ApplyComp(ref l, ref r, -18, 3.0);
                // Synth mode adds stereo harmonic buzz spread!
                if (p.Mode == "SYNTH" && p.Knob4 > 2)
                {
                    var fxLvl = (p.Knob4 / 100.0) * 0.40;
                    var buzzL = s.FxToneL.Process(Math.Tanh(l * 3.5) - l * 0.5);
                    var buzzR = s.FxToneR.Process(Math.Tanh(r * 3.5) - r * 0.5);
                    var spread = _dlyR[(_dlyW - 720 + _dlyR.Length) % _dlyR.Length];
                    _dlyR[_dlyW] = (float)buzzR;
                    if (++_dlyW >= _dlyR.Length) _dlyW = 0;
                    l += buzzL * fxLvl;
                    r += spread * fxLvl;
                }
                break;

            case SignatureStripKind.DrumSlam:
                // Snap = real-time transient shaper + punchy compression!
                if (p.Knob2 > 2)
                {
                    var snap = p.Knob2 / 100.0;
                    var det = Math.Max(Math.Abs(l), Math.Abs(r));
                    _fastEnv = det > _fastEnv ? 0.992 * _fastEnv + 0.008 * det : 0.9992 * _fastEnv + 0.0008 * det;
                    _slowEnv = det > _slowEnv ? 0.9994 * _slowEnv + 0.0006 * det : 0.99985 * _slowEnv + 0.00015 * det;
                    var punch = _slowEnv > 1e-6 ? Math.Clamp((_fastEnv - _slowEnv) / _slowEnv, 0, 1) : 0;
                    var pg = Math.Pow(10.0, (punch * snap * 5.0) / 20.0);
                    l *= pg; r *= pg;
                }
                break;

            default: // GuitarTone (Tame comp + Chorus/Flange modulation!)
                if (p.Knob2 > 2)
                    ApplyComp(ref l, ref r, -16 - (p.Knob2 / 100.0) * 10, 1.8 + (p.Knob2 / 100.0) * 2.2);
                if (p.Mode is "CHORUS" or "FLANGE" && p.Knob3 > 1)
                {
                    var isFlange = p.Mode == "FLANGE";
                    _lfoPhase += (isFlange ? 0.45 : 0.85) * 2 * Math.PI / MixerEngine.SampleRate;
                    if (_lfoPhase > 2 * Math.PI) _lfoPhase -= 2 * Math.PI;
                    var depth = (p.Knob4 / 100.0) * (isFlange ? 120.0 : 420.0);
                    var baseD = isFlange ? 140.0 : 680.0;
                    var tapL = (int)(baseD + Math.Sin(_lfoPhase) * depth);
                    var tapR = (int)(baseD + Math.Cos(_lfoPhase) * depth);
                    var modL = _dlyL[(_dlyW - tapL + _dlyL.Length) % _dlyL.Length];
                    var modR = _dlyR[(_dlyW - tapR + _dlyR.Length) % _dlyR.Length];
                    _dlyL[_dlyW] = (float)(l + (isFlange ? modL * 0.35 : 0));
                    _dlyR[_dlyW] = (float)(r + (isFlange ? modR * 0.35 : 0));
                    if (++_dlyW >= _dlyL.Length) _dlyW = 0;
                    var mix = (p.Knob3 / 100.0) * 0.50;
                    l = l * (1 - mix * 0.4) + modL * mix;
                    r = r * (1 - mix * 0.4) + modR * mix;
                }
                break;
        }

        // 4. Output trim
        var outGain = Math.Pow(10.0, Math.Clamp(p.OutputDb, -12, 12) / 20.0);
        fL = (float)(l * outGain);
        fR = (float)(r * outGain);
    }

    private void ApplyComp(ref double l, ref double r, double threshDb, double ratio)
    {
        var det = Math.Max(Math.Abs(l), Math.Abs(r));
        var db = det <= 1e-9 ? -90 : 20 * Math.Log10(det);
        _compEnv = db > _compEnv ? 0.997 * _compEnv + 0.003 * db : 0.9997 * _compEnv + 0.0003 * db;
        var over = _compEnv - threshDb;
        if (over > 0)
        {
            var gr = Math.Min(8.0, over * (1.0 - 1.0 / ratio));
            var g = Math.Pow(10.0, -gr / 20.0);
            l *= g; r *= g;
        }
    }
}
