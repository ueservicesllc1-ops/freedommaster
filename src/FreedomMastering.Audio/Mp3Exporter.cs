using NAudio.MediaFoundation;
using NAudio.Wave;

namespace FreedomMastering.Audio;

/// <summary>
/// Atomic, verified MP3 exporter using Windows Media Foundation (320 kbps CBR by default).
/// Writes to a temporary file, decodes & re-measures it with <see cref="AudioAnalyzer"/>,
/// and only replaces the destination path on success.
/// </summary>
public static class Mp3Exporter
{
    public static ExportVerification ExportAndVerify(
        float[] interleavedStereo,
        string outputPath,
        int bitrate = 320000,
        CancellationToken ct = default)
    {
        if (interleavedStereo.Length == 0)
            throw new InvalidOperationException("No hay audio para exportar.");

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var baseDir = string.IsNullOrEmpty(dir) ? "." : dir;
        var stem = Path.GetFileNameWithoutExtension(outputPath);
        var id = Guid.NewGuid().ToString("N")[..8];
        var tempWav = Path.Combine(baseDir, $"{stem}.{id}.tmp.wav");
        var tempMp3 = Path.Combine(baseDir, $"{stem}.{id}.tmp.mp3");

        try
        {
            // Write temporary 16-bit PCM WAV for Media Foundation MP3 encoder.
            using (var writer = new WaveFileWriter(tempWav, new WaveFormat(MixerEngine.SampleRate, 16, 2)))
            {
                var rng = new Random(0x5EED16);
                var bytes = new byte[48000 * 2 * 2];
                var bi = 0;
                for (var i = 0; i < interleavedStereo.Length; i++)
                {
                    if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
                    var v = interleavedStereo[i] * 32767.0 + (rng.NextDouble() - rng.NextDouble());
                    var iv = (short)Math.Clamp(Math.Round(v), short.MinValue, short.MaxValue);
                    bytes[bi++] = (byte)(iv & 0xFF);
                    bytes[bi++] = (byte)((iv >> 8) & 0xFF);
                    if (bi == bytes.Length) { writer.Write(bytes, 0, bi); bi = 0; }
                }
                if (bi > 0) writer.Write(bytes, 0, bi);
            }

            ct.ThrowIfCancellationRequested();
            MediaFoundationApi.Startup();
            using (var reader = new WaveFileReader(tempWav))
            {
                MediaFoundationEncoder.EncodeToMp3(reader, tempMp3, bitrate);
            }

            ct.ThrowIfCancellationRequested();
            var decoded = StemDecoder.Load(tempMp3, ct);
            var measured = AudioAnalyzer.Analyze(decoded.Samples, ct);
            if (measured.DurationSeconds <= 0)
                throw new IOException("El archivo MP3 exportado resultó vacío tras la verificación.");

            File.Move(tempMp3, outputPath, overwrite: true);
            var size = new FileInfo(outputPath).Length;
            return new ExportVerification(outputPath, WavBitDepth.Pcm24, measured, size);
        }
        finally
        {
            try { if (File.Exists(tempWav)) File.Delete(tempWav); } catch { }
            try { if (File.Exists(tempMp3)) File.Delete(tempMp3); } catch { }
        }
    }
}
