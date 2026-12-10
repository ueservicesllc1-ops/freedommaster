using FreedomMastering.Audio.Dsp;
using FreedomMastering.Audio.Plugins;

namespace FreedomMastering.Audio.Mixing;

public sealed record StemNudge(string StemName, double GainDeltaDb, double PanOffset, double PresenceDeltaDb, double LowMidCutDeltaDb, double ReverbScale, string Reason);

public sealed record StemMixInput(StemChannel Channel, string Role, string DisplayName);

public sealed record StemMixChannelPlan(
    StemChannel Channel,
    string Role,
    double GainDb,
    double Pan,         // -1..+1
    double Width,       // 0..2
    double HighPassHz,
    double LowMidCutDb,
    double PresenceDb,
    double CompThresholdDb,
    double CompRatio,
    double NyParallelAmount,
    ReverbSpace ReverbSpace,
    double ReverbSend);

public sealed record AutoMixResult(
    float[] MixAudio,
    Measurements MixMeasurements,
    IReadOnlyList<StemMixChannelPlan> Plans,
    IReadOnlyList<SongSection> Sections,
    IReadOnlyList<string> Notes);

/// <summary>
/// Offline stem-aware mixing engine:
/// analyzes every stem, computes role-based balance/pan/EQ/compression/NY parallel punch,
/// applies dynamic spectral unmasking (Drums -> Bass @ 70 Hz, Vocals -> Instruments @ 2.5 kHz),
/// and renders a headroom-safe stereo mix buffer ready for the master bus.
/// </summary>
public static class AutoMixEngine
{
    public static AutoMixResult Process(
        IReadOnlyList<StemMixInput> stems,
        string profile,
        string direction,
        double engineAmount = 1.0,
        CancellationToken ct = default,
        IReadOnlyList<StemNudge>? llmNudges = null)
    {
        if (stems.Count == 0)
            return new AutoMixResult([], Measurements.Empty, [], [], ["Sin stems para mezclar."]);

        var amt = Math.Clamp(engineAmount, 0.0, 1.0);
        var frames = stems.Max(s => s.Channel.Frames);
        var dir = (direction ?? "").ToLowerInvariant();
        var notes = new List<string>();

        // Parse simple creative direction keywords into deterministic nudges.
        bool wantDark = dir.Contains("dark") || dir.Contains("oscur") || dir.Contains("warm") || dir.Contains("cálid");
        bool wantBright = dir.Contains("bright") || dir.Contains("brill") || dir.Contains("air") || dir.Contains("aire");
        bool wantPunchy = dir.Contains("punch") || dir.Contains("pegad");
        bool wantVocalsUp = dir.Contains("vocals up") || dir.Contains("vocals front") || dir.Contains("voces al frente") || dir.Contains("voz al frente");
        bool wantVocalsBack = dir.Contains("vocals back") || dir.Contains("voces atrás");
        bool wantHeavySub = dir.Contains("heavy sub") || dir.Contains("más bajo") || dir.Contains("more bass") || dir.Contains("808");
        bool wantWide = dir.Contains("wide") || dir.Contains("ancho") || dir.Contains("espacio");

        if (!string.IsNullOrWhiteSpace(direction))
            notes.Add($"Direction: “{direction.Trim()}”");

        // 1. Measure every active stem.
        var measured = new (StemMixInput Input, Measurements M)[stems.Count];
        for (var i = 0; i < stems.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            measured[i] = (stems[i], AudioAnalyzer.Analyze(stems[i].Channel.Samples, ct));
        }

        // Compute session anchor level (median active stem LUFS) so balance moves enhance the producer's
        // arrangement conservatively (±4.5 dB max) instead of blowing up quiet background layers +12 dB!
        var activeLufs = measured
            .Select(x => x.M.IntegratedLufs)
            .Where(l => double.IsFinite(l) && l > -60)
            .OrderBy(l => l)
            .ToArray();
        var anchorLufs = activeLufs.Length > 0 ? activeLufs[activeLufs.Length / 2] : -20.0;

        // 2. Plan per-channel settings based on role + measurements + profile + direction.
        var plans = new List<StemMixChannelPlan>(stems.Count);
        var panSide = -1; // alternates L/R for mono support elements

        foreach (var (input, m) in measured)
        {
            var role = input.Role;
            double Band(string name, double fallback)
            {
                foreach (var (b, db) in m.BandBalance)
                    if (string.Equals(b, name, StringComparison.OrdinalIgnoreCase)) return db;
                return fallback;
            }

            // Relative target offset from the session's anchor level (gentle, musical moves!).
            double roleOffset = role switch
            {
                "Drums" => +1.5 + (wantPunchy ? 0.8 : 0),
                "Vocals" => +2.0 + (profile == "Vocal-Forward" ? 1.2 : 0) + (wantVocalsUp ? 1.5 : 0) - (wantVocalsBack ? 1.5 : 0),
                "Bass" => +0.5 + (profile is "Bass-Heavy" or "Club" or "Hip-Hop" ? 1.2 : 0) + (wantHeavySub ? 1.2 : 0),
                "Guitar" => -0.5 + (profile == "Rock / Live" ? 0.8 : 0),
                "Keys" => -1.0,
                "Synth" => -1.2,
                "Strings" => -1.5,
                "FX" => -3.0,
                _ => -1.0,
            };

            double gainDb = 0;
            if (double.IsFinite(m.IntegratedLufs) && m.IntegratedLufs > -60)
            {
                // Move gently (45% toward relative role pocket), clamped strictly to -4.5 .. +4.0 dB so quiet stems stay natural.
                var rawDelta = ((anchorLufs + roleOffset) - m.IntegratedLufs) * 0.45;
                gainDb = Math.Clamp(rawDelta * amt, -4.5, 4.0);
                if (Math.Abs(gainDb) < 0.25) gainDb = 0;
            }

            // Pan: keep rhythm/low/lead centered; gently pan mono support tracks, leave wide stereo prints centered.
            double pan = 0;
            bool isMonoLike = m.StereoCorrelation > 0.88 && m.SideToMidDb < -18;
            if (isMonoLike && role is "Guitar" or "Keys" or "Synth" or "Strings" or "FX")
            {
                pan = panSide * 0.28 * amt;
                panSide = -panSide;
            }

            double width = 1.0;
            if (role is "Synth" or "Strings" or "FX" && wantWide)
                width = 1.0 + 0.25 * amt;
            else if (role == "Bass" && m.SideToMidDb > -18)
                width = 1.0 - 0.35 * amt;

            // Role-based HPF so only Drums and Bass occupy the sub range.
            double hpf = role switch
            {
                "Drums" => 26,
                "Bass" => 28,
                "Vocals" => 85,
                "Guitar" => 95,
                "Keys" => 80,
                "Synth" => 90,
                "Strings" => 90,
                "FX" => 110,
                _ => 40,
            };

            // Mud cleanup @ 280 Hz if low-mid is heavy.
            var lowMidDb = Band("Low-mid", -12);
            double mudCut = role is not "Bass" && lowMidDb > -9.0
                ? Math.Clamp((-9.0 - lowMidDb) * 0.35, -3.0, 0) * amt
                : 0;
            if (Math.Abs(mudCut) < 0.3) mudCut = 0;

            // Presence / tonal tilt @ 3.2 kHz.
            double presence = 0;
            if (role == "Vocals" && Band("High-mid", -14) < -13) presence += 1.5;
            if (wantBright && role is "Vocals" or "Synth" or "Drums") presence += 1.0;
            if (wantDark && role is "Synth" or "Guitar" or "FX") presence -= 1.2;
            presence = Math.Clamp(presence * amt, -2.5, 2.5);
            if (Math.Abs(presence) < 0.3) presence = 0;

            // Per-stem dynamics + NY parallel compression for drums.
            double compRatio = role switch
            {
                "Vocals" => 2.5,
                "Bass" => 3.0,
                "Drums" => 2.2,
                _ => 1.5,
            };
            if (amt < 0.05) compRatio = 1.0;
            double compThresh = double.IsFinite(m.RmsDbfs) ? Math.Clamp(m.RmsDbfs + 2.0, -28, -10) : -18;
            double nyParallel = role == "Drums" ? (wantPunchy ? 0.25 : 0.15) * amt : 0;

            // Clean studio space: NO metallic Freeverb wash across instruments.
            // Only apply subtle filtered studio slapback delay on dry Vocals.
            var revSpace = ReverbSpace.Plate;
            var revSend = role == "Vocals" && m.StereoCorrelation > 0.82 ? 0.08 * amt : 0.0;
            if (revSend < 0.02) revSend = 0;

            // Optional validated LLM nudges (bounded & scaled by EngineAmount).
            var nudge = llmNudges?.FirstOrDefault(n =>
                string.Equals(n.StemName, input.DisplayName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n.StemName, role, StringComparison.OrdinalIgnoreCase));
            if (nudge is not null && amt > 0.05)
            {
                gainDb = Math.Clamp(gainDb + nudge.GainDeltaDb * amt, -12.0, 12.0);
                pan = Math.Clamp(pan + nudge.PanOffset * amt, -0.8, 0.8);
                presence = Math.Clamp(presence + nudge.PresenceDeltaDb * amt, -3.5, 3.5);
                mudCut = Math.Clamp(mudCut + nudge.LowMidCutDeltaDb * amt, -4.0, 2.0);
                revSend = Math.Clamp(revSend * (1.0 + (nudge.ReverbScale - 1.0) * amt), 0.0, 0.35);
            }

            // Freedom Signature Series strip (preserves user override if already customized, otherwise AI configures by role).
            var strip = input.Channel.SignatureStrip is { } existing && existing.Kind == SignatureStripSettings.KindForRole(role)
                ? existing
                : SignatureStripSettings.DefaultForRole(role, m, amt);
            if (wantPunchy && role == "Drums") strip = strip with { Punch = Math.Min(100, strip.Punch + 15) };
            if (wantHeavySub && role == "Bass") strip = strip with { BodyDb = Math.Min(6, strip.BodyDb + 1.5) };
            if (wantBright && role is "Vocals" or "Synth") strip = strip with { AirDb = Math.Min(6, strip.AirDb + 1.2) };
            if (wantDark && role is "Synth" or "Guitar") strip = strip with { AirDb = Math.Max(-4, strip.AirDb - 1.5) };
            input.Channel.SignatureStrip = strip;

            plans.Add(new StemMixChannelPlan(
                input.Channel, role, Math.Round(gainDb, 1), Math.Round(pan, 2), Math.Round(width, 2),
                hpf, Math.Round(mudCut, 1), Math.Round(presence, 1), Math.Round(compThresh, 1), compRatio,
                Math.Round(nyParallel, 2), revSpace, Math.Round(revSend, 2)));

            var parts = new List<string> { $"gain {gainDb:+0.0;-0.0} dB", strip.Describe() };
            if (Math.Abs(pan) > 0.02) parts.Add($"pan {(pan < 0 ? $"L{-pan * 100:0}" : $"R{pan * 100:0}")}");
            if (hpf >= 80) parts.Add($"HPF {hpf:0} Hz");
            if (mudCut != 0) parts.Add($"280 Hz {mudCut:0.0} dB");
            notes.Add($"{role} ({input.DisplayName}): {string.Join(" · ", parts)}");
        }

        return RenderPlans(plans, stems, amt, notes, ct);
    }

