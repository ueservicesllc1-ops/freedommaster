using FreedomMastering.Audio;
using NAudio.Wave;

var dir = Path.Combine(Path.GetTempPath(), "fm_smoke");
Directory.CreateDirectory(dir);

string Make(string name, int rate, int ch, double freq, double amp)
{
    var p = Path.Combine(dir, name);
    using var w = new WaveFileWriter(p, new WaveFormat(rate, 16, ch));
    for (int i = 0; i < rate * 2; i++)
    {
        var v = (float)(Math.Sin(2 * Math.PI * freq * i / rate) * amp);
        for (int c = 0; c < ch; c++) w.WriteSample(v);
    }
    return p;
}

int fails = 0;
void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}"); if (!ok) fails++; }

var a = StemDecoder.Load(Make("a44_mono.wav", 44100, 1, 440, 0.5));
var b = StemDecoder.Load(Make("b48_st.wav", 48000, 2, 110, 0.25));
Check($"mono 44.1k resampled to 48k stereo (frames={a.Frames})", Math.Abs(a.Frames - 96000) < 200);
Check($"stereo 48k decoded (frames={b.Frames})", b.Frames == 96000);

var m = new MixerEngine();
m.SetChannels([a, b]);
var buf = new float[48000 * 2];

int n = m.Read(buf);
Check($"read returns full block ({n})", n == buf.Length);
Check($"sum peak ≈0.75 ({m.MasterPeakL:0.000})", Math.Abs(m.MasterPeakL - 0.75) < 0.05);

b.Muted = true; for (int i = 0; i < 3; i++) { m.PositionSeconds = 0; m.Read(buf); }
Check($"mute b → peak ≈0.5 ({m.MasterPeakL:0.000})", Math.Abs(m.MasterPeakL - 0.5) < 0.05);
b.Muted = false;

b.Solo = true; for (int i = 0; i < 3; i++) { m.PositionSeconds = 0; m.Read(buf); }
Check($"solo b → peak ≈0.25 ({m.MasterPeakL:0.000})", Math.Abs(m.MasterPeakL - 0.25) < 0.05);
b.Solo = false;

a.GainDb = -6.0206f; b.Muted = true;
for (int i = 0; i < 3; i++) { m.PositionSeconds = 0; m.Read(buf); }
Check($"fader -6 dB → peak ≈0.25 ({m.MasterPeakL:0.000})", Math.Abs(m.MasterPeakL - 0.25) < 0.03);

a.GainDb = 0; a.Pan = -1;
for (int i = 0; i < 3; i++) { m.PositionSeconds = 0; m.Read(buf); }
Check($"hard-left pan → R≈0 ({m.MasterPeakR:0.000}), L≈0.707 (+3 dB constant-power law, {m.MasterPeakL:0.000})", m.MasterPeakR < 0.01 && Math.Abs(m.MasterPeakL - 0.707) < 0.03);

a.Pan = 0; b.Muted = true; m.Loop = false; m.PositionSeconds = 1.99;
m.Read(buf); int end = m.Read(buf);
Check($"end of stream, no loop → 0 ({end})", end == 0);
m.Loop = true; m.PositionSeconds = 1.99; m.Read(buf); int lp = m.Read(buf);
Check($"loop keeps producing ({lp})", lp > 0);

var peaks = WaveformBuilder.Build([a, b], 100);
Check("waveform has signal", peaks.Max() > 0.3f);

try { using var pl = new AudioPlayer(); pl.Mixer.SetChannels([a]); b.Muted = false; a.GainDb = -40; pl.Play(); Thread.Sleep(600); Check($"WASAPI device plays (pos={pl.Mixer.PositionSeconds:0.00}s)", pl.IsPlaying && pl.Mixer.PositionSeconds > 0.2); pl.Stop(); } catch (Exception ex) { Check("WASAPI device: " + ex.Message, false); }

