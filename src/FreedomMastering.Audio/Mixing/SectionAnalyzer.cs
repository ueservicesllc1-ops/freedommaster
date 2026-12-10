namespace FreedomMastering.Audio.Mixing;

public sealed record SongSection(string Label, long StartFrame, long EndFrame, double RmsDb, double GainOffsetDb, double WidthScale);

/// <summary>
/// Detects song sections (Verse / Chorus-Drop / Breakdown) from windowed energy contours and produces
/// smooth per-frame gain & width automation curves so choruses open up and verses stay intimate.
/// </summary>
public static class SectionAnalyzer
{
    public static IReadOnlyList<SongSection> Detect(IReadOnlyList<StemChannel> channels, double engineAmount, CancellationToken ct = default)
    {
        if (channels.Count == 0) return [];
        var frames = channels.Max(c => c.Frames);
        const int blockFrames = MixerEngine.SampleRate * 2; // 2-second windows
        if (frames < blockFrames * 3) return []; // too short for section structure

        var numBlocks = (int)(frames / blockFrames);
        var blockRmsDb = new double[numBlocks];

        for (var b = 0; b < numBlocks; b++)
        {
            ct.ThrowIfCancellationRequested();
            double sum = 0;
            long start = (long)b * blockFrames;
            for (var i = 0; i < blockFrames; i += 4) // 4x stride is exact enough for RMS contour
            {
                double l = 0, r = 0;
                long f = start + i;
                foreach (var c in channels)
                {
                    if (f < c.Frames) { l += c.Samples[f * 2]; r += c.Samples[f * 2 + 1]; }
                }
                sum += (l * l + r * r) * 0.5;
            }
            var rms = Math.Sqrt(sum / (blockFrames / 4.0));
            blockRmsDb[b] = rms <= 1e-6 ? -90 : 20 * Math.Log10(rms);
        }

        var active = blockRmsDb.Where(db => db > -60).OrderBy(db => db).ToArray();
        if (active.Length < 2) return [];
        var median = active[active.Length / 2];
        var highThresh = median + 1.5;
        var lowThresh = median - 3.0;
        var amt = Math.Clamp(engineAmount, 0, 1);

        // Classify each 2s block and merge adjacent identical labels.
        var raw = new List<SongSection>();
        for (var b = 0; b < numBlocks; b++)
        {
            var db = blockRmsDb[b];
            var (label, gainDb, width) = db >= highThresh
                ? ("Drop / Chorus", +0.5 * amt, 1.0 + 0.08 * amt)
                : db <= lowThresh
                    ? ("Breakdown", -0.3 * amt, 1.0 - 0.06 * amt)
                    : ("Verse", 0.0, 1.0);

            long s = (long)b * blockFrames;
            long e = b == numBlocks - 1 ? frames : (long)(b + 1) * blockFrames;

            if (raw.Count > 0 && raw[^1].Label == label)
                raw[^1] = raw[^1] with { EndFrame = e, RmsDb = (raw[^1].RmsDb + db) * 0.5 };
            else
                raw.Add(new SongSection(label, s, e, db, Math.Round(gainDb, 2), Math.Round(width, 3)));
        }

        // Only return sections if there is actual contrast (>1 section).
        return raw.Count > 1 ? raw : [];
    }

    /// <summary>Applies smooth 150 ms ramped section gain/width automation to a stereo mix buffer.</summary>
    public static void ApplyToMix(float[] stereo, IReadOnlyList<SongSection> sections, CancellationToken ct = default)
    {
        if (sections.Count < 2 || stereo.Length == 0) return;
        var frames = stereo.Length / 2;
        var smooth = Math.Exp(-1.0 / (0.150 * MixerEngine.SampleRate)); // 150 ms smoothing
        double curGain = 1.0, curWidth = 1.0;
        var secIdx = 0;

        for (long i = 0; i < frames; i++)
        {
            if ((i & 0x7FFF) == 0) ct.ThrowIfCancellationRequested();
            while (secIdx < sections.Count - 1 && i >= sections[secIdx].EndFrame) secIdx++;
            var sec = sections[secIdx];
            var targetGain = Math.Pow(10.0, sec.GainOffsetDb / 20.0);
            curGain = smooth * curGain + (1 - smooth) * targetGain;
            curWidth = smooth * curWidth + (1 - smooth) * sec.WidthScale;

            double l = stereo[i * 2] * curGain;
            double r = stereo[i * 2 + 1] * curGain;
            if (Math.Abs(curWidth - 1.0) > 0.002)
            {
                var m = (l + r) * 0.5;
                var s = (l - r) * 0.5 * curWidth;
                l = m + s; r = m - s;
            }
            stereo[i * 2] = (float)l;
            stereo[i * 2 + 1] = (float)r;
        }
    }
}
