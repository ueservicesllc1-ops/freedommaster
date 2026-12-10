namespace FreedomMastering.Audio.Plugins;

public enum SignatureStripKind { VoxPro, BassFat, DrumSlam, GuitarTone, StudioPolish }

/// <summary>
/// Macro settings for a Freedom Signature Series channel strip (Maserati VX1/B72/DRM/GTi/GRP philosophy:
/// tailored multi-stage analog-modeled chains controlled by 5 musical macros + Sensitivity).
/// </summary>
public sealed record SignatureStripSettings(
    SignatureStripKind Kind,
    bool Bypass = false,
    double SensitivityDb = 0.0, // -12..+12 dB drive into analog tube/comp stage
    double Punch = 35.0,        // 0..100 % (Transient Shaper / FET-Opto comp)
    double BodyDb = 0.0,        // -6..+6 dB (Bass harmonic exciter / Pultec low warmth)
    double AirDb = 0.0,         // -6..+6 dB (Smooth presence/air shelf + vocal de-esser)
    double Space = 0.0)         // 0..100 % (Slap delay on vocals / micro-doubler on guitars)
{
    public string DisplayName => Kind switch
    {
        SignatureStripKind.VoxPro => "Freedom VoxPro",
        SignatureStripKind.BassFat => "Freedom BassFat",
        SignatureStripKind.DrumSlam => "Freedom DrumSlam",
        SignatureStripKind.GuitarTone => "Freedom GuitarTone",
        _ => "Freedom StudioPolish",
    };

    public string ShortTag => Kind switch
    {
        SignatureStripKind.VoxPro => "VoxPro",
        SignatureStripKind.BassFat => "BassFat",
        SignatureStripKind.DrumSlam => "DrumSlam",
        SignatureStripKind.GuitarTone => "GuitarTone",
        _ => "Polish",
    };

    public static SignatureStripKind KindForRole(string role) => role switch
    {
        "Vocals" => SignatureStripKind.VoxPro,
        "Bass" => SignatureStripKind.BassFat,
        "Drums" => SignatureStripKind.DrumSlam,
        "Guitar" => SignatureStripKind.GuitarTone,
        _ => SignatureStripKind.StudioPolish,
    };

    public static SignatureStripSettings DefaultForRole(string role, Measurements m, double engineAmount = 1.0)
    {
        var amt = Math.Clamp(engineAmount, 0, 1);
        var kind = KindForRole(role);
        return kind switch
        {
            SignatureStripKind.VoxPro => new(kind, Bypass: false, SensitivityDb: Math.Round(1.5 * amt, 1), Punch: Math.Round(45 * amt), BodyDb: 0.0, AirDb: Math.Round(1.5 * amt, 1), Space: Math.Round(22 * amt)),
            SignatureStripKind.BassFat => new(kind, Bypass: false, SensitivityDb: Math.Round(2.0 * amt, 1), Punch: Math.Round(40 * amt), BodyDb: Math.Round(2.0 * amt, 1), AirDb: 0.0, Space: 0),
            SignatureStripKind.DrumSlam => new(kind, Bypass: false, SensitivityDb: Math.Round(1.5 * amt, 1), Punch: Math.Round(45 * amt), BodyDb: Math.Round(1.0 * amt, 1), AirDb: Math.Round(0.8 * amt, 1), Space: 0),
            SignatureStripKind.GuitarTone => new(kind, Bypass: false, SensitivityDb: Math.Round(1.5 * amt, 1), Punch: Math.Round(30 * amt), BodyDb: 0.0, AirDb: Math.Round(0.8 * amt, 1), Space: m.StereoCorrelation > 0.85 ? Math.Round(25 * amt) : 0),
            _ => new(kind, Bypass: false, SensitivityDb: Math.Round(1.0 * amt, 1), Punch: Math.Round(20 * amt), BodyDb: 0.0, AirDb: Math.Round(0.6 * amt, 1), Space: 0),
        };
    }

    public string Describe()
        => Bypass ? $"{DisplayName} (Bypass)" : $"{DisplayName} [Sens {SensitivityDb:+0.0;-0.0} dB, Punch {Punch:0}%, Body {BodyDb:+0.0;-0.0}, Air {AirDb:+0.0;-0.0}, Space {Space:0}%]";
}