// ---------- Phase 3: measurement ----------
float[] Sine(double hz, double dbfs, double secs, double phase = 0, bool stereo = true, bool invertR = false)
{
    var n = (int)(48000 * secs); var o = new float[n * 2]; var amp = Math.Pow(10, dbfs / 20);
    for (int i = 0; i < n; i++) { var v = (float)(Math.Sin(2 * Math.PI * hz * i / 48000 + phase) * amp); o[i*2] = v; o[i*2+1] = stereo ? (invertR ? -v : v) : 0; }
    return o;
}
var s1 = AudioAnalyzer.Analyze(Sine(1000, -20, 10));
Check($"EBU: 1 kHz stereo -20 dBFS → -20.0 LUFS ({s1.IntegratedLufs:0.00})", Math.Abs(s1.IntegratedLufs + 20.0) < 0.1);
var s2 = AudioAnalyzer.Analyze(Sine(1000, -23, 20));
Check($"EBU: 1 kHz stereo -23 dBFS → -23.0 LUFS ({s2.IntegratedLufs:0.00})", Math.Abs(s2.IntegratedLufs + 23.0) < 0.1);
var left = AudioAnalyzer.Analyze(Sine(1000, -20, 10, stereo: false));
Check($"one channel only → -3 LU ({left.IntegratedLufs:0.00} vs -23.0)", Math.Abs(left.IntegratedLufs + 23.01) < 0.1);
var lowK = AudioAnalyzer.Analyze(Sine(50, -20, 10));
Check($"K-weighting attenuates 50 Hz (>1 dB below 1 kHz: {lowK.IntegratedLufs:0.00})", lowK.IntegratedLufs < -21);
var hiK = AudioAnalyzer.Analyze(Sine(10000, -20, 10));
Check($"K-weighting boosts 10 kHz (~+4 dB: {hiK.IntegratedLufs:0.00})", hiK.IntegratedLufs > -17 && hiK.IntegratedLufs < -15);

var loud = Sine(1000, -20, 10); var quiet = Sine(1000, -50, 10);
var gated = AudioAnalyzer.Analyze(loud.Concat(quiet).ToArray());
Check($"relative gate ignores quiet half ({gated.IntegratedLufs:0.00}, expect -20.0)", Math.Abs(gated.IntegratedLufs + 20.0) < 0.15);
var silence = AudioAnalyzer.Analyze(new float[48000 * 2 * 5]);
Check("silence → -inf LUFS", double.IsNegativeInfinity(silence.IntegratedLufs));

var tp = AudioAnalyzer.Analyze(Sine(12000, -6, 2, Math.PI / 4)); // fs/4 sine, 45°: sample peaks 0.707*A, true peak A
Check($"true peak > sample peak on inter-sample peaks (sample {tp.SamplePeakDbfs:0.00}, true {tp.TruePeakDbtp:0.00}, expect true≈-6.0)", tp.TruePeakDbtp > tp.SamplePeakDbfs + 2.5 && Math.Abs(tp.TruePeakDbtp + 6.02) < 0.35);
var tp0 = AudioAnalyzer.Analyze(Sine(1000, -1, 2));
Check($"1 kHz sine true peak ≈ sample peak ({tp0.TruePeakDbtp:0.00})", Math.Abs(tp0.TruePeakDbtp - tp0.SamplePeakDbfs) < 0.1);

Check($"correlation identical = +1 ({s1.StereoCorrelation:0.00})", s1.StereoCorrelation > 0.99);
var inv = AudioAnalyzer.Analyze(Sine(1000, -20, 3, invertR: true));
Check($"correlation inverted = -1 ({inv.StereoCorrelation:0.00})", inv.StereoCorrelation < -0.99);
Check($"crest factor of sine ≈3.01 dB ({s1.CrestFactorDb:0.00})", Math.Abs(s1.CrestFactorDb - 3.01) < 0.1);
Check($"RMS of -20 dBFS sine ≈ -23.0 ({s1.RmsDbfs:0.00})", Math.Abs(s1.RmsDbfs + 23.01) < 0.1);

var bands = AudioAnalyzer.Analyze(Sine(100, -20, 5)).BandBalance;
Check($"band balance: 100 Hz lands in Low ({string.Join(", ", bands.Select(b => b.Band + " " + b.RelativeDb.ToString("0")))})", bands.Count == 7 && bands[1].RelativeDb > -1);

