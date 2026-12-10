using FreedomMastering.Audio.Plugins;

namespace FreedomMastering.Audio;

/// <summary>A decoded stem held in memory as interleaved stereo float at <see cref="MixerEngine.SampleRate"/>.</summary>
public sealed class StemChannel
{
    public StemChannel(string path, float[] interleavedStereo)
    {
        Path = path;
        Samples = interleavedStereo;
    }

    public string Path { get; }
    public float[] Samples { get; }
    public long Frames => Samples.Length / 2;

    // Control state (written by UI thread, read by audio thread).
    public volatile bool Muted;
    public volatile bool Solo;
    private float _gainDb, _pan, _width = 1f;
    public float GainDb { get => _gainDb; set => _gainDb = value; }
    /// <summary>-1 (L) .. +1 (R)</summary>
    public float Pan { get => _pan; set => _pan = Math.Clamp(value, -1f, 1f); }
    /// <summary>0 (mono) .. 2 (extra wide), 1 = unchanged.</summary>
    public float Width { get => _width; set => _width = Math.Clamp(value, 0f, 2f); }

    /// <summary>Freedom Signature Series FX strip for this channel (set by AI or edited manually).</summary>
    public SignatureStripSettings? SignatureStrip { get; set; }

    /// <summary>Real-time 0 ms vintage hardware strip (VX-Pro / B-Fat / DRM-Slam / GT-Tone) active in MIX & MASTER.</summary>
    public RealtimeChannelStrip RealtimeStrip { get; } = new();
    public volatile bool UseRealtimeStrip;

    /// <summary>Post-FX mixed stereo buffer for this stem (pre-fader/pan so live faders & S/M work in 0 ms!).</summary>
    public float[]? ProcessedSamples { get; set; }

    // Audio-thread state.
    internal float CurGainL, CurGainR;
    internal bool GainInitialised;

    /// <summary>Post-fader peak (linear), updated each audio block; the UI reads and decays it.</summary>
    public volatile float Peak;
}