/// <summary>Executes a Freedom Signature Series strip on a stereo stem buffer.</summary>
public static class SignatureStripProcessor
{
    public static void ProcessInPlace(float[] stereo, SignatureStripSettings s, CancellationToken ct = default)
    {
        if (s.Bypass || stereo.Length == 0) return;

        var sat = new AnalogSaturator4x();
        var punchNorm = Math.Clamp(s.Punch / 100.0, 0.0, 1.0);
        var spaceNorm = Math.Clamp(s.Space / 100.0, 0.0, 1.0);
        var driveDb = Math.Clamp(s.SensitivityDb, -12, 12);

        switch (s.Kind)
        {
            case SignatureStripKind.VoxPro:
                // VX1-style: dynamic de-esser -> warm 4x tube preamp -> contour EQ -> smooth Opto comp -> clean slap delay
                VocalDeEsser.ProcessInPlace(stereo, 0.65, ct);
                if (driveDb > -4) sat.ProcessInPlace(stereo, driveDb + 3.0, 0.22 + Math.Max(0, driveDb) * 0.02, ct);
                new FreedomEqPlugin { LowShelfHz = 140, LowShelfDb = s.BodyDb * 0.6, PresenceHz = 3400, PresenceDb = s.AirDb * 0.55, HighShelfHz = 10500, HighShelfDb = s.AirDb * 0.65 }.ProcessInPlace(stereo, ct);
                if (punchNorm > 0.05)
                    new FreedomCompressorPlugin { ThresholdDb = -20 - punchNorm * 6, Ratio = 2.0 + punchNorm * 2.0, KneeDb = 8, AttackMs = 10, ReleaseMs = 95, MakeupDb = punchNorm * 1.8, Mix = 0.85 }.ProcessInPlace(stereo, ct);
                if (spaceNorm > 0.02)
                    new FreedomDelayPlugin { DelayLeftMs = 92, DelayRightMs = 132, Feedback = 0.18, WetMix = spaceNorm * 0.22 }.ProcessInPlace(stereo, ct);
                break;

            case SignatureStripKind.BassFat:
                // B72-style: psychoacoustic bass harmonic exciter -> warm 4x tape/tube -> tight sub compressor
                if (s.BodyDb > 0.2) BassHarmonicExciter.ProcessInPlace(stereo, Math.Clamp(s.BodyDb / 6.0, 0, 1), ct);
                if (driveDb > -4) sat.ProcessInPlace(stereo, driveDb + 3.5, 0.28 + Math.Max(0, driveDb) * 0.02, ct);
                new FreedomEqPlugin { LowShelfHz = 75, LowShelfDb = s.BodyDb * 0.5, PresenceHz = 900, PresenceDb = s.AirDb * 0.5 }.ProcessInPlace(stereo, ct);
                if (punchNorm > 0.05)
                    new FreedomCompressorPlugin { ThresholdDb = -18 - punchNorm * 5, Ratio = 2.5 + punchNorm * 2.0, KneeDb = 6, AttackMs = 18, ReleaseMs = 110, MakeupDb = punchNorm * 1.5, Mix = 1.0 }.ProcessInPlace(stereo, ct);
                break;

            case SignatureStripKind.DrumSlam:
                // DRM-style: transient shaper -> 4x tape punch -> parallel NY compression -> Pultec weight/air
                if (punchNorm > 0.05) TransientShaper.ProcessInPlace(stereo, punchNorm * 0.75, ct);
                if (driveDb > -4) sat.ProcessInPlace(stereo, driveDb + 4.0, 0.20 + Math.Max(0, driveDb) * 0.02, ct);
                new FreedomEqPlugin { LowShelfHz = 70, LowShelfDb = s.BodyDb * 0.6, HighShelfHz = 9500, HighShelfDb = s.AirDb * 0.6 }.ProcessInPlace(stereo, ct);
                if (punchNorm > 0.08)
                    new FreedomCompressorPlugin { ThresholdDb = -26, Ratio = 6.0, KneeDb = 4, AttackMs = 4, ReleaseMs = 70, MakeupDb = 4.5, Mix = punchNorm * 0.30 }.ProcessInPlace(stereo, ct);
                break;

            case SignatureStripKind.GuitarTone:
                // GTi-style: warm 4x tube harmonics -> mid presence polish -> gentle comp -> optional micro-doubler
                if (driveDb > -4) sat.ProcessInPlace(stereo, driveDb + 4.0, 0.25 + Math.Max(0, driveDb) * 0.025, ct);
                new FreedomEqPlugin { LowShelfHz = 150, LowShelfDb = s.BodyDb * 0.5, PresenceHz = 2800, PresenceDb = s.AirDb * 0.5, HighShelfHz = 8500, HighShelfDb = s.AirDb * 0.4 }.ProcessInPlace(stereo, ct);
                if (punchNorm > 0.05)
                    new FreedomCompressorPlugin { ThresholdDb = -18 - punchNorm * 4, Ratio = 2.0 + punchNorm * 1.2, KneeDb = 6, AttackMs = 18, ReleaseMs = 120, Mix = 0.9 }.ProcessInPlace(stereo, ct);
                if (spaceNorm > 0.02)
                    MicroDoubler.ProcessInPlace(stereo, spaceNorm * 0.22, ct);
                break;

            default: // StudioPolish (Keys, Synth, Strings, FX)
                if (driveDb > -4) sat.ProcessInPlace(stereo, driveDb + 2.5, 0.16 + Math.Max(0, driveDb) * 0.015, ct);
                new FreedomEqPlugin { LowShelfHz = 130, LowShelfDb = s.BodyDb * 0.5, HighShelfHz = 9500, HighShelfDb = s.AirDb * 0.6 }.ProcessInPlace(stereo, ct);
                if (punchNorm > 0.05)
                    new FreedomCompressorPlugin { ThresholdDb = -18 - punchNorm * 4, Ratio = 1.6 + punchNorm * 0.8, KneeDb = 8, AttackMs = 20, ReleaseMs = 140, Mix = 0.85 }.ProcessInPlace(stereo, ct);
                if (spaceNorm > 0.02)
                    MicroDoubler.ProcessInPlace(stereo, spaceNorm * 0.18, ct);
                break;
        }
    }
}