// live meter agrees with offline
var live = new LoudnessMeter(false); live.Process(Sine(1000, -20, 4));
Check($"live momentary ≈ -20 ({live.MomentaryLufs:0.00}), short-term ≈ -20 ({live.ShortTermLufs:0.00})", Math.Abs(live.MomentaryLufs + 20) < 0.1 && Math.Abs(live.ShortTermLufs + 20) < 0.15);

// spectrum: full-scale sine reads ~0 dB in the right band
var ws = new System.Numerics.Complex[Spectrum.FftSize]; var pw = new double[Spectrum.FftSize / 2 + 1]; var bd = new double[48];
var sig = Sine(1000, 0, 0.2); var mono = new float[Spectrum.FftSize]; for (int i = 0; i < mono.Length; i++) mono[i] = sig[i * 2];
Spectrum.PowerSpectrum(mono, ws, pw); Spectrum.DisplayBands(pw, bd);
Check($"spectrum: 1 kHz 0 dBFS peak band ≈ 0 dB (max {bd.Max():0.0})", Math.Abs(bd.Max()) < 1.0);

// Measurement from the offline mixer matches the sum
var oc = new StemChannel("t", Sine(1000, -20, 3)); oc.GainDb = -6.0206f;
var om = AudioAnalyzer.Analyze(OfflineMixer.Render([oc]));
Check($"OfflineMixer applies fader: -20 LUFS -6 dB → ≈ -26 ({om.IntegratedLufs:0.00})", Math.Abs(om.IntegratedLufs + 26.02) < 0.1 || double.IsNegativeInfinity(om.IntegratedLufs) == false && Math.Abs(om.RmsDbfs + 29.03) < 0.1);

// ---------- Phase 4: Master bus, true-peak limiter & verified WAV export ----------
float[] ComplexMix(double secs)
{
    var n = (int)(48000 * secs); var o = new float[n * 2];
    var rng = new Random(12345);
    for (int i = 0; i < n; i++)
    {
        double t = i / 48000.0;
        // Kick-like transient every 0.5s + sub bass + mid synth + stereo hi-hat texture
        double beat = t % 0.5;
        double kick = beat < 0.08 ? Math.Sin(2 * Math.PI * (120 * Math.Exp(-beat * 25) + 45) * beat) * Math.Exp(-beat * 30) * 0.45 : 0;
        double bass = Math.Sin(2 * Math.PI * 65 * t) * 0.14;
        double padL = Math.Sin(2 * Math.PI * 330 * t) * 0.08 + Math.Sin(2 * Math.PI * 1320 * t) * 0.04;
        double padR = Math.Sin(2 * Math.PI * 331.5 * t) * 0.08 + Math.Sin(2 * Math.PI * 1318 * t) * 0.04;
        double hat = (rng.NextDouble() * 2 - 1) * 0.025 * (beat < 0.04 ? 1.0 : 0.2);
        o[i * 2] = (float)(kick + bass + padL + hat);
        o[i * 2 + 1] = (float)(kick + bass + padR - hat);
    }
    return o;
}

var mixSig = ComplexMix(8.0);
var m14 = FreedomMastering.Audio.Dsp.MasterProcessor.Process(mixSig, -14.0, "Balanced", 1.0);
Check($"Master -14 LUFS target: achieved {m14.After.IntegratedLufs:0.00} LUFS (±0.3)", Math.Abs(m14.After.IntegratedLufs + 14.0) <= 0.3);
Check($"Master -14 ceiling <= -1.0 dBTP (got {m14.After.TruePeakDbtp:0.00})", m14.After.TruePeakDbtp <= -0.98);
Check($"Master produces Engine Notes ({m14.Notes.Count} items)", m14.Notes.Count >= 3);

var m9 = FreedomMastering.Audio.Dsp.MasterProcessor.Process(mixSig, -9.0, "Club", 1.0);
Check($"Master -9 LUFS Club target: achieved {m9.After.IntegratedLufs:0.00} LUFS (±0.3)", Math.Abs(m9.After.IntegratedLufs + 9.0) <= 0.3);
Check($"Master -9 ceiling <= -0.3 dBTP (got {m9.After.TruePeakDbtp:0.00})", m9.After.TruePeakDbtp <= -0.28);

