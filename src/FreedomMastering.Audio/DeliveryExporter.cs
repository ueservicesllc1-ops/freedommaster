using System.IO.Compression;
using System.Text;
using FreedomMastering.Audio.Dsp;
using FreedomMastering.Audio.Mixing;
using FreedomMastering.Audio.Plugins;

namespace FreedomMastering.Audio;

public enum AlternateVersion { Instrumental, ACappella, TvMix }

/// <summary>
/// Exports studio deliverables: individual processed stems, alternate versions (Instrumental / A cappella / TV Mix),
/// and a verified Delivery Report (.txt) alongside every delivery.
/// </summary>
public static class DeliveryExporter
{
    public static string WriteDeliveryReport(
        string audioFilePath,
        string versionLabel,
        double targetLufs,
        Measurements verified,
        string engineNotes)
    {
        var reportPath = Path.ChangeExtension(audioFilePath, ".delivery-report.txt");
        var sb = new StringBuilder();
        sb.AppendLine("FREEDOM MASTERING — STUDIO DELIVERY REPORT");
        sb.AppendLine("==========================================");
        sb.AppendLine($"File:         {Path.GetFileName(audioFilePath)}");
        sb.AppendLine($"Version:      {versionLabel}");
        sb.AppendLine($"Timestamp:    {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"Sample Rate:  {MixerEngine.SampleRate} Hz (stereo)");
        sb.AppendLine($"Duration:     {verified.DurationSeconds:0.00} s");
        sb.AppendLine();
        sb.AppendLine("VERIFIED MEASUREMENTS (post-export re-read)");
        sb.AppendLine($"  Target LUFS:        {targetLufs:0.0} LUFS");
        sb.AppendLine($"  Integrated LUFS:    {verified.IntegratedLufs:0.00} LUFS");
        sb.AppendLine($"  True Peak:          {verified.TruePeakDbtp:0.00} dBTP");
        sb.AppendLine($"  Sample Peak:        {verified.SamplePeakDbfs:0.00} dBFS");
        sb.AppendLine($"  Loudness Range:     {verified.LoudnessRangeLu:0.1} LU");
        sb.AppendLine($"  Crest Factor:       {verified.CrestFactorDb:0.1} dB");
        sb.AppendLine($"  Stereo Correlation: {verified.StereoCorrelation:+0.00;-0.00;0.00}");
        sb.AppendLine();
        sb.AppendLine("ENGINE NOTES");
        sb.AppendLine(engineNotes);

        File.WriteAllText(reportPath, sb.ToString(), Encoding.UTF8);
        return reportPath;
    }

    public sealed record StemZipExportResult(
        string ZipPath,
        int StemCount,
        long ZipSizeBytes,
        double DurationSeconds,
        IReadOnlyList<ExportVerification> Stems);

    /// <summary>
    /// Renders a single stem with its exact live mix settings (fader gain, pan, stereo width),
    /// AI mix processing (EQ/unmasking/compression/reverb) and Freedom Pro Series channel strip,
    /// padded to <paramref name="totalFrames"/> so every stem aligns sample-accurately in a sequence.
    /// </summary>
    public static float[] RenderSingleMixedStem(
        StemChannel channel,
        long totalFrames,
        bool includeMixProcessing = true,
        CancellationToken ct = default)
    {
        if (totalFrames <= 0) return [];
        var output = new float[totalFrames * 2];

        MixerEngine.ComputeGains(channel, anySolo: false, out var gl, out var gr);
        if (gl == 0 && gr == 0) return output;

        var width = channel.Width;
        RealtimeChannelStrip? strip = null;
        float[] src;
        if (includeMixProcessing && channel.UseRealtimeStrip)
        {
            strip = new RealtimeChannelStrip();
            strip.Update(channel.RealtimeStrip.Current);
            src = channel.Samples;
        }
        else if (includeMixProcessing && channel.ProcessedSamples is not null)
        {
            src = channel.ProcessedSamples;
        }
        else
        {
            src = channel.Samples;
        }

        var srcFrames = Math.Min(totalFrames, src.Length / 2);
        for (long i = 0; i < srcFrames; i++)
        {
            if ((i & 0x7FFF) == 0) ct.ThrowIfCancellationRequested();
            var l = src[i * 2];
            var r = src[i * 2 + 1];
            if (strip is not null) strip.ProcessSample(ref l, ref r);
            if (width != 1f)
            {
                var m = (l + r) * 0.5f;
                var s = (l - r) * 0.5f * width;
                l = m + s; r = m - s;
            }
            output[i * 2] = l * gl;
            output[i * 2 + 1] = r * gr;
        }
        return output;
    }

    /// <summary>
    /// Exports every active stem individually as 24-bit WAV into <paramref name="outputFolder"/>,
    /// applying the current mix volume, pan, width, AI mix corrections and channel strips,
    /// all aligned to the exact same duration for sequence/multitrack use.
    /// </summary>
    public static IReadOnlyList<ExportVerification> ExportStems(
        IReadOnlyList<StemMixInput> stems,
        string outputFolder,
        CancellationToken ct = default,
        bool includeMixProcessing = true,
        Action<int, int, string>? onProgress = null)
    {
        Directory.CreateDirectory(outputFolder);
        var active = stems.Where(s => !s.Channel.Muted).ToList();
        if (active.Count == 0)
            throw new InvalidOperationException("No hay stems activos (todos están en MUTE).");

        var totalFrames = active.Max(s => s.Channel.Frames);
        var results = new List<ExportVerification>(active.Count);
        var idx = 0;

        foreach (var s in active)
        {
            ct.ThrowIfCancellationRequested();
            idx++;
            onProgress?.Invoke(idx, active.Count, s.DisplayName);
            var rendered = RenderSingleMixedStem(s.Channel, totalFrames, includeMixProcessing, ct);
            var safeName = Sanitize($"{idx:00}_{s.Role}_{s.DisplayName}") + ".wav";
            var outPath = Path.Combine(outputFolder, safeName);
            results.Add(WavExporter.ExportAndVerify(rendered, outPath, WavBitDepth.Pcm24, applyDither: true, ct));
        }

        return results;
    }

    /// <summary>
    /// Exports all active mixed stems (24-bit WAV, identical length, exact mix balance &amp; FX corrections)
    /// plus a sequence info manifest into a single atomic .zip archive ready for live sequencers / DAWs.
    /// </summary>
    public static StemZipExportResult ExportStemsZip(
        IReadOnlyList<StemMixInput> stems,
        string zipPath,
        bool includeMixProcessing = true,
        string engineNotes = "",
        CancellationToken ct = default,
        Action<int, int, string>? onProgress = null)
    {
        var active = stems.Where(s => !s.Channel.Muted).ToList();
        if (active.Count == 0)
            throw new InvalidOperationException("No hay stems activos para exportar (todos están en MUTE).");

        var stagingDir = Path.Combine(Path.GetTempPath(), $"FreedomMastering_Stems_{Guid.NewGuid():N}");
        var tmpZip = Path.Combine(Path.GetDirectoryName(zipPath) ?? Path.GetTempPath(),
            $".{Path.GetFileName(zipPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            var exported = ExportStems(active, stagingDir, ct, includeMixProcessing, onProgress);

            var duration = active.Max(s => s.Channel.Frames) / (double)MixerEngine.SampleRate;
            var manifest = new StringBuilder();
            manifest.AppendLine("FREEDOM MASTERING — STEMS MEZCLADOS PARA SECUENCIA");
            manifest.AppendLine("==================================================");
            manifest.AppendLine($"Fecha:        {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
            manifest.AppendLine($"Formato:      WAV 24-bit Estéreo, {MixerEngine.SampleRate} Hz (TPDF dither)");
            manifest.AppendLine($"Duración:     {duration:0.00} s (todos los stems alineados al sample)");
            manifest.AppendLine($"Procesado:    {(includeMixProcessing ? "Mezcla aplicada (faders, pan, width, correcciones IA y Channel Strips)" : "Original con faders, pan y width actuales")}");
            manifest.AppendLine();
            manifest.AppendLine("USO EN SECUENCIADOR (Ableton Live, Playback, Prime, Studio One, Logic):");
            manifest.AppendLine("  Importa todos los archivos WAV al inicio (0:00) con todos los faders en 0.0 dB.");
            manifest.AppendLine("  Cada stem ya incluye su volumen exacto, panorama y correcciones de mezcla.");
            manifest.AppendLine();
            manifest.AppendLine("STEMS INCLUIDOS:");
            for (var i = 0; i < exported.Count && i < active.Count; i++)
            {
                var st = active[i];
                var v = exported[i];
                manifest.AppendLine($"  {System.IO.Path.GetFileName(v.OutputPath),-38} | Fader {st.Channel.GainDb:+0.0;-0.0;0.0} dB | Pan {st.Channel.Pan * 100:+0;-0;C} | {v.VerifiedMeasurements.IntegratedLufs:0.0} LUFS | TP {v.VerifiedMeasurements.TruePeakDbtp:0.0} dBTP");
            }
            if (!string.IsNullOrWhiteSpace(engineNotes))
            {
                manifest.AppendLine();
                manifest.AppendLine("NOTAS DEL MOTOR:");
                manifest.AppendLine(engineNotes);
            }
            File.WriteAllText(Path.Combine(stagingDir, "00_Secuencia_Info.txt"), manifest.ToString(), Encoding.UTF8);

            onProgress?.Invoke(active.Count, active.Count, "Empaquetando archivo ZIP…");
            if (File.Exists(tmpZip)) File.Delete(tmpZip);
            ZipFile.CreateFromDirectory(stagingDir, tmpZip, CompressionLevel.Fastest, includeBaseDirectory: false);

            var destDir = Path.GetDirectoryName(zipPath);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            File.Move(tmpZip, zipPath, overwrite: true);

            var zipSize = new FileInfo(zipPath).Length;
            return new StemZipExportResult(zipPath, exported.Count, zipSize, duration, exported);
        }
        finally
        {
            try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true); } catch { }
            try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
        }
    }

