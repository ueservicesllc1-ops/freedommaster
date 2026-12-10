namespace FreedomMastering.Audio.Mixing;

public sealed record StemFingerprint(string Role, double Confidence, string Reason);

/// <summary>
/// Classifies a stem's musical role from its actual audio characteristics (band energy distribution,
/// crest factor / transient punch, onset sharpness, stereo width) with optional filename tie-breaker.
/// </summary>
public static class StemFingerprinter
{
    public static StemFingerprint Classify(StemChannel channel, CancellationToken ct = default)
    {
        // 1. If the file name explicitly names the instrument (e.g. "0 Electric Guitar", "3 Piano", "6 String Section"),
        // trust it directly rather than overriding a real studio track name.
        var nameRole = GuessFromName(channel.Path);
        if (nameRole != "Other")
            return new StemFingerprint(nameRole, 0.95, "nombre del stem");

        var m = AudioAnalyzer.Analyze(channel.Samples, ct);
        if (m.DurationSeconds <= 0 || double.IsNegativeInfinity(m.IntegratedLufs))
            return new StemFingerprint("Other", 0.0, "Sin señal audible");

        double Band(string name)
        {
            foreach (var (b, db) in m.BandBalance)
                if (string.Equals(b, name, StringComparison.OrdinalIgnoreCase)) return db;
            return -60;
        }

        // Convert relative band dB to linear energy fractions (sum ≈ 1).
        double Frac(string name) => Math.Pow(10.0, Band(name) / 10.0);

        var sub = Frac("Sub");
        var low = Frac("Low");
        var lowMid = Frac("Low-mid");
        var mid = Frac("Mid");
        var highMid = Frac("High-mid");
        var high = Frac("High");
        var air = Frac("Air");

        var lowTotal = sub + low;
        var midTotal = lowMid + mid;
        var upperMid = mid + highMid;
        var topTotal = high + air;

        // Measure transient sharpness (ratio of 10 ms RMS peaks to median active RMS).
        var transientRatio = ComputeTransientRatio(channel.Samples);

        var scores = new Dictionary<string, (double Score, string Reason)>
        {
            ["Drums"] = (0, ""),
            ["Bass"] = (0, ""),
            ["Vocals"] = (0, ""),
            ["Synth"] = (0, ""),
            ["Guitar"] = (0, ""),
            ["Keys"] = (0, ""),
            ["FX"] = (0, ""),
        };

        // Bass: dominated by Sub+Low (>55%), low/moderate crest, centered/mono.
        double bassScore = 0;
        if (lowTotal > 0.55) bassScore += 0.55 + Math.Min(0.35, (lowTotal - 0.55));
        else if (lowTotal > 0.35) bassScore += 0.25;
        if (topTotal < 0.05) bassScore += 0.15;
        if (m.StereoCorrelation > 0.7) bassScore += 0.10;
        if (m.CrestFactorDb > 16 && transientRatio > 3.2) bassScore -= 0.35; // likely kick/drums
        scores["Bass"] = (Math.Clamp(bassScore, 0, 1), $"sub+low {lowTotal * 100:0}%, corr {m.StereoCorrelation:0.00}");

        // Drums: requires BOTH sharp percussive transients AND broadband energy (sub/low + highs),
        // so melodic stems with silent gaps don't falsely score as Drums.
        double drumScore = 0;
        if (m.CrestFactorDb > 14.5 && transientRatio > 2.8)
        {
            drumScore += 0.45 + Math.Min(0.25, (m.CrestFactorDb - 14.5) * 0.04);
            if (lowTotal > 0.15) drumScore += 0.15;
            if (topTotal > 0.04) drumScore += 0.15;
        }
        scores["Drums"] = (Math.Clamp(drumScore, 0, 1), $"crest {m.CrestFactorDb:0.0} dB, transients {transientRatio:0.0}x");

        // Vocals: concentrated in Mid + High-mid (>55%), little sub (<5%), centered/near-mono.
        double vocalScore = 0;
        if (upperMid > 0.50 && sub < 0.04) vocalScore += 0.45 + Math.Min(0.25, (upperMid - 0.50) * 0.6);
        if (m.StereoCorrelation > 0.75) vocalScore += 0.20;
        if (m.CrestFactorDb is >= 8 and <= 16) vocalScore += 0.10;
        scores["Vocals"] = (Math.Clamp(vocalScore, 0, 1), $"mid/presence {upperMid * 100:0}%, centered");

        // Synth: wide stereo (lower correlation) with sustained mid/high energy.
        double synthScore = 0;
        if (m.StereoCorrelation < 0.72) synthScore += 0.35 + Math.Min(0.25, (0.72 - m.StereoCorrelation) * 0.5);
        if (midTotal + highMid > 0.45) synthScore += 0.25;
        if (transientRatio < 2.5) synthScore += 0.15;
        scores["Synth"] = (Math.Clamp(synthScore, 0, 1), $"wide stereo (corr {m.StereoCorrelation:0.00}), sustained");

        // Guitar: strong low-mid + mid + high-mid, moderate transients.
        double guitarScore = 0;
        if (lowMid + mid + highMid > 0.65 && sub < 0.05) guitarScore += 0.40;
        if (transientRatio is >= 1.8 and <= 3.0) guitarScore += 0.20;
        if (m.StereoCorrelation is >= 0.3 and <= 0.85) guitarScore += 0.10;
        scores["Guitar"] = (Math.Clamp(guitarScore, 0, 1), $"mid-body {(lowMid + mid) * 100:0}%, picked envelope");

        // Keys: harmonic low-mid/mid with clean top and low sub.
        double keysScore = 0;
        if (lowMid + mid > 0.55 && topTotal < 0.08 && sub < 0.06) keysScore += 0.45;
        if (m.CrestFactorDb is >= 10 and <= 15) keysScore += 0.15;
        scores["Keys"] = (Math.Clamp(keysScore, 0, 1), $"mid/low-mid {(lowMid + mid) * 100:0}%");

        // FX: high top/air energy or very wide / sparse.
        double fxScore = 0;
        if (topTotal > 0.28) fxScore += 0.55;
        if (m.StereoCorrelation < 0.35) fxScore += 0.25;
        scores["FX"] = (Math.Clamp(fxScore, 0, 1), $"high/air {topTotal * 100:0}%, corr {m.StereoCorrelation:0.00}");

        var best = scores.OrderByDescending(kv => kv.Value.Score).First();
        if (best.Value.Score >= 0.45)
            return new StemFingerprint(best.Key, Math.Round(best.Value.Score, 2), best.Value.Reason);

        // Low-confidence audio: fall back to filename hint if available, otherwise Other.
        var hint = GuessFromName(channel.Path);
        if (hint != "Other")
            return new StemFingerprint(hint, 0.40, $"nombre de archivo + {best.Value.Reason}");

        return new StemFingerprint("Other", Math.Round(best.Value.Score, 2), best.Value.Reason);
    }