var m23 = FreedomMastering.Audio.Dsp.MasterProcessor.Process(mixSig, -23.0, "Acoustic", 1.0);
Check($"Master -23 LUFS Broadcast target: achieved {m23.After.IntegratedLufs:0.00} LUFS (±0.3)", Math.Abs(m23.After.IntegratedLufs + 23.0) <= 0.3);
Check($"Master -23 ceiling <= -1.0 dBTP (got {m23.After.TruePeakDbtp:0.00})", m23.After.TruePeakDbtp <= -0.98);

// Mono-bass fold test: mono 1 kHz + inverted 60 Hz should drop Side/Mid ratio sharply
var monoMid = Sine(1000, -18, 4.0); var wideSub = Sine(60, -18, 4.0, stereo: true, invertR: true);
for (int i = 0; i < monoMid.Length; i++) monoMid[i] += wideSub[i];
var mSub = FreedomMastering.Audio.Dsp.MasterProcessor.Process(monoMid, -14.0, "Balanced", 1.0);
Check($"Mono-bass folds 60 Hz side energy (Side/Mid before {mSub.Before.SideToMidDb:0.0} dB, after {mSub.After.SideToMidDb:0.0} dB)", mSub.After.SideToMidDb < mSub.Before.SideToMidDb - 10.0);

// Verified 24-bit WAV atomic export
var outWav = Path.Combine(dir, "master_verified.wav");
var ver = WavExporter.ExportAndVerify(m14.Audio, outWav, WavBitDepth.Pcm24, applyDither: true);
Check($"Exported 24-bit WAV exists ({ver.FileSizeBytes} bytes)", File.Exists(outWav) && ver.FileSizeBytes > 100000);
Check($"Exported WAV verified LUFS matches ±0.1 ({ver.VerifiedMeasurements.IntegratedLufs:0.00} vs {m14.After.IntegratedLufs:0.00})", Math.Abs(ver.VerifiedMeasurements.IntegratedLufs - m14.After.IntegratedLufs) < 0.1);
Check($"Exported WAV verified True Peak <= -1.0 ({ver.VerifiedMeasurements.TruePeakDbtp:0.00})", ver.VerifiedMeasurements.TruePeakDbtp <= -0.95);

// ---------- Phase 5: Audio fingerprinting & stem-aware auto-mix ----------
float[] SynthDrums(double secs)
{
    var n = (int)(48000 * secs); var o = new float[n * 2]; var rng = new Random(7);
    for (int i = 0; i < n; i++)
    {
        double t = i / 48000.0; double b = t % 0.5;
        double kick = b < 0.06 ? Math.Sin(2 * Math.PI * (140 * Math.Exp(-b * 35) + 48) * b) * Math.Exp(-b * 40) * 0.85 : 0;
        double hat = b > 0.25 && b < 0.28 ? (rng.NextDouble() * 2 - 1) * Math.Exp(-(b - 0.25) * 90) * 0.35 : 0;
        o[i * 2] = (float)(kick + hat); o[i * 2 + 1] = (float)(kick + hat);
    }
    return o;
}
float[] SynthBass(double secs) => Sine(65, -14, secs);
float[] SynthVocal(double secs) => Sine(900, -18, secs); // centered mid/presence
float[] SynthWidePad(double secs)
{
    var n = (int)(48000 * secs); var o = new float[n * 2];
    for (int i = 0; i < n; i++)
    {
        double t = i / 48000.0;
        o[i * 2] = (float)(Math.Sin(2 * Math.PI * 440 * t) * 0.12 + Math.Sin(2 * Math.PI * 660 * t) * 0.08);
        o[i * 2 + 1] = (float)(Math.Sin(2 * Math.PI * 443 * t) * 0.12 - Math.Sin(2 * Math.PI * 662 * t) * 0.08);
    }
    return o;
}