    /// <summary>
    /// Renders an alternate studio version (Instrumental, A cappella, or TV Mix) and masters it to targetLufs.
    /// </summary>
    public static MasterRenderResult RenderAlternateVersion(
        IReadOnlyList<StemMixInput> stems,
        AlternateVersion version,
        string profile,
        string direction,
        double targetLufs,
        double engineAmount,
        ReferenceProfile? reference = null,
        CancellationToken ct = default)
    {
        var filtered = version switch
        {
            AlternateVersion.Instrumental => stems.Where(s => !string.Equals(s.Role, "Vocals", StringComparison.OrdinalIgnoreCase)).ToList(),
            AlternateVersion.ACappella => stems.Where(s => string.Equals(s.Role, "Vocals", StringComparison.OrdinalIgnoreCase)).ToList(),
            _ => stems.ToList(), // TV Mix: vocals attenuated -6 dB via nudge
        };

        if (filtered.Count == 0)
            throw new InvalidOperationException($"No hay stems adecuados para generar la versión {version}.");

        IReadOnlyList<StemNudge>? nudges = version == AlternateVersion.TvMix
            ? [new StemNudge("Vocals", -6.0, 0, 0, 0, 1.0, "TV Mix vocal attenuation")]
            : null;

        var mix = AutoMixEngine.Process(filtered, profile, direction, engineAmount, ct, nudges);
        return MasterProcessor.Process(mix.MixAudio, targetLufs, profile, engineAmount, ct, reference);
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }
}