    private static double ComputeTransientRatio(float[] stereo)
    {
        var frames = stereo.Length / 2;
        const int win = 480; // 10 ms @ 48 kHz
        var nWin = frames / win;
        if (nWin < 4) return 1.0;

        var rmsValues = new List<double>(nWin);
        for (var w = 0; w < nWin; w++)
        {
            double sum = 0;
            var start = w * win * 2;
            for (var i = 0; i < win; i++)
            {
                var l = stereo[start + i * 2];
                var r = stereo[start + i * 2 + 1];
                sum += (l * l + r * r) * 0.5;
            }
            var rms = Math.Sqrt(sum / win);
            if (rms > 1e-4) rmsValues.Add(rms);
        }

        if (rmsValues.Count < 4) return 1.0;
        rmsValues.Sort();
        var median = rmsValues[rmsValues.Count / 2];
        var p95 = rmsValues[(int)(rmsValues.Count * 0.95)];
        return median > 1e-6 ? p95 / median : 1.0;
    }

    private static string GuessFromName(string path)
    {
        var t = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        if (t.Contains("drum") || t.Contains("perc") || t.Contains("kick") || t.Contains("snare") || t.Contains("hat") || t.Contains("cymbal") || t.Contains("bater")) return "Drums";
        if (t.Contains("bass") || t.Contains("bajo") || t.Contains("808") || t.Contains("sub")) return "Bass";
        if (t.Contains("vocal") || t.Contains("vox") || t.Contains("voz") || t.Contains("lead") || t.Contains("choir") || t.Contains("coro")) return "Vocals";
        if (t.Contains("guitar") || t.Contains("guitarra") || t.Contains("gtr") || t.Contains("acoustic")) return "Guitar";
        if (t.Contains("piano") || t.Contains("keys") || t.Contains("keyb") || t.Contains("rhodes") || t.Contains("organ") || t.Contains("teclado")) return "Keys";
        if (t.Contains("string") || t.Contains("violin") || t.Contains("cello") || t.Contains("viola") || t.Contains("orchestra") || t.Contains("cuerda")) return "Strings";
        if (t.Contains("synth") || t.Contains("pad") || t.Contains("arp") || t.Contains("pluck") || t.Contains("brass") || t.Contains("horn")) return "Synth";
        if (t.Contains("fx") || t.Contains("sfx") || t.Contains("riser") || t.Contains("sweep") || t.Contains("impact") || t.Contains("efecto")) return "FX";
        return "Other";
    }
}