var chDrums = new StemChannel("Audio Track 1 copy.wav", SynthDrums(6));
var chBass  = new StemChannel("Audio Track 2 copy.wav", SynthBass(6));
var chVoc   = new StemChannel("Audio Track 3 copy.wav", SynthVocal(6));
var chPad   = new StemChannel("Audio Track 4 copy.wav", SynthWidePad(6));

var fpDrums = FreedomMastering.Audio.Mixing.StemFingerprinter.Classify(chDrums);
var fpBass  = FreedomMastering.Audio.Mixing.StemFingerprinter.Classify(chBass);
var fpVoc   = FreedomMastering.Audio.Mixing.StemFingerprinter.Classify(chVoc);
var fpPad   = FreedomMastering.Audio.Mixing.StemFingerprinter.Classify(chPad);

Check($"Fingerprint classifies Drums from audio only ({fpDrums.Role}, {fpDrums.Confidence:0.00})", fpDrums.Role == "Drums");
Check($"Fingerprint classifies Bass from audio only ({fpBass.Role}, {fpBass.Confidence:0.00})", fpBass.Role == "Bass");
Check($"Fingerprint classifies Vocals from audio only ({fpVoc.Role}, {fpVoc.Confidence:0.00})", fpVoc.Role == "Vocals");
Check($"Fingerprint classifies wide pad as Synth/FX ({fpPad.Role}, {fpPad.Confidence:0.00})", fpPad.Role is "Synth" or "FX");

var mixRes = FreedomMastering.Audio.Mixing.AutoMixEngine.Process(
    [new(chDrums, "Drums", "Track 1"), new(chBass, "Bass", "Track 2"), new(chVoc, "Vocals", "Track 3"), new(chPad, "Synth", "Track 4")],
    "Balanced", "punchy, vocals up front", 1.0);
Check($"AutoMix produces headroom-safe mix (peak {mixRes.MixMeasurements.SamplePeakDbfs:0.0} dBFS)", mixRes.MixMeasurements.SamplePeakDbfs <= -0.9);
Check($"AutoMix logs unmasking notes ({mixRes.Notes.Count} notes)", mixRes.Notes.Any(n => n.Contains("Unmasking: Drums")) && mixRes.Notes.Any(n => n.Contains("Unmasking: Vocals")));

var fullMaster = FreedomMastering.Audio.Dsp.MasterProcessor.Process(mixRes.MixAudio, -14.0, "Balanced", 1.0);
Check($"Full Mix -> Master pipeline hits -14 LUFS ({fullMaster.After.IntegratedLufs:0.00} LUFS, TP {fullMaster.After.TruePeakDbtp:0.00} dBTP)",
    Math.Abs(fullMaster.After.IntegratedLufs + 14.0) <= 0.3 && fullMaster.After.TruePeakDbtp <= -0.98);

// ---------- Phases 6-7: Vocal Rider, Reverbs, Section Automation, Reference Match & Manual Override ----------
// 1. Vocal Rider: quiet vocal against louder backing gets positive lift, bounded <= +3 dB
var quietVoc = new StemChannel("voc.wav", Sine(900, -28, 4));
var loudBack = new StemChannel("back.wav", Sine(200, -14, 4));
var rCurve = FreedomMastering.Audio.Mixing.VocalRider.ComputeGainCurve(quietVoc, [loudBack], 3.0, out var rMin, out var rMax);
Check($"VocalRider lifts quiet vocal within ±3 dB (min {rMin:0.0}, max {rMax:+0.0} dB)", rMax > 1.0 && rMax <= 3.05 && rMin >= -3.05);

// 2. Section Detection: 4s quiet Breakdown + 4s medium Verse + 4s loud Drop -> >= 2 sections
var dynTrack = Sine(220, -28, 4).Concat(Sine(220, -18, 4)).Concat(Sine(220, -10, 4)).ToArray();
var secs = FreedomMastering.Audio.Mixing.SectionAnalyzer.Detect([new StemChannel("song.wav", dynTrack)], 1.0);
Check($"SectionAnalyzer detects dynamic structure ({secs.Count} sections: {string.Join(" -> ", secs.Select(s => s.Label))})", secs.Count >= 2);

