using NAudio.Wave;

namespace FreedomMastering.Audio;

public enum WavBitDepth { Pcm24, Float32 }

public sealed record ExportVerification(
    string OutputPath,
    WavBitDepth Format,
    Measurements VerifiedMeasurements,
    long FileSizeBytes);

/// <summary>
/// Atomic, verified WAV exporter: writes to a temporary file, decodes and re-measures it with
/// <see cref="AudioAnalyzer"/>, and only replaces the destination path if verification succeeds.
/// </summary>
public static class WavExporter
{
    public static ExportVerification ExportAndVerify(
        float[] interleavedStereo,
        string outputPath,
        WavBitDepth format = WavBitDepth.Pcm24,
        bool applyDither = true,
        CancellationToken ct = default)
    {
        if (interleavedStereo.Length == 0)
            throw new InvalidOperationException("No hay audio para exportar.");

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tempPath = outputPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            WriteWav(interleavedStereo, tempPath, format, applyDither, ct);
            ct.ThrowIfCancellationRequested();

            // Re-read and verify the exported file before finalizing.
            var decoded = StemDecoder.Load(tempPath, ct);
            var measured = AudioAnalyzer.Analyze(decoded.Samples, ct);
            if (measured.DurationSeconds <= 0)
                throw new IOException("El archivo exportado resultó vacío tras la verificación.");

            File.Move(tempPath, outputPath, overwrite: true);
            var size = new FileInfo(outputPath).Length;
            return new ExportVerification(outputPath, format, measured, size);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }
            throw;
        }
    }

    private static void WriteWav(float[] samples, string path, WavBitDepth format, bool applyDither, CancellationToken ct)
    {
        if (format == WavBitDepth.Float32)
        {
            using var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(MixerEngine.SampleRate, 2));
            const int chunk = 48000 * 2;
            for (var o = 0; o < samples.Length; o += chunk)
            {
                ct.ThrowIfCancellationRequested();
                var n = Math.Min(chunk, samples.Length - o);
                writer.WriteSamples(samples, o, n);
            }
            return;
        }

        // 24-bit PCM with optional TPDF dither (±1 LSB triangular distribution).
        using var pcmWriter = new WaveFileWriter(path, new WaveFormat(MixerEngine.SampleRate, 24, 2));
        var rng = new Random(0x5EED24); // deterministic dither for repeatable renders
        const double scale = 8388607.0; // 2^23 - 1
        var bytes = new byte[48000 * 2 * 3];
        var bi = 0;

        for (var i = 0; i < samples.Length; i++)
        {
            if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            double v = samples[i] * scale;
            if (applyDither) v += (rng.NextDouble() - rng.NextDouble()); // TPDF ±1 LSB
            var iv = (int)Math.Clamp(Math.Round(v), -8388608.0, 8388607.0);
            bytes[bi++] = (byte)(iv & 0xFF);
            bytes[bi++] = (byte)((iv >> 8) & 0xFF);
            bytes[bi++] = (byte)((iv >> 16) & 0xFF);

            if (bi == bytes.Length)
            {
                pcmWriter.Write(bytes, 0, bi);
                bi = 0;
            }
        }
        if (bi > 0) pcmWriter.Write(bytes, 0, bi);
    }
}
