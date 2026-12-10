namespace FreedomMastering.Audio.Dsp;

/// <summary>Tonal balance, width, fine spectrum and loudness fingerprint of a commercial reference track.</summary>
public sealed record ReferenceProfile(string FilePath, string DisplayName, Measurements Measurements, float[] Samples)
{
    public static ReferenceProfile Load(string path, CancellationToken ct = default)
    {
        var ch = StemDecoder.Load(path, ct);
        var m = AudioAnalyzer.Analyze(ch.Samples, ct);
        return new ReferenceProfile(path, Path.GetFileName(path), m, ch.Samples);
    }

    public double BandDb(string name, double fallback)
    {
        foreach (var (b, db) in Measurements.BandBalance)
            if (string.Equals(b, name, StringComparison.OrdinalIgnoreCase)) return db;
        return fallback;
    }
}