// 3. StudioReverb: impulse produces wet tail and stays finite
var rev = new FreedomMastering.Audio.Mixing.StudioReverb(FreedomMastering.Audio.Mixing.ReverbSpace.Plate, 0.25);
double tailEnergy = 0;
for (int i = 0; i < 12000; i++) { rev.ProcessSample(i == 0 ? 1.0 : 0.0, i == 0 ? 1.0 : 0.0, out var ol, out var or); if (i > 1500) tailEnergy += ol * ol + or * or; }
Check($"StudioReverb Plate produces smooth wet tail (tail energy {tailEnergy:0.0000})", tailEnergy > 0.0001 && double.IsFinite(tailEnergy));

// 4. Reference Track Matching: bright reference steers MasterProcessor while still hitting -14 LUFS
var refPath = Make("bright_ref.wav", 48000, 2, 7000, 0.25);
var refProf = FreedomMastering.Audio.Dsp.ReferenceProfile.Load(refPath);
var mRef = FreedomMastering.Audio.Dsp.MasterProcessor.Process(mixSig, -14.0, "Balanced", 1.0, default, refProf);
Check($"Reference match hits -14 LUFS ({mRef.After.IntegratedLufs:0.00} LUFS) & logs reference", Math.Abs(mRef.After.IntegratedLufs + 14.0) <= 0.3 && mRef.Notes.Any(n => n.Contains("Reference matched")));

// 5. Manual fader override re-render preserves loudness target
chVoc.GainDb = +4.0f;
var ovMix = FreedomMastering.Audio.Mixing.AutoMixEngine.ReRenderWithManualOverrides(
    mixRes.Plans, [new(chDrums, "Drums", "T1"), new(chBass, "Bass", "T2"), new(chVoc, "Vocals", "T3"), new(chPad, "Synth", "T4")], 1.0);
var ovMaster = FreedomMastering.Audio.Dsp.MasterProcessor.Process(ovMix.MixAudio, -14.0, "Balanced", 1.0);
Check($"Manual override re-render keeps -14 LUFS locked ({ovMaster.After.IntegratedLufs:0.00} LUFS, TP {ovMaster.After.TruePeakDbtp:0.00})",
    Math.Abs(ovMaster.After.IntegratedLufs + 14.0) <= 0.3 && ovMaster.After.TruePeakDbtp <= -0.98);

// ---------- Phase 9: LLM JSON validator, clamping & DSP integration ----------
var wildJson = """
Here is your mix plan:
{
  "summary": "Punchy hiphop polish with tight sub.",
  "stems": [
    { "stemName": "Track 1", "gainDeltaDb": 45.0, "panOffset": -2.0, "presenceDeltaDb": 10.0, "lowMidCutDeltaDb": -9.0, "reverbScale": 5.0, "reason": "lift drums" }
  ],
  "master": { "lowShelfDeltaDb": 12.0, "midMudDeltaDb": -1.5, "highShelfDeltaDb": 1.2, "sideAirDeltaDb": 1.0, "widthScale": 3.0, "reason": "add sparkle" }
}
""";
var parsed = FreedomMastering.AI.LlmGuidanceParser.ParseAndValidate(wildJson, "OpenAI", "gpt-4o-mini");
Check($"LLM parser extracts & clamps stem gain to <= 6 dB (got {parsed.Stems[0].GainDeltaDb:0.0})", parsed.Stems[0].GainDeltaDb == 6.0 && parsed.Stems[0].PanOffset == -0.35 && parsed.Stems[0].ReverbScale == 2.0);
Check($"LLM parser clamps master lowShelf <= 3 dB & width <= 1.25 (got {parsed.Master.LowShelfDeltaDb:0.0}, {parsed.Master.WidthScale:0.00})", parsed.Master.LowShelfDeltaDb == 3.0 && parsed.Master.WidthScale == 1.25);

bool rejectedBad = false;
try { FreedomMastering.AI.LlmGuidanceParser.ParseAndValidate("not json at all", "OpenAI", "test"); } catch (FormatException) { rejectedBad = true; }
Check("LLM parser rejects non-JSON response", rejectedBad);

