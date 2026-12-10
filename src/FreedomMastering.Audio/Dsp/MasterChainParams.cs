namespace FreedomMastering.Audio.Dsp;

public sealed record MasterNudge(double LowShelfDeltaDb, double MidMudDeltaDb, double HighShelfDeltaDb, double SideAirDeltaDb, double WidthScale, string Reason);

/// <summary>Explicit, deterministic parameters for the master bus chain.</summary>
public sealed record MasterChainParams(
    double TargetLufs,
    double CeilingDbtp,
    string Profile,
    double EngineAmount,
    double HighPassHz,
    double LowShelfDb,
    double MidMudCutDb,
    double HighShelfDb,
    double SideAirDb,
    double MonoBassHz,
    double StereoWidth,
    double GlueThresholdDb,
    double GlueRatio,
    double SaturationAmount,
    bool EnableSoftClip,
    double SoftClipDriveDb)
{
    /// <summary>
    /// Derives mastering parameters strictly from measured audio + target + profile.
    /// Applies only what the measurements justify (never blind presets).
    /// </summary>
    public static (MasterChainParams Params, List<string> Reasons) FromAnalysis(
        Measurements m,
        double targetLufs,
        string profile,
        double engineAmount,
        ReferenceProfile? reference = null,
        MasterNudge? llmNudge = null)
    {
        var amt = Math.Clamp(engineAmount, 0.0, 1.0);
        var reasons = new List<string>();
        var ceiling = targetLufs >= -10.0 ? -0.3 : -1.0;

        // Read measured band balance relative to total energy (dB).
        double Band(string name, double fallback)
        {
            foreach (var (b, db) in m.BandBalance)
                if (string.Equals(b, name, StringComparison.OrdinalIgnoreCase)) return db;
            return fallback;
        }

        var subDb = Band("Sub", -18);
        var lowDb = Band("Low", -7);
        var lowMidDb = Band("Low-mid", -10);
        var highDb = Band("High", -18);
        var airDb = Band("Air", -24);

        // Profile target curve offsets.
        double lowBias = profile switch
        {
            "Bass-Heavy" or "Club" or "Hip-Hop" => +1.2,
            "Rock / Live" => +0.8,
            "Acoustic" => -0.5,
            _ => 0.0,
        };
        double airBias = profile switch
        {
            "Vocal-Forward" or "Club" => +1.0,
            "Rock / Live" => +0.7,
            "Acoustic" => +0.4,
            "Bass-Heavy" => +0.5,
            _ => 0.8,
        };

        // 1. Sub-rumble HPF (26 Hz unless Acoustic).
        var hpf = profile == "Acoustic" ? 20.0 : 26.0;
        if (subDb > -10)
        {
            hpf = 30.0;
            reasons.Add($"Sub-rumble HPF @ {hpf:0} Hz (sub energy {subDb:0.0} dB)");
        }

        // 2. Low shelf @ 90 Hz (steered toward reference if provided).
        var targetLow = reference is not null ? reference.BandDb("Low", -7.5) : -7.5;
        var rawLow = Math.Clamp((targetLow - lowDb) * (reference is not null ? 0.45 : 0.25) + (reference is null ? lowBias : 0), -3.5, 3.5) * amt;
        if (Math.Abs(rawLow) < 0.25) rawLow = 0;
        if (rawLow != 0) reasons.Add($"Low shelf 90 Hz {rawLow:+0.0;-0.0} dB (measured low {lowDb:0.0} dB{(reference is not null ? $", ref {targetLow:0.0} dB" : "")})");

        // 3. Center mud cut @ 280 Hz (Mid channel only).
        var targetLowMid = reference is not null ? reference.BandDb("Low-mid", -9.5) : -9.5;
        var rawMud = lowMidDb > targetLowMid ? Math.Clamp((targetLowMid - lowMidDb) * 0.4, -3.0, 0) * amt : 0;
        if (Math.Abs(rawMud) < 0.25) rawMud = 0;
        if (rawMud != 0) reasons.Add($"M/S EQ mid cut 280 Hz {rawMud:0.0} dB (low-mid {lowMidDb:0.0} dB)");

        // 4. High shelf @ 8 kHz + Side air @ 11 kHz.
        var targetHigh = reference is not null ? reference.BandDb("High", -17.0) : -17.0;
        var targetAir = reference is not null ? reference.BandDb("Air", -22.0) : -22.0;
        var rawHigh = Math.Clamp((targetHigh - highDb) * (reference is not null ? 0.35 : 0.18) + (reference is null ? airBias * 0.5 : 0), -2.5, 3.5) * amt;
        if (Math.Abs(rawHigh) < 0.25) rawHigh = 0;
        if (rawHigh != 0) reasons.Add($"High shelf 8 kHz {rawHigh:+0.0;-0.0} dB{(reference is not null ? $" (ref {targetHigh:0.0} dB)" : "")}");

        var rawSideAir = m.StereoCorrelation > 0.35
            ? Math.Clamp((targetAir - airDb) * (reference is not null ? 0.25 : 0.15) + (reference is null ? airBias : 0), -1.0, 3.0) * amt
            : 0.0;
        if (Math.Abs(rawSideAir) < 0.25) rawSideAir = 0;
        if (rawSideAir != 0) reasons.Add($"M/S EQ side air 11 kHz {rawSideAir:+0.0;-0.0} dB");

        // 5. Mono-bass fold below 120 Hz if side energy exists.
        var monoBass = m.SideToMidDb > -24 ? 120.0 : 0.0;
        if (monoBass > 0) reasons.Add($"Mono-bass fold < {monoBass:0} Hz (side/mid {m.SideToMidDb:0.0} dB)");
        else reasons.Add("Low end already mono — no mono-bass fold needed");

        // 6. Stereo width steered toward reference correlation if provided, else only if narrow.
        double width = 1.0;
        if (reference is not null)
        {
            var corrDiff = m.StereoCorrelation - reference.Measurements.StereoCorrelation;
            width = Math.Clamp(1.0 + corrDiff * 0.45 * amt, 0.80, 1.30);
            if (Math.Abs(width - 1.0) > 0.02)
                reasons.Add($"Reference width match {width * 100:0}% (corr {m.StereoCorrelation:0.00} → ref {reference.Measurements.StereoCorrelation:0.00})");
        }
        else if (m.StereoCorrelation > 0.85)
        {
            width = 1.0 + 0.12 * amt;
            reasons.Add($"Stereo width {width * 100:0}% (correlation was {m.StereoCorrelation:0.00})");
        }

        if (reference is not null)
            reasons.Insert(0, $"Reference matched: “{reference.DisplayName}” (ref {reference.Measurements.IntegratedLufs:0.0} LUFS, crest {reference.Measurements.CrestFactorDb:0.0} dB)");

        // Optional validated LLM master nudges.
        if (llmNudge is not null && amt > 0.05)
        {
            rawLow = Math.Clamp(rawLow + llmNudge.LowShelfDeltaDb * amt, -4.0, 4.0);
            rawMud = Math.Clamp(rawMud + llmNudge.MidMudDeltaDb * amt, -4.0, 2.0);
            rawHigh = Math.Clamp(rawHigh + llmNudge.HighShelfDeltaDb * amt, -3.5, 4.0);
            rawSideAir = Math.Clamp(rawSideAir + llmNudge.SideAirDeltaDb * amt, -2.0, 3.5);
            width = Math.Clamp(width * (1.0 + (llmNudge.WidthScale - 1.0) * amt), 0.80, 1.35);
            if (!string.IsNullOrWhiteSpace(llmNudge.Reason))
                reasons.Add($"AI Master nudge: {llmNudge.Reason}");
        }

        // 7. Glue compression (gentle 1.8:1 when crest factor allows).
        var glueRatio = profile == "Acoustic" ? 1.4 : 1.8;
        var glueThresh = double.IsFinite(m.RmsDbfs) ? Math.Clamp(m.RmsDbfs + 3.0, -24.0, -8.0) : -16.0;
        if (amt < 0.05) glueRatio = 1.0;
        else reasons.Add($"Bus glue {glueRatio:0.0}:1 @ {glueThresh:0.0} dBFS (crest {m.CrestFactorDb:0.0} dB)");

        // 8. Mild harmonic saturation + soft clip for loud targets.
        var sat = (profile == "Acoustic" ? 0.05 : 0.14) * amt;
        var enableSoftClip = targetLufs >= -10.5 && amt > 0.1;
        var softClipDrive = enableSoftClip ? (targetLufs >= -8.5 ? 2.5 : 1.5) * amt : 0.0;
        if (enableSoftClip) reasons.Add($"Soft clipper engaged (+{softClipDrive:0.0} dB) for loud target ({targetLufs:0} LUFS)");

        var p = new MasterChainParams(
            TargetLufs: targetLufs,
            CeilingDbtp: ceiling,
            Profile: profile,
            EngineAmount: amt,
            HighPassHz: hpf,
            LowShelfDb: Math.Round(rawLow, 2),
            MidMudCutDb: Math.Round(rawMud, 2),
            HighShelfDb: Math.Round(rawHigh, 2),
            SideAirDb: Math.Round(rawSideAir, 2),
            MonoBassHz: monoBass,
            StereoWidth: Math.Round(width, 3),
            GlueThresholdDb: Math.Round(glueThresh, 1),
            GlueRatio: glueRatio,
            SaturationAmount: Math.Round(sat, 3),
            EnableSoftClip: enableSoftClip,
            SoftClipDriveDb: Math.Round(softClipDrive, 2));

        return (p, reasons);
    }
}