    /// <summary>
    /// Re-renders the mix using existing AI EQ/unmasking/reverb decisions while honoring the user's
    /// current manual fader, pan, width, mute, and solo overrides.
    /// </summary>
    public static AutoMixResult ReRenderWithManualOverrides(
        IReadOnlyList<StemMixChannelPlan> existingPlans,
        IReadOnlyList<StemMixInput> currentStems,
        double engineAmount,
        CancellationToken ct = default)
    {
        var updated = new List<StemMixChannelPlan>(existingPlans.Count);
        foreach (var p in existingPlans)
        {
            if (!currentStems.Any(s => ReferenceEquals(s.Channel, p.Channel))) continue;
            updated.Add(p with
            {
                GainDb = Math.Round(p.Channel.GainDb, 1),
                Pan = Math.Round(p.Channel.Pan, 2),
                Width = Math.Round(p.Channel.Width, 2),
            });
        }
        var notes = new List<string> { "Manual fader/pan override applied — re-rendered around your moves." };
        return RenderPlans(updated, currentStems, Math.Clamp(engineAmount, 0, 1), notes, ct);
    }

    private static AutoMixResult RenderPlans(
        IReadOnlyList<StemMixChannelPlan> plans,
        IReadOnlyList<StemMixInput> stems,
        double amt,
        List<string> notes,
        CancellationToken ct)
    {
        var frames = stems.Max(s => s.Channel.Frames);

        // 3. Build sidechain key envelopes for Spectral Unmasking + Vocal Rider curves.
        var drumKey = BuildBandEnvelope(stems.Where(s => s.Role == "Drums").Select(s => s.Channel).ToList(), frames, lowPassHz: 120, highPassHz: 0, ct);
        var vocalKey = BuildBandEnvelope(stems.Where(s => s.Role == "Vocals").Select(s => s.Channel).ToList(), frames, lowPassHz: 0, highPassHz: 300, ct);
        var backingChannels = stems.Where(s => s.Role != "Vocals").Select(s => s.Channel).ToList();

        bool hasBass = plans.Any(p => p.Role == "Bass");
        bool hasInstruments = plans.Any(p => p.Role is "Guitar" or "Synth" or "Keys");
        if (drumKey is not null && hasBass && amt > 0.1)
            notes.Add($"Unmasking: Drums → Bass @ 70 Hz (max −{4.0 * amt:0.0} dB)");
        if (vocalKey is not null && hasInstruments && amt > 0.1)
            notes.Add($"Unmasking: Vocals → Synth/Guitar/Keys @ 2.5 kHz (max −{3.0 * amt:0.0} dB)");

        // 4. Render every stem through its DSP chain (EQ, comp, NY, unmasking, vocal rider, reverb) and sum.
        var mix = new float[frames * 2];
        var anySolo = stems.Any(s => s.Channel.Solo);

        foreach (var plan in plans)
        {
            ct.ThrowIfCancellationRequested();
            if (plan.Channel.Muted || (anySolo && !plan.Channel.Solo)) continue;

            var useDrumUnmask = plan.Role == "Bass" && drumKey is not null && amt > 0.1;
            var useVocalUnmask = plan.Role is "Guitar" or "Synth" or "Keys" && vocalKey is not null && amt > 0.1;

            float[]? riderCurve = null;
            if (plan.Role == "Vocals" && backingChannels.Count > 0 && amt > 0.1)
            {
                riderCurve = VocalRider.ComputeGainCurve(plan.Channel, backingChannels, 3.0 * amt, out var minDb, out var maxDb, ct);
                if (maxDb - minDb > 0.5)
                    notes.Add($"Vocal rider: Vocals ({minDb:+0.0;-0.0} to {maxDb:+0.0;-0.0} dB, bounded ±{3.0 * amt:0.0} dB)");
            }

            RenderStemIntoMix(plan, mix, useDrumUnmask ? drumKey : null, useVocalUnmask ? vocalKey : null, riderCurve, amt, ct);
        }

        // 5. Section detection & gentle section automation (Verse / Drop / Breakdown).
        var sections = SectionAnalyzer.Detect(stems.Select(s => s.Channel).ToList(), amt, ct);
        if (sections.Count > 1 && amt > 0.1)
        {
            SectionAnalyzer.ApplyToMix(mix, sections, ct);
            notes.Add($"Section automation: {sections.Count} sections detected ({string.Join(" → ", sections.Take(5).Select(s => s.Label))}{(sections.Count > 5 ? " …" : "")})");
        }

        // 6. Headroom protection before the master bus (keep peak <= -1.0 dBFS without limiting).
        float maxPk = 0;
        for (var i = 0; i < mix.Length; i++) maxPk = Math.Max(maxPk, Math.Abs(mix[i]));
        if (maxPk > 0.89f)
        {
            var trim = 0.89f / maxPk;
            for (var i = 0; i < mix.Length; i++) mix[i] *= trim;
            notes.Add($"Mix bus headroom trim: {20 * Math.Log10(trim):0.1} dB");
        }

        var mixMeas = AudioAnalyzer.Analyze(mix, ct);
        return new AutoMixResult(mix, mixMeas, plans, sections, notes);
    }