var llmNudges = parsed.Stems.Select(s => new FreedomMastering.Audio.Mixing.StemNudge(s.StemName, s.GainDeltaDb, s.PanOffset, s.PresenceDeltaDb, s.LowMidCutDeltaDb, s.ReverbScale, s.Reason)).ToList();
var llmMasterNudge = new FreedomMastering.Audio.Dsp.MasterNudge(parsed.Master.LowShelfDeltaDb, parsed.Master.MidMudDeltaDb, parsed.Master.HighShelfDeltaDb, parsed.Master.SideAirDeltaDb, parsed.Master.WidthScale, parsed.Master.Reason);
var llmMix = FreedomMastering.Audio.Mixing.AutoMixEngine.Process([new(chDrums, "Drums", "Track 1"), new(chBass, "Bass", "Track 2")], "Balanced", "punchy", 1.0, default, llmNudges);
var llmMaster = FreedomMastering.Audio.Dsp.MasterProcessor.Process(llmMix.MixAudio, -14.0, "Balanced", 1.0, default, null, llmMasterNudge);
Check($"LLM-guided Mix -> Master still hits -14 LUFS & ceiling ({llmMaster.After.IntegratedLufs:0.00} LUFS, TP {llmMaster.After.TruePeakDbtp:0.00})",
    Math.Abs(llmMaster.After.IntegratedLufs + 14.0) <= 0.3 && llmMaster.After.TruePeakDbtp <= -0.98 && llmMaster.Notes.Any(n => n.Contains("AI Master nudge")));

// ---------- Phase 10: Clean Stems, Pitch Report, MP3 Export & Deliver ----------
// 1. Clean Stems removes DC offset & gates silence
var dirty = Sine(440, -18, 2).Concat(new float[48000 * 2 * 2]).ToArray();
for (int i = 0; i < dirty.Length; i++) dirty[i] += 0.15f; // huge DC offset
var (cleaned, cRep) = FreedomMastering.Audio.Tools.StemCleaner.Clean(new StemChannel("dirty.wav", dirty), "Dirty");
double avgDcAfter = cleaned.Samples.Average(x => (double)x);
Check($"StemCleaner removes DC offset ({Math.Abs(avgDcAfter):0.0000} < 0.005) & gates silence ({cRep.GatedPercent:0.0}%)", Math.Abs(avgDcAfter) < 0.005 && cRep.GatedPercent > 30);

// 2. PitchDetector: pure 440 Hz -> A, ~0 cents; 448 Hz (+31 cents) -> flagged out of tune
var pA4 = FreedomMastering.Audio.Tools.PitchDetector.Analyze(new StemChannel("a4.wav", Sine(440, -16, 2)), "A4", "Vocals");
Check($"PitchDetector 440 Hz -> A ±2 cents ({pA4.DominantNote}, ±{pA4.MedianAbsCents:0.0}c)", pA4.DominantNote == "A" && pA4.MedianAbsCents < 2.0);
var pSharp = FreedomMastering.Audio.Tools.PitchDetector.Analyze(new StemChannel("sharp.wav", Sine(448, -16, 2)), "Sharp", "Vocals");
Check($"PitchDetector flags 448 Hz (+31c) out of tune ({pSharp.OutOfTunePercent:0.0}% >25c)", pSharp.OutOfTunePercent > 80);

// 3. Verified MP3 320 kbps export
var outMp3 = Path.Combine(dir, "master_verified.mp3");
var mp3Ver = Mp3Exporter.ExportAndVerify(m14.Audio, outMp3, 320000);
Check($"Exported MP3 verified ({mp3Ver.FileSizeBytes} bytes, {mp3Ver.VerifiedMeasurements.IntegratedLufs:0.00} LUFS)", File.Exists(outMp3) && Math.Abs(mp3Ver.VerifiedMeasurements.IntegratedLufs + 14.0) < 0.6);

// 4. Deliver Instrumental + Delivery Report
var instRes = DeliveryExporter.RenderAlternateVersion(
    [new(chDrums, "Drums", "T1"), new(chBass, "Bass", "T2"), new(chVoc, "Vocals", "T3")],
    AlternateVersion.Instrumental, "Balanced", "", -14.0, 1.0);
