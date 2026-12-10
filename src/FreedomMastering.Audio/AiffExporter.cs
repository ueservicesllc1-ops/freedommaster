using System.Buffers.Binary;
using System.Text;

namespace FreedomMastering.Audio;

/// <summary>
/// Atomic, verified 24-bit PCM AIFF exporter (Apple/broadcast lossless standard, zero external dependencies).
/// Writes big-endian 24-bit AIFF with deterministic TPDF dither, re-reads & measures via AudioAnalyzer before finalizing.
/// </summary>
public static class AiffExporter
{
    public static ExportVerification ExportAndVerify(
        float[] interleavedStereo,
        string outputPath,
        bool applyDither = true,
        CancellationToken ct = default)
    {
        if (interleavedStereo.Length == 0)
            throw new InvalidOperationException("No hay audio para exportar.");

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tempPath = Path.Combine(string.IsNullOrEmpty(dir) ? "." : dir,
            $"{Path.GetFileNameWithoutExtension(outputPath)}.{Guid.NewGuid():N}.tmp.aiff");

        try
        {
            WriteAiff24(interleavedStereo, tempPath, applyDither, ct);
            ct.ThrowIfCancellationRequested();

            var decoded = StemDecoder.Load(tempPath, ct);
            var measured = AudioAnalyzer.Analyze(decoded.Samples, ct);
            if (measured.DurationSeconds <= 0)
                throw new IOException("El archivo AIFF exportado resultó vacío tras la verificación.");

            File.Move(tempPath, outputPath, overwrite: true);
            return new ExportVerification(outputPath, WavBitDepth.Pcm24, measured, new FileInfo(outputPath).Length);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    private static void WriteAiff24(float[] samples, string path, bool applyDither, CancellationToken ct)
    {
        var numFrames = (uint)(samples.Length / 2);
        var soundDataBytes = numFrames * 2 * 3; // stereo * 24-bit
        var ssndChunkSize = soundDataBytes + 8; // offset + blockSize + pcm
        var formSize = 4 + (8 + 18) + (8 + ssndChunkSize);

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
        using var bw = new BinaryWriter(fs);

        void WriteU32Be(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); bw.Write(b); }
        void WriteU16Be(ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(b, v); bw.Write(b); }

        // FORM header
        bw.Write(Encoding.ASCII.GetBytes("FORM"));
        WriteU32Be(formSize);
        bw.Write(Encoding.ASCII.GetBytes("AIFF"));

        // COMM chunk (18 bytes)
        bw.Write(Encoding.ASCII.GetBytes("COMM"));
        WriteU32Be(18);
        WriteU16Be(2);           // 2 channels
        WriteU32Be(numFrames);   // sample frames
        WriteU16Be(24);          // 24-bit
        // 80-bit IEEE 754 extended for 48000 Hz: 0x400E, 0xBB80, 0, 0, 0
        bw.Write(new byte[] { 0x40, 0x0E, 0xBB, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });

        // SSND chunk
        bw.Write(Encoding.ASCII.GetBytes("SSND"));
        WriteU32Be(ssndChunkSize);
        WriteU32Be(0); // offset
        WriteU32Be(0); // blockSize

        var rng = new Random(0x5EED24);
        const double scale = 8388607.0;
        var buf = new byte[48000 * 2 * 3];
        var bi = 0;

        for (var i = 0; i < samples.Length; i++)
        {
            if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            double v = samples[i] * scale;
            if (applyDither) v += (rng.NextDouble() - rng.NextDouble());
            var iv = (int)Math.Clamp(Math.Round(v), -8388608.0, 8388607.0);
            // Big-endian 24-bit signed
            buf[bi++] = (byte)((iv >> 16) & 0xFF);
            buf[bi++] = (byte)((iv >> 8) & 0xFF);
            buf[bi++] = (byte)(iv & 0xFF);
            if (bi == buf.Length) { bw.Write(buf, 0, bi); bi = 0; }
        }
        if (bi > 0) bw.Write(buf, 0, bi);
    }
}