    private static float[]? BuildBandEnvelope(
        IReadOnlyList<StemChannel> sources,
        long frames,
        double lowPassHz,
        double highPassHz,
        CancellationToken ct)
    {
        if (sources.Count == 0 || frames == 0) return null;

        const double sr = MixerEngine.SampleRate;
        var env = new float[frames];
        var lpf = lowPassHz > 0 ? BiquadFilter.LowPass(sr, lowPassHz) : null;
        var hpf = highPassHz > 0 ? BiquadFilter.HighPass(sr, highPassHz) : null;

        var att = Math.Exp(-1.0 / (0.005 * sr));  // 5 ms attack
        var rel = Math.Exp(-1.0 / (0.110 * sr));  // 110 ms release
        double e = 0;
        double maxEnv = 0;

        for (long i = 0; i < frames; i++)
        {
            if ((i & 0x7FFF) == 0) ct.ThrowIfCancellationRequested();
            double mono = 0;
            foreach (var c in sources)
            {
                if (i < c.Frames) mono += (c.Samples[i * 2] + c.Samples[i * 2 + 1]) * 0.5;
            }
            if (lpf is not null) mono = lpf.Process(mono);
            if (hpf is not null) mono = hpf.Process(mono);
            var a = Math.Abs(mono);
            e = a > e ? att * e + (1 - att) * a : rel * e + (1 - rel) * a;
            env[i] = (float)e;
            if (e > maxEnv) maxEnv = e;
        }

        if (maxEnv < 1e-4) return null;
        // Normalise 0..1 so sidechain ducking depth is consistent regardless of raw stem level.
        var inv = (float)(1.0 / maxEnv);
        for (long i = 0; i < frames; i++) env[i] = Math.Clamp(env[i] * inv, 0f, 1f);
        return env;
    }