var repFile = DeliveryExporter.WriteDeliveryReport(outWav, "Instrumental", -14.0, instRes.After, "test");
Check($"Deliver Instrumental hits -14 LUFS ({instRes.After.IntegratedLufs:0.00}) & writes report", Math.Abs(instRes.After.IntegratedLufs + 14.0) <= 0.3 && File.Exists(repFile));

// ---------- Audit P0: LiveBounceRenderer playback-to-export parity ----------
chVoc.RealtimeStrip.Update(FreedomMastering.Audio.Plugins.VintageStripParams.DefaultFor(FreedomMastering.Audio.Plugins.SignatureStripKind.VoxPro));
chVoc.UseRealtimeStrip = true;
var warmTone = new MasterToneState(Enabled: true, Voicing: "WARM", SensitivityDb: 4.0, LowsDb: 3.0, MidsDb: 1.0, HighsDb: -1.5, Compress: 0.4, OutputDb: 0);
var manualOv = new FreedomMastering.Audio.Dsp.MasterManualOverrides(LowDb: 1.5, HighDb: 1.0, EnableDeEsser: true, EnableMultiband: true, EnableLimiter: true, CustomCeilingDbtp: -1.0);
var lb = LiveBounceRenderer.RenderMaster([chDrums, chBass, chVoc], manualOv, warmTone, -14.0);
Check($"LiveBounceRenderer parity hits -14 LUFS ({lb.Measurements.IntegratedLufs:0.00} LUFS) & ceiling <= -1.0 ({lb.Measurements.TruePeakDbtp:0.00})",
    Math.Abs(lb.Measurements.IntegratedLufs + 14.0) <= 0.3 && lb.Measurements.TruePeakDbtp <= -0.98);
// High-crest drum-heavy WAV export parity test (-14 and -9 LUFS)
var lb9 = LiveBounceRenderer.RenderMaster([chDrums, chBass, chVoc], manualOv with { CustomCeilingDbtp = -0.3 }, warmTone, -9.0);
var wav9 = Path.Combine(dir, "live_bounce_9.wav");
var v9 = WavExporter.ExportAndVerify(lb9.Audio, wav9, WavBitDepth.Pcm24, true);
Check($"High-crest LiveBounce WAV -9 LUFS: verified {v9.VerifiedMeasurements.IntegratedLufs:0.00} LUFS, TP {v9.VerifiedMeasurements.TruePeakDbtp:0.00}",
    Math.Abs(v9.VerifiedMeasurements.IntegratedLufs + 9.0) <= 0.3 && v9.VerifiedMeasurements.TruePeakDbtp <= -0.25);

// 5. Export Stems ZIP for Sequence (sample-aligned + channel strips + manifest)
var shortStem = new StemChannel("short.wav", Sine(330, -18, 2)); // 2s vs 4s others
var zipOut = Path.Combine(dir, "secuencia_stems.zip");
var zipRes = DeliveryExporter.ExportStemsZip(
    [new(chDrums, "Drums", "Drums"), new(chVoc, "Vocals", "Lead Vocal"), new(shortStem, "Keys", "Pad")],
    zipOut, includeMixProcessing: true, engineNotes: "test sequence");
using (var za = System.IO.Compression.ZipFile.OpenRead(zipOut))
{
    var wavEntries = za.Entries.Where(e => e.Name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)).ToList();
    var hasManifest = za.Entries.Any(e => e.Name == "00_Secuencia_Info.txt");
    var sameDuration = zipRes.Stems.Select(s => Math.Round(s.VerifiedMeasurements.DurationSeconds, 2)).Distinct().Count() == 1;
    Check($"ExportStemsZip creates valid ZIP ({wavEntries.Count} aligned WAVs + manifest, {zipRes.ZipSizeBytes} bytes)",
        zipRes.StemCount == 3 && wavEntries.Count == 3 && hasManifest && sameDuration);
}
Console.WriteLine(fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
return fails;
