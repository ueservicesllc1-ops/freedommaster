using FreedomMastering.Audio.Plugins;

namespace FreedomMastering.Audio.Dsp;

public sealed record MasterRenderResult(
    float[] Audio,
    Measurements Before,
    Measurements After,
    MasterChainParams Params,
    double AppliedMakeupDb,
    double MaxLimiterGrDb,
    IReadOnlyList<string> Notes);

/// <summary>User's manual edits on the Master Console (4-band draggable EQ + individual Master Bus plugin toggles/params).</summary>
public sealed record MasterManualOverrides(
    double LowHz = 90,
    double LowDb = 0,
    double LowMidHz = 280,
    double LowMidDb = 0,
    double PresenceHz = 2400,
    double PresenceDb = 0,
    double HighHz = 9500,
    double HighDb = 0,
    bool EnableDeEsser = false,
    double DeEsserAmount = 0.45,
    bool EnableMultiband = true,
    double MultibandStrength = 1.0,
    bool EnableLimiter = true,
    double? CustomCeilingDbtp = null);

/// <summary>
/// Modular studio mastering rack:
/// 1. Freedom EQ-5 (Sub HPF + tonal EQ + M/S polish)
/// 2. Freedom Stereo Imager (phase-coherent LR4 mono-bass + width — zero comb-filtering)
/// 3. Freedom Multiband-3 (phase-coherent LR4 3-band dynamics)
/// 4. Freedom Bus Comp (soft-knee stereo glue)
/// 5. Freedom True-Peak Limiter (smooth 5 ms lookahead ramp, dual-stage release, closed-loop LUFS targeting)
/// </summary>
public static class MasterProcessor
{
    public static MasterRenderResult Process(
        float[] stereoInput,
        double targetLufs,
        string profile,
        double engineAmount = 1.0,
        CancellationToken ct = default,
        ReferenceProfile? reference = null,
        MasterNudge? llmNudge = null,
        MasterManualOverrides? manual = null)
    {
        var before = AudioAnalyzer.Analyze(stereoInput, ct);
        if (stereoInput.Length == 0 || double.IsNegativeInfinity(before.IntegratedLufs))
        {
            var emptyParams = MasterChainParams.FromAnalysis(before, targetLufs, profile, engineAmount, reference, llmNudge).Params;
            return new MasterRenderResult(Array.Empty<float>(), before, before, emptyParams, 0, 0, ["Sin señal de audio para masterizar."]);
        }

        var (p, notes) = MasterChainParams.FromAnalysis(before, targetLufs, profile, engineAmount, reference, llmNudge);
        if (manual?.CustomCeilingDbtp is double cc)
            p = p with { CeilingDbtp = Math.Clamp(cc, -3.0, -0.1) };

        var buf = new float[stereoInput.Length];
        Array.Copy(stereoInput, buf, stereoInput.Length);

        // 1. Freedom EQ-5 (Tonal + M/S + Manual 4-band EQ overrides)
        var eq = new FreedomEqPlugin
        {
            HighPassHz = p.HighPassHz,
            LowShelfHz = manual?.LowHz ?? 90,
            LowShelfDb = manual is not null ? manual.LowDb : p.LowShelfDb,
            LowMidHz = manual?.LowMidHz ?? 280,
            LowMidDb = manual is not null ? manual.LowMidDb : 0,
            PresenceHz = manual?.PresenceHz ?? 2400,
            PresenceDb = manual is not null ? manual.PresenceDb : 0,
            HighShelfHz = manual?.HighHz ?? 9500,
            HighShelfDb = manual is not null ? manual.HighDb : p.HighShelfDb,
            MidCutHz = 280,
            MidCutDb = p.MidMudCutDb,
            SideAirHz = 11000,
            SideAirDb = p.SideAirDb,
        };
        eq.ProcessInPlace(buf, ct);

        // 1b. Optional Master De-Esser
        if (manual is { EnableDeEsser: true })
        {
            VocalDeEsser.ProcessInPlace(buf, manual.DeEsserAmount, ct);
            notes.Add($"[Freedom Master De-Esser] active ({manual.DeEsserAmount * 100:0}%)");
        }

        // 2. Freedom Stereo Imager (phase-coherent LR4 mono-bass + stereo width)
        var stereo = new FreedomStereoPlugin
        {
            MonoBassHz = p.MonoBassHz,
            Width = p.StereoWidth,
        };
        stereo.ProcessInPlace(buf, ct);

        // 3. Freedom Multiband-3 (gentle 3-band LR4 control)
        var mbStr = manual?.MultibandStrength ?? 1.0;
        var mb = new FreedomMultibandPlugin
        {
            Bypass = (manual is not null && !manual.EnableMultiband) || p.EngineAmount < 0.1 || mbStr <= 0.05,
            LowCrossHz = 140,
            HighCrossHz = 3500,
            LowThreshDb = p.GlueThresholdDb - 1.0 - (mbStr - 1.0) * 4.0,
            LowRatio = 1.0 + ((profile is "Club" or "Hip-Hop" or "Bass-Heavy" ? 1.2 : 0.7) * mbStr),
            MidThreshDb = p.GlueThresholdDb + 1.0 - (mbStr - 1.0) * 4.0,
            MidRatio = 1.0 + 0.5 * mbStr,
            HighThreshDb = p.GlueThresholdDb - 3.0 - (mbStr - 1.0) * 4.0,
            HighRatio = 1.0 + 0.6 * mbStr,
        };
        mb.ProcessInPlace(buf, ct);
        if (!mb.Bypass) notes.Add($"[{mb.Name}] {mb.DescribeSettings()}");

        // 4. Freedom Bus Comp (soft-knee stereo glue)
        var glue = new FreedomCompressorPlugin
        {
            Bypass = p.GlueRatio <= 1.01,
            ThresholdDb = p.GlueThresholdDb + 1.5,
            Ratio = p.GlueRatio,
            KneeDb = 6.0,
            AttackMs = 22.0,
            ReleaseMs = 150.0,
            Mix = 1.0,
        };
        glue.ProcessInPlace(buf, ct);
        if (!glue.Bypass && glue.LastMaxGrDb > 0.15)
            notes.Add($"[{glue.Name}] {glue.DescribeSettings()}");

        // 5. Closed-loop loudness targeting with Freedom True-Peak Limiter
        var preLimit = AudioAnalyzer.Analyze(buf, ct);
        var makeupDb = Math.Clamp(p.TargetLufs - preLimit.IntegratedLufs, -24.0, 24.0);
        float[] mastered = [];
        Measurements after = preLimit;
        var limiter = new FreedomLimiterPlugin
        {
            Bypass = manual is not null && !manual.EnableLimiter,
            CeilingDbtp = p.CeilingDbtp,
            SoftClipAmount = p.EnableSoftClip ? Math.Clamp(p.SoftClipDriveDb / 3.0, 0.0, 0.65) : 0.0,
        };

        if (limiter.Bypass)
        {
            mastered = buf;
            after = preLimit;
            notes.Add($"[{limiter.Name}] BYPASSED");
        }
        else
        {
            for (var iter = 0; iter < 6; iter++)
            {
                ct.ThrowIfCancellationRequested();
                mastered = new float[buf.Length];
                Array.Copy(buf, mastered, buf.Length);

                limiter.MakeupDb = makeupDb;
                limiter.ProcessInPlace(mastered, ct);
                after = AudioAnalyzer.Analyze(mastered, ct);

                if (after.TruePeakDbtp > p.CeilingDbtp + 0.02)
                {
                    var trim = (float)Math.Pow(10.0, (p.CeilingDbtp - after.TruePeakDbtp - 0.03) / 20.0);
                    for (var k = 0; k < mastered.Length; k++) mastered[k] *= trim;
                    after = AudioAnalyzer.Analyze(mastered, ct);
                }

                var err = p.TargetLufs - after.IntegratedLufs;
                if (Math.Abs(err) <= 0.25) break;
                makeupDb = Math.Clamp(makeupDb + err * 1.15, -24.0, 30.0);
            }
            notes.Add($"[{limiter.Name}] {limiter.DescribeSettings()}");
        }
        notes.Add($"Result: {after.IntegratedLufs:0.0} LUFS (target {p.TargetLufs:0.0}), true peak {after.TruePeakDbtp:0.00} dBTP");

        return new MasterRenderResult(mastered, before, after, p, makeupDb, limiter.LastMaxGrDb, notes);
    }
}