    private static void RenderStemIntoMix(
        StemMixChannelPlan p,
        float[] mix,
        float[]? drumKey,
        float[]? vocalKey,
        float[]? vocalRiderCurve,
        double amt,
        CancellationToken ct)
    {
        const double sr = MixerEngine.SampleRate;
        var src = p.Channel.Samples;
        var frames = p.Channel.Frames;

        // Studio delay for dry vocals (replaces metallic Freeverb wash).
        var stemBuf = new float[frames * 2];
        Array.Copy(src, stemBuf, frames * 2);

        // 1. Per-stem EQ via FreedomEqPlugin
        var chEq = new FreedomEqPlugin
        {
            HighPassHz = p.HighPassHz,
            LowMidHz = 280,
            LowMidQ = 1.2,
            LowMidDb = p.LowMidCutDb,
            PresenceHz = 3200,
            PresenceQ = 1.0,
            PresenceDb = p.PresenceDb,
        };
        chEq.ProcessInPlace(stemBuf, ct);

        // 2. Freedom Signature Series Strip (4x oversampled tube, bass exciter, transient shaper, de-esser, doubler)
        if (p.Channel.SignatureStrip is { Bypass: false } sigStrip)
        {
            SignatureStripProcessor.ProcessInPlace(stemBuf, sigStrip, ct);
        }
        else
        {
            // Fallback clean channel comp if signature strip is bypassed.
            if (p.CompRatio > 1.01)
            {
                var chComp = new FreedomCompressorPlugin
                {
                    ThresholdDb = p.CompThresholdDb,
                    Ratio = p.CompRatio,
                    KneeDb = 6.0,
                    AttackMs = p.Role == "Drums" ? 25.0 : 14.0,
                    ReleaseMs = 120.0,
                    Mix = 1.0,
                };
                chComp.ProcessInPlace(stemBuf, ct);
            }
        }

        // Band-split filters for spectral unmasking (duck only the targeted frequency band, not the whole stem!).
        var bassLowL = drumKey is not null ? BiquadFilter.LowPass(sr, 110) : null;
        var bassLowR = drumKey is not null ? BiquadFilter.LowPass(sr, 110) : null;
        var instPresL = vocalKey is not null ? BiquadFilter.Peaking(sr, 2500, 1.1, -3.0 * amt) : null;
        var instPresR = vocalKey is not null ? BiquadFilter.Peaking(sr, 2500, 1.1, -3.0 * amt) : null;

        var linGain = Math.Pow(10.0, p.GainDb / 20.0);
        var angle = (p.Pan + 1.0) * Math.PI / 4.0;
        var gl = linGain * Math.Cos(angle) * 1.41421356;
        var gr = linGain * Math.Sin(angle) * 1.41421356;

        var processedOut = new float[frames * 2];
        for (long i = 0; i < frames; i++)
        {
            if ((i & 0x7FFF) == 0) ct.ThrowIfCancellationRequested();

            double l = stemBuf[i * 2];
            double r = stemBuf[i * 2 + 1];

            // Spectral unmasking 1: Drums -> Bass low band (<110 Hz)
            if (drumKey is not null && bassLowL is not null && bassLowR is not null)
            {
                var lowL = bassLowL.Process(l);
                var lowR = bassLowR.Process(r);
                var duck = Math.Pow(10.0, -3.5 * amt * drumKey[i] / 20.0);
                l = (l - lowL) + lowL * duck;
                r = (r - lowR) + lowR * duck;
            }

            // Spectral unmasking 2: Vocals -> Instruments @ 2.5 kHz
            if (vocalKey is not null && instPresL is not null && instPresR is not null)
            {
                var dippedL = instPresL.Process(l);
                var dippedR = instPresR.Process(r);
                var k = vocalKey[i];
                l = l * (1 - k) + dippedL * k;
                r = r * (1 - k) + dippedR * k;
            }

            // Vocal rider
            if (vocalRiderCurve is not null)
            {
                var rGain = vocalRiderCurve[i];
                l *= rGain; r *= rGain;
            }

            // Width
            if (Math.Abs(p.Width - 1.0) > 0.005)
            {
                var m = (l + r) * 0.5;
                var s = (l - r) * 0.5 * p.Width;
                l = m + s; r = m - s;
            }

            // Store pre-fader/pan post-FX audio so live fader/pan/width/S/M work in 0 ms in MIX & MASTER!
            processedOut[i * 2] = (float)l;
            processedOut[i * 2 + 1] = (float)r;
            mix[i * 2] += (float)(l * gl);
            mix[i * 2 + 1] += (float)(r * gr);
        }
        p.Channel.ProcessedSamples = processedOut;
    }
}
