using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace FreedomMastering.Audio;

public static class StemDecoder
{
    /// <summary>Decodes a file to interleaved stereo float at the engine sample rate.</summary>
    public static StemChannel Load(string path, CancellationToken ct = default)
    {
        using var reader = OpenReader(path);
        ISampleProvider sp = reader.ToSampleProvider();

        if (sp.WaveFormat.Channels == 1)
            sp = new MonoToStereoSampleProvider(sp);
        else if (sp.WaveFormat.Channels > 2)
        {
            var mux = new MultiplexingSampleProvider(new[] { sp }, 2);
            mux.ConnectInputToOutput(0, 0);
            mux.ConnectInputToOutput(1, 1);
            sp = mux;
        }

        if (sp.WaveFormat.SampleRate != MixerEngine.SampleRate)
            sp = new WdlResamplingSampleProvider(sp, MixerEngine.SampleRate);

        var chunks = new List<float[]>();
        var buffer = new float[MixerEngine.SampleRate * 2]; // 1 s
        long total = 0;
        int read;
        while ((read = sp.Read(buffer.AsSpan())) > 0)
        {
            ct.ThrowIfCancellationRequested();
            var copy = new float[read];
            Array.Copy(buffer, copy, read);
            chunks.Add(copy);
            total += read;
        }

        var all = new float[total];
        long o = 0;
        foreach (var c in chunks) { Array.Copy(c, 0, all, o, c.Length); o += c.Length; }
        return new StemChannel(path, all);
    }

    private static WaveStream OpenReader(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".wav" or ".aif" or ".aiff" or ".mp3")
        {
            try { return new AudioFileReader(path); } catch { /* fall back */ }
        }
        return new MediaFoundationReader(path); // FLAC, M4A, others via Windows codecs
    }
}
