namespace FreedomMastering.Audio.Tools;

public sealed record PitchStemReport(
    string StemName,
    string Role,
    int VoicedFrames,
    string DominantNote,
    double MedianAbsCents,
    double OutOfTunePercent,
    string Summary);

/// <summary>
/// YIN-style fundamental frequency (f0) analyzer (65 Hz – 1000 Hz) for pitch reporting on vocals
/// and melodic stems. Measures cents deviation from A4 = 440 Hz equal temperament.
/// </summary>
public static class PitchDetector
{
    private static readonly string[] NoteNames = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    public static PitchStemReport Analyze(StemChannel channel, string stemName, string role, CancellationToken ct = default)
    {
        const int sr = MixerEngine.SampleRate;
        const int winSize = 2048;
        const int hop = 2048; // ~42 ms
        const int minLag = sr / 1000; // 1000 Hz
        const int maxLag = sr / 65;   // 65 Hz (738 < winSize/2)

        var frames = channel.Frames;
        var mono = new double[winSize];
        var diff = new double[maxLag + 1];
        var cmnd = new double[maxLag + 1];

        var absCentsList = new List<double>();
        var noteCounts = new int[12];
        var outOfTune = 0;

        for (long start = 0; start + winSize <= frames; start += hop)
        {
            ct.ThrowIfCancellationRequested();

            double rmsSq = 0;
            for (var i = 0; i < winSize; i++)
            {
                var v = (channel.Samples[(start + i) * 2] + channel.Samples[(start + i) * 2 + 1]) * 0.5;
                mono[i] = v;
                rmsSq += v * v;
            }
            if (Math.Sqrt(rmsSq / winSize) < 0.015) continue; // skip silence / quiet bleed

            // YIN difference + cumulative mean normalized difference (CMND).
            var half = winSize / 2;
            diff[0] = 0;
            cmnd[0] = 1.0;
            double runningSum = 0;

            for (var tau = 1; tau <= maxLag; tau++)
            {
                double sum = 0;
                for (var j = 0; j < half; j++)
                {
                    var d = mono[j] - mono[j + tau];
                    sum += d * d;
                }
                diff[tau] = sum;
                runningSum += sum;
                cmnd[tau] = runningSum > 1e-12 ? sum * tau / runningSum : 1.0;
            }

            // Find first local minimum below threshold 0.15.
            int bestTau = -1;
            for (var tau = minLag; tau < maxLag; tau++)
            {
                if (cmnd[tau] < 0.15)
                {
                    while (tau + 1 < maxLag && cmnd[tau + 1] < cmnd[tau]) tau++;
                    bestTau = tau;
                    break;
                }
            }
            if (bestTau < minLag) continue;

            // Parabolic interpolation around bestTau for sub-sample frequency accuracy.
            double refinedTau = bestTau;
            if (bestTau > 1 && bestTau < maxLag)
            {
                var s0 = cmnd[bestTau - 1];
                var s1 = cmnd[bestTau];
                var s2 = cmnd[bestTau + 1];
                var denom = 2 * (2 * s1 - s2 - s0);
                if (Math.Abs(denom) > 1e-9) refinedTau += (s2 - s0) / denom;
            }

            var freq = sr / refinedTau;
            var midi = 69.0 + 12.0 * Math.Log2(freq / 440.0);
            var nearest = (int)Math.Round(midi);
            var cents = (midi - nearest) * 100.0;

            var pc = ((nearest % 12) + 12) % 12;
            noteCounts[pc]++;
            var absC = Math.Abs(cents);
            absCentsList.Add(absC);
            if (absC > 25.0) outOfTune++;
        }

        if (absCentsList.Count < 3)
            return new PitchStemReport(stemName, role, absCentsList.Count, "—", 0, 0, "Sin suficiente contenido tonal/melódico.");

        absCentsList.Sort();
        var median = absCentsList[absCentsList.Count / 2];
        var pctOff = 100.0 * outOfTune / absCentsList.Count;
        var domIdx = Array.IndexOf(noteCounts, noteCounts.Max());
        var domNote = NoteNames[domIdx];
        var verdict = pctOff < 10 ? "Afinación sólida" : pctOff < 25 ? "Desviación leve en algunas notas" : "Se recomienda revisión de afinación";

        return new PitchStemReport(
            stemName, role, absCentsList.Count, domNote,
            Math.Round(median, 1), Math.Round(pctOff, 1),
            $"{stemName} [{role}]: nota dominante {domNote}, desvío mediano ±{median:0.0} cents, {pctOff:0.0}% >25c — {verdict}");
    }
}
